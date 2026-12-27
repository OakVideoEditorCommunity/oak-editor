using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    private const double SpeechWindowLimit = 120;
    private const int TranscriptPageSize = 50;
    private const int SearchSourcePageSize = 2;
    private const int SearchMatchesPerSource = 25;
    private const int SilencePageSize = 100;
    private readonly Dictionary<string, Func<JsonObject, CancellationToken, Task<JsonObject>>> speechTools = new();
    private bool speechEnabled;

    private SpeechService? speech;
    internal SpeechService Speech { get => speech ??= SpeechService.Default; init => speech = value; }

    /// <summary>Enables local speech tools for this autonomous prompt. Set on the UI thread.</summary>
    public bool SpeechEnabled
    {
        get => speechEnabled;
        set
        {
            if (speechEnabled == value) return;
            if (value) RegisterSpeech();
            else
            {
                foreach (string name in speechTools.Keys) tools.Remove(name);
                speechTools.Clear();
            }
            speechEnabled = value;
        }
    }

    /// <summary>Dispatches asynchronous speech tools and preserves synchronous editing semantics.</summary>
    public async Task<JsonObject> CallAsync(string name, JsonObject args, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (name is "generate_image" or "generate_video")
            return await GenerateMedia(name, args, cancel);
        if (!speechTools.TryGetValue(name, out var call)) return Call(name, args);
        CheckCurrent();
        if (!SpeechEnabled || !tools.TryGetValue(name, out var tool)) throw new InvalidDataException("Tool unavailable");
        Validate(tool.Schema, args);
        if (name != "detect_silence" && !Speech.Ready)
            return new JsonObject { ["isError"] = true, ["error"] =
                "No local speech model. Ask the user to choose or download a model in Captions > Speech transcription." };
        // Awaiting with the captured context keeps document and MixAsync calls on the UI thread.
        var result = await call(args, cancel);
        cancel.ThrowIfCancellationRequested();
        CheckCurrent();
        if (!SpeechEnabled) throw new InvalidOperationException("Speech tools disabled");
        return result;
    }

    /// <summary>Describe a speech analysis operation for model discovery.</summary>
    private void SpeechTool(string name, string description, string schema,
        Func<JsonObject, CancellationToken, Task<JsonObject>> run)
    {
        Register(name, description, schema, false,
            static _ => throw new InvalidOperationException("Speech tools require asynchronous dispatch"));
        speechTools.Add(name, run);
    }

    /// <summary>Register transcription, transcript search and silence detection.</summary>
    private void RegisterSpeech()
    {
        // Build the schema for the selected speech operation.
        static string Schema(string properties, string required = "") =>
            "{\"type\":\"object\",\"properties\":{" + properties + "},\"additionalProperties\":false" +
            (required.Length == 0 ? "" : ",\"required\":[" + required + "]") + "}";
        const string window = """
            "start":{"type":"number","minimum":0,"maximum":604800},
            "duration":{"type":"number","minimum":0.001,"maximum":120}
            """;
        const string paging = """
            "offset":{"type":"integer","minimum":0,"maximum":2147483647}
            """;
        string range = window + "," + paging;
        const string transcriptPaging =
            " Windows are at most 120 seconds; times are absolute seconds. Returns up to 50 segments per page: " +
            "reuse the window with next_offset, then pass next_start for the next window. For captions, use " +
            "caption_track_add if needed and caption_add for each cue; transcription does not edit the timeline.";

        SpeechTool("transcribe_media", "Transcribe imported footage audio with the configured local multilingual speech model." + transcriptPaging,
            Schema("\"footage\":{\"type\":\"string\"}," + range, "\"footage\""),
            (a, cancel) => TranscribeTarget(SpeechMedia(a), a, cancel));
        SpeechTool("transcribe_sequence", "Transcribe mixed audio from a project sequence, defaulting to the active sequence, with the configured local multilingual speech model." + transcriptPaging,
            Schema("\"sequence\":{\"type\":\"string\"}," + range),
            (a, cancel) => TranscribeTarget(SpeechSequence(a), a, cancel));
        SpeechTool("get_transcript", "Read a transcript for footage or a sequence, using cached local recognition when available. Omit both IDs for the active sequence; never supply both." + transcriptPaging,
            Schema("\"footage\":{\"type\":\"string\"},\"sequence\":{\"type\":\"string\"}," + range),
            (a, cancel) => TranscribeTarget(SpeechEither(a), a, cancel));
        SpeechTool("search_transcripts", "Search transcript text across audio footage and project sequences using local recognition and its cache. " +
            "The window applies to every source. Use next_offset for two-source pages; after the last source page, use next_start with offset 0. " +
            "At most 25 matches per source are returned; truncated means to narrow the time window.",
            Schema("\"query\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":256}," + range, "\"query\""),
            SearchTranscripts);
        SpeechTool("detect_silence", "Detect silence from actual 48 kHz stereo mix samples, not transcript gaps. Uses 20 ms RMS windows. " +
            "threshold_db defaults to -45 and min_duration to 0.5 seconds. Omit both IDs for the active sequence. " +
            "Returns up to 100 ranges per at-most-120-second window; pass next_start as start to continue.",
            Schema("\"footage\":{\"type\":\"string\"},\"sequence\":{\"type\":\"string\"}," + window +
                ",\"threshold_db\":{\"type\":\"number\",\"minimum\":-100,\"maximum\":0}" +
                ",\"min_duration\":{\"type\":\"number\",\"minimum\":0.2,\"maximum\":30}"),
            DetectSilence);
    }

    private readonly record struct SpeechSource(ulong Viewer, bool Footage, double Length);
    private readonly record struct SpeechRequest(double Start, double Duration, int Offset);
    private readonly record struct SpeechWindow(double Start, double End);

    /// <summary>Resolve the available duration before choosing an analysis window.</summary>
    private static double SpeechLength(Rational length)
    {
        double seconds = (double)length.Numerator / length.Denominator;
        return length.Numerator > 0 && length.Denominator > 0 && double.IsFinite(seconds) && seconds > 0
            ? seconds : throw new InvalidDataException("Invalid audio duration");
    }

    // Resolve only current bin or project membership, mirroring ResolvePreview's ID boundary.
    /// <summary>Resolve an imported media item as the speech source.</summary>
    private SpeechSource SpeechMedia(JsonObject args)
    {
        var source = document.Sources.Single(s => s.Id == Id(args, "footage"));
        if (!source.HasAudio) throw new ArgumentException("No audio stream");
        return new(source.Id, true, SpeechLength(source.Length));
    }

    /// <summary>Resolve sequence audio as the speech source.</summary>
    private SpeechSource SpeechSequence(JsonObject args)
    {
        ulong id = args.ContainsKey("sequence") ? Id(args, "sequence") : sequence.Id;
        var selected = document.Sequences.Single(s => s.Id == id);
        return new(selected.Id, false, SpeechLength(document.Length(id)));
    }

    /// <summary>Select between footage and sequence input for one analysis request.</summary>
    private SpeechSource SpeechEither(JsonObject args)
    {
        if (args.ContainsKey("footage") && args.ContainsKey("sequence")) throw new JsonException("Choose one source");
        return args.ContainsKey("footage") ? SpeechMedia(args) : SpeechSequence(args);
    }

    /// <summary>Combine the requested source and options for speech processing.</summary>
    private static SpeechRequest SpeechRequestFor(JsonObject args)
    {
        double start = args["start"] is { } from ? Number(from) : 0;
        double duration = args["duration"] is { } length ? Number(length) : 30;
        int offset = args["offset"] is { } page ? (int)Number(page) : 0;
        if (start < 0 || start > 604800 || duration <= 0 || duration > SpeechWindowLimit)
            throw new ArgumentOutOfRangeException(nameof(args));
        return new(start, duration, offset);
    }

    /// <summary>Constrain analysis to the requested time window.</summary>
    private static SpeechWindow SpeechWindowFor(SpeechSource source, SpeechRequest request)
    {
        double end = Math.Min(source.Length, request.Start + request.Duration);
        if (request.Start >= source.Length || !double.IsFinite(end) || end <= request.Start)
            throw new ArgumentOutOfRangeException(nameof(request));
        return new(request.Start, end);
    }

    /// <summary>Round seconds to microsecond precision for speech tool responses.</summary>
    private static double SpeechTime(double seconds) => Math.Round(seconds, 6);

    /// <summary>Translate analysis failures into a tool response.</summary>
    private static async Task<T> SpeechErrors<T>(Func<Task<T>> operation)
    {
        try { return await operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            // Native and cache errors can contain paths; only a fixed message crosses the tool boundary.
            throw new InvalidOperationException("Local speech operation failed");
        }
    }

    /// <summary>Run recognition on the resolved audio window.</summary>
    private async Task<SpeechSegment[]> TranscribeCore(SpeechSource source, SpeechWindow window, CancellationToken cancel)
    {
        CheckCurrent();
        cancel.ThrowIfCancellationRequested();
        var segments = await SpeechErrors(() => Speech.TranscribeAsync(document, source.Viewer,
            window.Start, window.End - window.Start, null, cancel));
        cancel.ThrowIfCancellationRequested();
        CheckCurrent();
        var result = new List<SpeechSegment>();
        foreach (var segment in segments)
        {
            if (segment is null || !double.IsFinite(segment.Start) || !double.IsFinite(segment.End) ||
                string.IsNullOrWhiteSpace(segment.Text)) continue;
            double start = Math.Max(window.Start, segment.Start), end = Math.Min(window.End, segment.End);
            if (end > start) result.Add(new(start, end, segment.Text.Trim()));
        }
        return result.OrderBy(s => s.Start).ThenBy(s => s.End).ToArray();
    }

    /// <summary>Return transcript information for the requested target.</summary>
    private async Task<JsonObject> TranscribeTarget(SpeechSource source, JsonObject args, CancellationToken cancel)
    {
        var request = SpeechRequestFor(args);
        var window = SpeechWindowFor(source, request);
        var segments = await TranscribeCore(source, window, cancel);
        var page = segments.Skip(request.Offset).Take(TranscriptPageSize).ToArray();
        var items = new JsonArray();
        foreach (var segment in page)
            items.Add((JsonNode)new JsonObject
            {
                ["start"] = SpeechTime(segment.Start), ["end"] = SpeechTime(segment.End), ["text"] = segment.Text
            });
        var result = new JsonObject
        {
            [source.Footage ? "footage" : "sequence"] = source.Viewer.ToString(CultureInfo.InvariantCulture),
            ["start"] = SpeechTime(window.Start), ["end"] = SpeechTime(window.End),
            ["language"] = Speech.Language, ["segment_count"] = segments.Length, ["segments"] = items
        };
        if (request.Offset + page.Length < segments.Length) result["next_offset"] = request.Offset + page.Length;
        else if (window.End < source.Length) result["next_start"] = SpeechTime(window.End);
        return result;
    }

    /// <summary>Match search text against recognized speech segments.</summary>
    private async Task<JsonObject> SearchTranscripts(JsonObject args, CancellationToken cancel)
    {
        var request = SpeechRequestFor(args);
        string query = args["query"]!.GetValue<string>();
        var sources = new List<SpeechSource>();
        foreach (var source in document.Sources)
            if (source.HasAudio && source.Length.Numerator > 0 && source.Length.Denominator > 0)
                sources.Add(new(source.Id, true, SpeechLength(source.Length)));
        foreach (var item in document.Sequences)
        {
            var length = document.Length(item.Id);
            if (length.Numerator > 0 && length.Denominator > 0)
                sources.Add(new(item.Id, false, SpeechLength(length)));
        }

        var selected = sources.Skip(request.Offset).Take(SearchSourcePageSize).ToArray();
        var matches = new JsonArray();
        int searched = 0;
        bool truncated = false;
        foreach (var source in selected)
        {
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
            if (request.Start >= source.Length) continue;
            var window = SpeechWindowFor(source, request);
            var segments = await TranscribeCore(source, window, cancel);
            searched++;
            var found = segments.Where(s => s.Text.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            truncated |= found.Length > SearchMatchesPerSource;
            foreach (var segment in found.Take(SearchMatchesPerSource))
                matches.Add((JsonNode)new JsonObject
                {
                    [source.Footage ? "footage" : "sequence"] = source.Viewer.ToString(CultureInfo.InvariantCulture),
                    ["start"] = SpeechTime(segment.Start), ["end"] = SpeechTime(segment.End), ["text"] = segment.Text
                });
        }
        var result = new JsonObject
        {
            ["start"] = SpeechTime(request.Start), ["duration"] = request.Duration,
            ["source_count"] = sources.Count, ["sources_searched"] = searched,
            ["truncated"] = truncated, ["matches"] = matches
        };
        bool moreSources = request.Offset + selected.Length < sources.Count;
        if (moreSources) result["next_offset"] = request.Offset + selected.Length;
        else if (sources.Any(s => s.Length > request.Start + request.Duration))
            result["next_start"] = SpeechTime(request.Start + request.Duration);
        return result;
    }

    /// <summary>Collect quiet intervals within the requested analysis window.</summary>
    private async Task<JsonObject> DetectSilence(JsonObject args, CancellationToken cancel)
    {
        var source = SpeechEither(args);
        var request = SpeechRequestFor(args);
        var window = SpeechWindowFor(source, request);
        double thresholdDb = args["threshold_db"] is { } level ? Number(level) : -45;
        double minimumSeconds = args["min_duration"] is { } minimum ? Number(minimum) : .5;
        if (thresholdDb is < -100 or > 0 || minimumSeconds is < .2 or > 30)
            throw new ArgumentOutOfRangeException(nameof(args));
        long first = checked((long)Math.Round(window.Start * 48000));
        long last = checked((long)Math.Round(window.End * 48000));
        long minimumFrames = (long)Math.Ceiling(minimumSeconds * 48000);
        if (last <= first) throw new ArgumentOutOfRangeException(nameof(args));
        double threshold = Math.Pow(10, thresholdDb / 20);
        var ranges = new List<SpeechWindow>();
        long silentSince = -1;
        // Finish the pending quiet interval at the supplied boundary.
        void CloseSilence(long until)
        {
            if (silentSince >= 0 && until - silentSince >= minimumFrames)
                ranges.Add(new(silentSince / 48000d, until / 48000d));
        }

        for (long position = first; position < last;)
        {
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
            int frames = (int)Math.Min(480000, last - position);
            var samples = await SpeechErrors(() => document.MixAsync(source.Viewer, position, frames, cancel));
            if (samples.Length != frames * 2) throw new InvalidDataException("Invalid audio mix");
            for (int offset = 0; offset < frames;)
            {
                int count = Math.Min(960, frames - offset);
                double squares = 0;
                for (int i = offset * 2; i < (offset + count) * 2; i++)
                {
                    float sample = samples[i];
                    if (!float.IsFinite(sample)) throw new InvalidDataException("Invalid audio mix");
                    squares += (double)sample * sample;
                }
                long from = position + offset, until = from + count;
                bool silent = Math.Sqrt(squares / (count * 2)) <= threshold;
                if (silent)
                {
                    if (silentSince < 0) silentSince = from;
                }
                else if (silentSince >= 0)
                {
                    CloseSilence(from);
                    silentSince = -1;
                }
                offset += count;
            }
            position += frames;
            cancel.ThrowIfCancellationRequested();
            CheckCurrent();
        }
        CloseSilence(last);

        var items = new JsonArray();
        foreach (var range in ranges.Take(SilencePageSize))
            items.Add((JsonNode)new JsonObject { ["start"] = SpeechTime(range.Start), ["end"] = SpeechTime(range.End) });
        var result = new JsonObject
        {
            [source.Footage ? "footage" : "sequence"] = source.Viewer.ToString(CultureInfo.InvariantCulture),
            ["start"] = SpeechTime(window.Start), ["end"] = SpeechTime(window.End),
            ["threshold_db"] = thresholdDb, ["range_count"] = ranges.Count, ["ranges"] = items
        };
        if (ranges.Count > SilencePageSize) result["next_start"] = SpeechTime(ranges[SilencePageSize].Start);
        else if (window.End < source.Length) result["next_start"] = SpeechTime(window.End);
        return result;
    }
}
