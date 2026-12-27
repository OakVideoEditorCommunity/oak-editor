using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    /// <summary>Follow a ComfyUI workflow from submission through output lookup.</summary>
    private async Task<byte[]> ComfyAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(p.Workflow) || p.Workflow.Length > 4096)
            throw new ArgumentException("Invalid ComfyUI workflow path");
        if (new FileInfo(p.Workflow).Length > 4_194_304)
            throw new InvalidDataException("ComfyUI workflow too large");
        string template = await File.ReadAllTextAsync(p.Workflow, Encoding.UTF8, cancel).ConfigureAwait(false);
        if (JsonNode.Parse(ComfyNumericTemplate(template, r)) is not JsonObject workflow)
            throw new InvalidDataException("ComfyUI workflow must be a JSON object");

        string? image = null;
        if (ComfyHasImagePlaceholder(workflow))
        {
            if (r.Reference is not { Length: > 0 } reference)
                throw new InvalidDataException("ComfyUI workflow requires a reference image");
            image = await ComfyUploadAsync(p, reference, cancel).ConfigureAwait(false);
        }
        ComfySubstitute(workflow, r.Prompt, image, r);

        var queued = await SendAsync(p, HttpMethod.Post, "prompt",
            Json(new JsonObject { ["prompt"] = workflow }), cancel).ConfigureAwait(false);
        string id = ComfyText(queued, "prompt_id") ?? "";
        if (!ComfyValidId(id)) throw new InvalidDataException("Invalid ComfyUI prompt ID");

        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var history = await SendAsync(p, HttpMethod.Get, "history/" + id, null, cancel).ConfigureAwait(false);
            if (history.Count != 0 && !history.ContainsKey(id))
                throw new InvalidDataException("Invalid ComfyUI history response");
            if (history[id] is { } value)
            {
                if (value is not JsonObject entry) throw new InvalidDataException("Invalid ComfyUI history response");
                if (entry["status"] is JsonObject status && ComfyText(status, "status_str") == "error")
                    throw new InvalidDataException("ComfyUI generation failed");
                if (entry["outputs"] is JsonObject outputs)
                {
                    if (ComfyOutput(outputs, r.Video) is not { } output)
                        throw new InvalidDataException("ComfyUI response contained no media");
                    string route = "view?filename=" + Uri.EscapeDataString(output.Name) +
                        "&subfolder=" + Uri.EscapeDataString(output.Subfolder) + "&type=output";
                    return await ReadAsync(p, route, cancel).ConfigureAwait(false);
                }
                if (entry["status"] is JsonObject finished && finished["completed"]?.GetValue<bool>() == true)
                    throw new InvalidDataException("ComfyUI response contained no media");
            }
            await Task.Delay(250, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Prepare numeric substitutions without turning numbers into JSON strings.</summary>
    private static string ComfyNumericTemplate(string template, GenerationRequest r)
    {
        var output = new StringBuilder(template.Length + 32);
        bool quoted = false, escaped = false;
        for (int i = 0; i < template.Length;)
        {
            if (!quoted && template[i] == '{')
            {
                string? number = null;
                int length = 0;
                if (template.AsSpan(i).StartsWith("{{width}}", StringComparison.Ordinal))
                {
                    number = r.Width.ToString(CultureInfo.InvariantCulture);
                    length = "{{width}}".Length;
                }
                else if (template.AsSpan(i).StartsWith("{{height}}", StringComparison.Ordinal))
                {
                    number = r.Height.ToString(CultureInfo.InvariantCulture);
                    length = "{{height}}".Length;
                }
                else if (template.AsSpan(i).StartsWith("{{seconds}}", StringComparison.Ordinal))
                {
                    number = r.Seconds.ToString(CultureInfo.InvariantCulture);
                    length = "{{seconds}}".Length;
                }
                if (number != null)
                {
                    output.Append(number);
                    i += length;
                    continue;
                }
            }

            char c = template[i++];
            output.Append(c);
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
            }
            else if (c == '"') quoted = true;
        }
        return output.ToString();
    }

    /// <summary>Determine whether the workflow expects a reference upload.</summary>
    private static bool ComfyHasImagePlaceholder(JsonNode node)
    {
        if (node is JsonValue value)
            return value.TryGetValue<string>(out string? text) && text == "{{image}}";
        if (node is JsonObject obj) return obj.Any(property => property.Value is { } child && ComfyHasImagePlaceholder(child));
        if (node is JsonArray array) return array.Any(item => item is { } child && ComfyHasImagePlaceholder(child));
        return false;
    }

    /// <summary>Apply request values to the workflow for one submission.</summary>
    private static JsonNode? ComfySubstitute(JsonNode? node, string prompt, string? image, GenerationRequest r)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return text switch
            {
                "{{prompt}}" => JsonValue.Create(prompt),
                "{{image}}" => JsonValue.Create(image ?? throw new InvalidDataException("Missing reference image")),
                "{{width}}" => JsonValue.Create(r.Width),
                "{{height}}" => JsonValue.Create(r.Height),
                "{{seconds}}" => JsonValue.Create(r.Seconds),
                _ => node
            };
        }
        if (node is JsonObject obj)
        {
            foreach (var property in obj.ToArray())
            {
                var replacement = ComfySubstitute(property.Value, prompt, image, r);
                if (!ReferenceEquals(property.Value, replacement)) obj[property.Key] = replacement;
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                var replacement = ComfySubstitute(array[i], prompt, image, r);
                if (!ReferenceEquals(array[i], replacement)) array[i] = replacement;
            }
        }
        return node;
    }

    /// <summary>Upload a reference and return its workflow filename.</summary>
    private async Task<string> ComfyUploadAsync(GenerationProfile p, byte[] reference,
        CancellationToken cancel)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(reference);
        string mime = ImageMime(reference);
        content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(content, "image", "oak-" + Guid.NewGuid().ToString("N") + ImageExtension(mime));
        form.Add(new StringContent("input"), "type");
        form.Add(new StringContent("false"), "overwrite");
        var response = await SendAsync(p, HttpMethod.Post, "upload/image", form, cancel).ConfigureAwait(false);
        string name = ComfyText(response, "name") ?? "";
        string subfolder = ComfyText(response, "subfolder") ?? "";
        if (!ComfyValidFileName(name) || !ComfyValidSubfolder(subfolder) ||
            ComfyText(response, "type") is { } type && type != "input")
            throw new InvalidDataException("Invalid ComfyUI upload response");
        return subfolder.Length == 0 ? name : subfolder + "/" + name;
    }

    /// <summary>Locate generated media metadata in workflow history.</summary>
    private static (string Name, string Subfolder)? ComfyOutput(JsonObject outputs, bool video)
    {
        string[] kinds = video ? ["videos", "gifs", "images"] : ["images", "gifs", "videos"];
        foreach (string kind in kinds)
        {
            foreach (var property in outputs)
            {
                if (property.Value is not JsonObject node || node[kind] is not JsonArray media) continue;
                foreach (var item in media)
                {
                    if (item is not JsonObject file || ComfyText(file, "type") != "output") continue;
                    string name = ComfyText(file, "filename") ?? "";
                    string subfolder = ComfyText(file, "subfolder") ?? "";
                    if (!ComfyValidFileName(name) || !ComfyValidSubfolder(subfolder))
                        throw new InvalidDataException("Invalid ComfyUI output file");
                    return (name, subfolder);
                }
            }
        }
        return null;
    }

    /// <summary>Extract a string from a ComfyUI response.</summary>
    private static string? ComfyText(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;

    /// <summary>Constrain the prompt ID before constructing a history route.</summary>
    private static bool ComfyValidId(string id) =>
        id.Length is > 0 and <= 128 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Reject directory components in output filenames.</summary>
    private static bool ComfyValidFileName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("." or "..") &&
        !name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':');

    /// <summary>Check optional output subdirectories separately from filenames.</summary>
    private static bool ComfyValidSubfolder(string subfolder)
    {
        if (subfolder.Length == 0) return true;
        if (subfolder.Length > 1024 || subfolder.Any(c => char.IsControl(c) || c is '\\' or ':')) return false;
        return subfolder.Split('/').All(ComfyValidFileName);
    }
}
