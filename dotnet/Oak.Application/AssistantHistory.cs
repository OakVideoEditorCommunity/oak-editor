using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oak.Application;

public sealed record AssistantTurn(string Prompt, string Answer, string[] Tools, int Grants, string? Pending = null,
    string? Reasoning = null, string[]? PromptParts = null);

public sealed record AssistantThread(string Id, string Title, DateTimeOffset Updated, AssistantTurn[] Turns)
{
    // The chat file contains only bounded text and image references. Older files have no evidence.
    [JsonInclude] internal AssistantEvidence[]? Evidence { get; init; }
}

internal sealed record AssistantEvidence(AssistantGrants Grants, string Receipt, string? Digest);

public sealed class AssistantHistory(string root, string projectKey, string endpoint)
{
    private const int MaxTextBytes = 1024 * 1024;
    private const int MaxToolBytes = 4096;
    internal const int MaxKeyBytes = 16384;
    private const int MaxIdBytes = 256;
    private const int MaxTurns = 10000;
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly string root = Path.GetFullPath(root ?? throw new ArgumentNullException(nameof(root)));
    private readonly string directory = Path.Combine(Path.GetFullPath(root), Scope(projectKey, endpoint));

    /// <summary>List readable conversations in recency order while isolating broken history
    /// entries.</summary>
    public AssistantThread[] List()
    {
        try
        {
            if (!Directory.Exists(directory)) return [];
            return Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
                .Select(ReadOrDefault)
                .Where(thread => thread is not null)
                .Select(thread => thread!)
                .OrderByDescending(thread => thread.Updated)
                .ThenBy(thread => thread.Id, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>Append a completed turn to the selected thread or initialize a thread when no ID was
    /// supplied.</summary>
    public AssistantThread Append(string? id, AssistantTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ValidateTurn(turn);
        string threadId = id is null ? Guid.NewGuid().ToString("N") : ValidId(id);
        AssistantThread thread;
        if (id is null)
        {
            thread = new(threadId, AssistantTitle.Summarize(turn.Prompt), DateTimeOffset.UtcNow, [turn]);
        }
        else
        {
            AssistantThread previous;
            try
            {
                previous = Read(Location(threadId));
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new KeyNotFoundException("Assistant thread not found.", error);
            }
            if (!string.Equals(previous.Id, threadId, StringComparison.Ordinal))
                throw new InvalidDataException("Assistant thread identity mismatch.");
            if (previous.Turns.Length >= MaxTurns) throw new InvalidDataException("Too many assistant turns.");
            var turns = new AssistantTurn[previous.Turns.Length + 1];
            Array.Copy(previous.Turns, turns, previous.Turns.Length);
            turns[^1] = turn;
            thread = previous with { Updated = DateTimeOffset.UtcNow, Turns = turns };
        }

        return Save(thread);
    }

    /// <summary>Update the user-chosen title independently of automatic summaries.</summary>
    public AssistantThread Rename(string id, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        title = title.Trim();
        if (title.Length > 200 || title.Any(char.IsControl)) throw new ArgumentException("Invalid title");
        ValidateText(title, 1024, nameof(title));
        return Save(Read(Location(ValidId(id))) with { Title = title });
    }

    // Replace only our own in-flight turn. Never overwrite a subsequent send
    // or resurrect a thread a user has deleted in another window.
    /// <summary>Persist a partial turn while checking that another writer has not advanced the
    /// thread.</summary>
    public AssistantThread Checkpoint(string id, string pending, AssistantTurn turn)
        => Checkpoint(id, pending, turn, null);

    /// <summary>Save the turn and its current tool results as one snapshot.</summary>
    public AssistantThread Checkpoint(string id, string pending, AssistantTurn turn, Assistant.Continuation? continuation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pending);
        var thread = Read(Location(ValidId(id)));
        if (thread.Id != id || thread.Turns[^1].Pending != pending)
            throw new IOException("Chat changed");
        ValidateTurn(turn);
        thread.Turns[^1] = turn;
        if (continuation == null) return Save(thread with { Updated = DateTimeOffset.UtcNow });
        // Publish images first. A failed write must not invalidate the previous checkpoint.
        var evidence = continuation.Snapshot().Select(entry => SaveEvidence(id, entry)).ToArray();
        var saved = Save(thread with { Updated = DateTimeOffset.UtcNow, Evidence = evidence });
        PruneImages(id, evidence);
        return saved;
    }

    /// <summary>Validate the complete thread before replacing its on-disk image.</summary>
    private AssistantThread Save(AssistantThread thread)
    {
        string threadId = thread.Id;
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(thread, AssistantHistoryJson.Default.AssistantThread);
        if (json.Length > MaxFileBytes) throw new InvalidDataException("Assistant history is too large.");
        EnsureDirectory();
        Write(Location(threadId), json);
        return thread;
    }

    /// <summary>Remove only the hashed file for the requested conversation.</summary>
    public void Delete(string id)
    {
        string file = Location(ValidId(id));
        if (!Directory.Exists(directory)) return;
        try
        {
            File.Delete(file);
            PruneImages(id, []);
        }
        catch (DirectoryNotFoundException) { }
    }

    /// <summary>Skip unreadable entries during browsing without overwriting their contents.</summary>
    private AssistantThread? ReadOrDefault(string file)
    {
        try
        {
            var thread = Read(file);
            return string.Equals(Path.GetFileName(file), FileName(thread.Id), StringComparison.Ordinal)
                ? thread : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Load a bounded history document and validate its structure before use.</summary>
    private static AssistantThread Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("Assistant history is too large.");
        var thread = JsonSerializer.Deserialize(stream, AssistantHistoryJson.Default.AssistantThread)
            ?? throw new InvalidDataException("Missing assistant thread.");
        ValidateThread(thread);
        return thread;
    }

    /// <summary>Check thread identity and validate every stored turn.</summary>
    private static void ValidateThread(AssistantThread? thread)
    {
        if (thread is null) throw new InvalidDataException("Missing assistant thread.");
        ValidId(thread.Id);
        ValidateText(thread.Title, MaxTextBytes, nameof(thread.Title));
        if (thread.Turns is null || thread.Turns.Length is 0 or > MaxTurns)
            throw new InvalidDataException("Invalid assistant turns.");
        foreach (var turn in thread.Turns) ValidateTurn(turn);
    }

    /// <summary>Check the text and tool history that will be restored into a conversation.</summary>
    private static void ValidateTurn(AssistantTurn? turn)
    {
        if (turn is null) throw new InvalidDataException("Missing assistant turn.");
        ValidateText(turn.Prompt, MaxTextBytes, nameof(turn.Prompt));
        if (turn.PromptParts is { } parts &&
            (parts.Length < 2 || parts.Any(string.IsNullOrWhiteSpace) || string.Join("\n\n", parts) != turn.Prompt))
            throw new InvalidDataException("Invalid assistant message boundaries.");
        ValidateText(turn.Answer, MaxFileBytes, nameof(turn.Answer));
        if (turn.Reasoning is { } reasoning) ValidateText(reasoning, MaxFileBytes, nameof(turn.Reasoning));
        if (turn.Tools is null)
            throw new ArgumentException("Invalid tool list.", nameof(turn.Tools));
        foreach (string? tool in turn.Tools) ValidateText(tool, MaxToolBytes, nameof(turn.Tools));
        if (turn.Grants < 0) throw new ArgumentOutOfRangeException(nameof(turn.Grants));
    }

    /// <summary>Validate an opaque conversation ID before using it for lookup.</summary>
    private static string ValidId(string? id)
    {
        ValidateText(id, MaxIdBytes, nameof(id));
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Thread ID cannot be empty.", nameof(id));
        return id;
    }

    /// <summary>Apply the history limit to encoded text and reject invalid values.</summary>
    private static void ValidateText(string? value, int maximum, string name)
    {
        if (value is null) throw new ArgumentNullException(name);
        try
        {
            if (Utf8.GetByteCount(value) > maximum)
                throw new ArgumentException("UTF-8 text is too long.", name);
        }
        catch (EncoderFallbackException error)
        {
            throw new ArgumentException("Text must contain valid UTF-16.", name, error);
        }
    }

    /// <summary>Locate a thread under the active project and service scope.</summary>
    private string Location(string id) => Path.Combine(directory, FileName(id));
    /// <summary>Hash the opaque ID so path characters never affect the directory structure.</summary>
    private static string FileName(string id) => Hash(id) + ".json";

    /// <summary>Isolate histories by both project and server without exposing either in directory
    /// names.</summary>
    private static string Scope(string project, string server)
    {
        ValidateText(project, MaxKeyBytes, nameof(project));
        ValidateText(server, MaxKeyBytes, nameof(server));
        return Hash(Hash(project) + "-" + Hash(server));
    }

    /// <summary>Produce a stable filesystem key from the encoded identifier.</summary>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));

    /// <summary>Create missing history directories with private storage permissions.</summary>
    private void EnsureDirectory()
    {
        bool newRoot = !Directory.Exists(root);
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (newRoot) File.SetUnixFileMode(root, privateDirectory);
        File.SetUnixFileMode(directory, privateDirectory);
    }

    /// <summary>Stage serialized history in the same directory before replacing the previous
    /// checkpoint.</summary>
    private static void Write(string target, byte[] json)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private const string PngPrefix = "data:image/png;base64,";
    private string ImagePath(string id, string digest) => Path.Combine(directory, Hash(id) + "." + digest + ".png");

    // Deduplicate identical frames within one chat without sharing files across projects or services.
    private AssistantEvidence SaveEvidence(string id, Assistant.Continuation.Entry entry)
    {
        string? digest = null;
        if (entry.Image is { } url && url.StartsWith(PngPrefix, StringComparison.Ordinal))
        {
            byte[]? bytes = null;
            if (entry.Digest == null)
            {
                bytes = Convert.FromBase64String(url[PngPrefix.Length..]);
                entry.Digest = Convert.ToHexString(SHA256.HashData(bytes));
            }
            digest = entry.Digest;
            string path = ImagePath(id, digest);
            if (!File.Exists(path)) Write(path, bytes ?? Convert.FromBase64String(url[PngPrefix.Length..]));
        }
        return new(entry.Grants, entry.Receipt, digest);
    }

    // Load only the selected thread, newest images first. Missing images leave usable receipts.
    public Assistant.Continuation LoadContinuation(string id, AiSettings settings)
    {
        var memory = new Assistant.Continuation();
        var thread = Read(Location(ValidId(id)));
        if (thread.Id != id) throw new InvalidDataException("Assistant thread identity mismatch.");
        if (thread.Evidence is not { Length: > 0 and <= 512 } items) return memory;
        int budget = Math.Clamp(settings.RequestBudgetMiB, 1, AiSettings.MaxRequestMiB) * 1024 * 1024 - 512 * 1024;
        int count = Math.Clamp(settings.FrameLimit, 1, AiSettings.MaxFrames);
        int remaining = budget, slots = count;
        var images = new string?[items.Length];
        var verified = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = items.Length - 1; i >= 0; i--)
        {
            if (items[i]?.Digest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)) continue;
            if (verified.TryGetValue(digest, out var cached)) { images[i] = cached; continue; }
            if (slots == 0) continue;
            try
            {
                using var stream = File.OpenRead(ImagePath(id, digest));
                if (stream.Length is <= 0 or > 2_000_000 ||
                    PngPrefix.Length + 4 * ((stream.Length + 2) / 3) > remaining) continue;
                var data = new byte[(int)stream.Length];
                stream.ReadExactly(data);
                if (Convert.ToHexString(SHA256.HashData(data)) != digest) continue;
                string url = PngPrefix + Convert.ToBase64String(data);
                images[i] = verified[digest] = url;
                remaining -= url.Length;
                slots--;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        for (int i = 0; i < items.Length; i++)
            if (items[i] is { Receipt: not null } item)
                memory.Remember(item.Grants, item.Receipt, images[i], count, budget);
        return memory;
    }

    // Prune only after the chat manifest has been replaced, including when a chat is deleted.
    private void PruneImages(string id, AssistantEvidence[] evidence)
    {
        var keep = evidence.Where(e => e.Digest != null).Select(e => ImagePath(id, e.Digest!)).ToHashSet();
        foreach (var file in Directory.EnumerateFiles(directory, Hash(id) + ".*.png"))
            if (!keep.Contains(file)) File.Delete(file);
    }
}

[JsonSerializable(typeof(AssistantThread))]
internal partial class AssistantHistoryJson : JsonSerializerContext;
