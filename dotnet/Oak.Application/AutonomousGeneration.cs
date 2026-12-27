using System.Globalization;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    private GenerationSettings generation = new(null, null);
    private Func<GenerationProfile, GenerationRequest, CancellationToken, Task<byte[]?>>? generate;
    private Func<AssistantPreview, CancellationToken, Task<AssistantFrame>>? capture;
    public Func<AssistantPreview, CancellationToken, Task>? ShowGenerated { get; set; }
    private string outputDirectory = "";
    private Func<CancellationToken, Task<string?>>? resolveDestination;
    private Action<string>? generationSaved;

    /// <summary>The agent supplies text and project identifiers only. The host owns
    /// endpoints, credentials, approval, and the destination of every new asset.</summary>
    public void EnableGeneration(GenerationSettings profiles, string directory,
        Func<GenerationProfile, GenerationRequest, CancellationToken, Task<byte[]?>> submit,
        Func<AssistantPreview, CancellationToken, Task<AssistantFrame>> render,
        Func<CancellationToken, Task<string?>>? destination = null, Action<string>? saved = null)
    {
        generation = profiles;
        outputDirectory = directory;
        resolveDestination = destination;
        generationSaved = saved;
        generate = submit;
        capture = render;
        const string inputs = """
            {"type":"object","required":["prompt"],"additionalProperties":false,"properties":{
            "prompt":{"type":"string","minLength":1,"maxLength":4096},
            "width":{"type":"integer","minimum":64,"maximum":8192},
            "height":{"type":"integer","minimum":64,"maximum":8192},
            "footage":{"type":"string","description":"Optional reference footage ID from media_list. Requires frame."},
            "frame":{"type":"integer","minimum":0,"description":"Optional reference frame index of footage, or active sequence if footage omitted."}
            """;
        // Attach generation capabilities to the autonomous tool collection.
        void Add(string name, string type, string suffix) =>
            Register(name, $"Generate and import one {type} with user approval. Only for requested generation. " +
                "Optional reference frame for editing or animation. Wait for completion. Inspect returned footage via preview_frame " +
                "before placement. On refusal or failure do not retry without a new user request.",
                inputs + suffix + "}}", false, _ => throw new InvalidOperationException("Async generation only"));
        if (profiles.Image != null) Add("generate_image", "image", "");
        if (profiles.Video != null) Add("generate_video", "video", ""","seconds":{"type":"integer","minimum":1,"maximum":60}""");
    }

    /// <summary>Choose the file suffix used to import the generated media.</summary>
    internal static string Extension(ReadOnlySpan<byte> bytes, bool video)
    {
        if (video)
        {
            if (bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8)) return ".mp4";
            if (bytes.StartsWith(new byte[] { 26, 69, 223, 163 })) return ".webm";
        }
        else
        {
            if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ".png";
            if (bytes.StartsWith(new byte[] { 255, 216, 255 })) return ".jpg";
            if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
        }
        throw new InvalidDataException("Unexpected generated media type");
    }

    /// <summary>Coordinate generation and import so the result can be used by subsequent clip
    /// tools.</summary>
    private async Task<JsonObject> GenerateMedia(string name, JsonObject args, CancellationToken cancel)
    {
        CheckCurrent();
        bool video = name == "generate_video";
        var profile = video ? generation.Video : generation.Image;
        if (generate == null || capture == null || profile == null || !tools.TryGetValue(name, out var tool))
            throw new InvalidDataException("Generation disabled");
        Validate(tool.Schema, args);
        string directory = outputDirectory;
        if (resolveDestination != null)
        {
            directory = await resolveDestination(cancel) ??
                throw new OperationCanceledException("Generation destination selection canceled", cancel);
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
        }
        AssistantFrame? reference = null;
        if (args.ContainsKey("footage") || args.ContainsKey("frame"))
        {
            var frame = new JsonObject { ["frame"] = args["frame"]?.DeepClone() };
            if (args.ContainsKey("footage")) frame["footage"] = args["footage"]!.DeepClone();
            reference = await capture(ResolvePreview(frame), cancel);
            CheckCurrent();
        }
        // Use the tool’s default only when the optional numeric argument is absent.
        int Int(string key, int fallback) => args[key] is {} n ? (int)Number(n) : fallback;
        var request = new GenerationRequest(video, args["prompt"]!.GetValue<string>(),
            Int("width", video ? 1280 : 1024), Int("height", video ? 720 : 1024), Int("seconds", 5), reference?.Png);
        cancel.ThrowIfCancellationRequested();
        byte[]? data;
        try { data = await generate(profile, request, cancel); }
        catch (Exception error) when (!cancel.IsCancellationRequested && error is not OutOfMemoryException)
        {
            // Never relay response bodies, signed URLs or API keys to the chat model.
            throw GenerationFailure.From(error);
        }
        cancel.ThrowIfCancellationRequested();
        CheckCurrent();
        if (data == null) throw new OperationCanceledException("Generation declined", cancel);
        try
        {
            return await ImportGenerated(name, video, data, directory, cancel);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new GenerationFailure(ex is InvalidDataException ? "response" : "import");
        }
    }

    /// <summary>Register the generated file in the active project before returning its media
    /// reference.</summary>
    private async Task<JsonObject> ImportGenerated(string name, bool video, byte[] data, string directory, CancellationToken cancel)
    {
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + Extension(data, video));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllBytesAsync(path, data, cancel);
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
        }
        catch { File.Delete(path); throw; }
        // Retain the file across undo/redo and project reopen, even if an
        // autosave reports an error after the native import succeeded.
        var imported = Write(name, () =>
        {
            document.Import(path);
            var item = document.Sources.Single(x => x.Path == path);
            return new JsonObject { ["footage"] = item.Id.ToString(CultureInfo.InvariantCulture), ["still"] = item.IsStill,
                ["width"] = item.Width, ["height"] = item.Height, ["video"] = video };
        });
        generationSaved?.Invoke(path);
        if (ShowGenerated != null)
        {
            try
            {
                var preview = ResolvePreview(new JsonObject { ["footage"] = imported["footage"]!.DeepClone(), ["frame"] = 0 });
                await ShowGenerated(preview, cancel);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException)
            {
                // A missing poster frame must not trigger a second paid job.
                imported["preview_unavailable"] = true;
            }
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
        }
        return imported;
    }
}
