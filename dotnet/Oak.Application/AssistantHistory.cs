using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oak.Application;

public sealed record AssistantTurn(string Prompt, string Answer, string[] Tools, int Grants, string? Pending = null,
    string? Reasoning = null, string[]? PromptParts = null);

public sealed record AssistantThread(string Id, string Title, DateTimeOffset Updated, AssistantTurn[] Turns);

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
    public AssistantThread Checkpoint(string id, string pending, AssistantTurn turn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pending);
        var thread = Read(Location(ValidId(id)));
        if (thread.Id != id || thread.Turns[^1].Pending != pending)
            throw new IOException("Chat changed");
        ValidateTurn(turn);
        thread.Turns[^1] = turn;
        return Save(thread with { Updated = DateTimeOffset.UtcNow });
    }

    private AssistantThread Save(AssistantThread thread)
    {
        string threadId = thread.Id;
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(thread, AssistantHistoryJson.Default.AssistantThread);
        if (json.Length > MaxFileBytes) throw new InvalidDataException("Assistant history is too large.");
        EnsureDirectory();
        Write(Location(threadId), json);
        return thread;
    }

    public void Delete(string id)
    {
        string file = Location(ValidId(id));
        if (!Directory.Exists(directory)) return;
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }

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

    private static AssistantThread Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("Assistant history is too large.");
        var thread = JsonSerializer.Deserialize(stream, AssistantHistoryJson.Default.AssistantThread)
            ?? throw new InvalidDataException("Missing assistant thread.");
        ValidateThread(thread);
        return thread;
    }

    private static void ValidateThread(AssistantThread? thread)
    {
        if (thread is null) throw new InvalidDataException("Missing assistant thread.");
        ValidId(thread.Id);
        ValidateText(thread.Title, MaxTextBytes, nameof(thread.Title));
        if (thread.Turns is null || thread.Turns.Length is 0 or > MaxTurns)
            throw new InvalidDataException("Invalid assistant turns.");
        foreach (var turn in thread.Turns) ValidateTurn(turn);
    }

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

    private static string ValidId(string? id)
    {
        ValidateText(id, MaxIdBytes, nameof(id));
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Thread ID cannot be empty.", nameof(id));
        return id;
    }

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

    private string Location(string id) => Path.Combine(directory, FileName(id));
    private static string FileName(string id) => Hash(id) + ".json";

    private static string Scope(string project, string server)
    {
        ValidateText(project, MaxKeyBytes, nameof(project));
        ValidateText(server, MaxKeyBytes, nameof(server));
        return Hash(Hash(project) + "-" + Hash(server));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));

    private void EnsureDirectory()
    {
        bool newRoot = !Directory.Exists(root);
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (newRoot) File.SetUnixFileMode(root, privateDirectory);
        File.SetUnixFileMode(directory, privateDirectory);
    }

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
}

[JsonSerializable(typeof(AssistantThread))]
internal partial class AssistantHistoryJson : JsonSerializerContext;
