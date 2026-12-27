using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

/// <summary>Declarative media API. Only JSON values can vary per invocation.
/// Routes and header names are fixed by the user before the assistant runs.</summary>
public sealed partial class GenerationAdapter
{
    /// <summary>Supply editable examples for immediate image results and asynchronous video jobs.</summary>
    public static string Example(bool video) => video ? """
        {
          "auth": "bearer",
          "path": "videos",
          "body": {"model":"{{model}}","prompt":"{{prompt}}","duration":"{{seconds}}","image":"{{reference}}"},
          "poll": {
            "id":"id", "path":"jobs/{{id}}", "status":"status",
            "success":["done"], "failure":["failed","cancelled"], "interval":2
          },
          "result": "output.url"
        }
        """ : """
        {
          "auth": "bearer",
          "path": "images/generations",
          "body": {"model":"{{model}}","prompt":"{{prompt}}","width":"{{width}}","height":"{{height}}"},
          "result": "data.0.url",
          "format": "url"
        }
        """;

    internal record Polling(string Id, string Path, JsonObject? Body, string Status,
        HashSet<string> Success, HashSet<string> Failure, int Interval);
    internal readonly string Path, Format, Result, Auth, Prefix;
    internal readonly JsonObject Body;
    internal readonly Polling? Poll;
    internal readonly Dictionary<string,string> Headers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keep malformed template content out of errors.</summary>
    private static ArgumentException Invalid() => new("Invalid generation adapter template");

    /// <summary>Parse a bounded JSON template before contacting the provider.</summary>
    internal static GenerationAdapter Parse(string text)
    {
        if (text.Length > 32768) throw Invalid();
        try
        {
            return new(JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 20 }) as JsonObject ?? throw Invalid());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw Invalid(); }
    }

    /// <summary>Validate submission, polling and result selection as a unit.</summary>
    private GenerationAdapter(JsonObject spec)
    {
        // Reject unknown fields so misspelled options cannot silently disappear.
        static void Fields(JsonObject obj, params string[] allowed)
        {
            if (obj.Any(e => !allowed.Contains(e.Key) || e.Value == null)) throw Invalid();
        }
        // Restrict routes to the service and allow job substitution only when polling.
        static string SafePath(string? path, bool poll = false)
        {
            if (string.IsNullOrEmpty(path)) throw Invalid();
            string check = poll ? path.Replace("{{id}}", "id") : path;
            if (check.StartsWith("//", StringComparison.Ordinal) ||
                check.Any(c => !char.IsAsciiLetterOrDigit(c) && !"-_./".Contains(c)) ||
                check.Split('/').Any(s => s is "." or "..")) throw Invalid();
            return path;
        }
        // Validate a provider response field path.
        static string Selector(JsonNode? node)
        {
            string value = (string?)node ?? throw Invalid();
            if (value.Split('.').Any(string.IsNullOrWhiteSpace) || value.Contains("{{")) throw Invalid();
            return value;
        }
        // Require a nonempty set of polling states.
        static HashSet<string> States(JsonNode? node)
        {
            if (node is not JsonArray { Count: > 0 } list) throw Invalid();
            return list.Select(Selector).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        // Check custom header syntax before sending requests.
        static void Header(string name, string value)
        {
            if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
                name.ToLowerInvariant() is "host" or "authorization" or "cookie" or "connection" or "transfer-encoding"
                    or "upgrade" or "te" or "trailer" or "expect" or "forwarded" or "via" ||
                new[] {"Content-", "Proxy-", "X-Forwarded-", "Sec-"}
                    .Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase)) ||
                value.Any(c => c < 32 || c > 126) || value.Contains("{{")) throw Invalid();
        }

        Fields(spec, "path","body","auth","prefix","headers","format","result","poll");
        Path = SafePath((string?)spec["path"]);
        Body = spec["body"] as JsonObject ?? throw Invalid();
        Format = (string?)spec["format"] ?? "url";
        if (Format is not ("url" or "base64" or "binary")) throw Invalid();
        Result = Format == "binary" ? "" : Selector(spec["result"]);
        Auth = (string?)spec["auth"] ?? "bearer";
        Prefix = (string?)spec["prefix"] ?? (Auth == "bearer" ? "Bearer " : "");
        Header(Auth, Prefix);
        foreach (var (key, node) in spec["headers"]?.AsObject() ?? new JsonObject())
        {
            string value = (string?)node ?? throw Invalid();
            Header(key, value);
            if (key.Equals(Auth, StringComparison.OrdinalIgnoreCase) || !Headers.TryAdd(key, value)) throw Invalid();
        }
        if (spec["poll"] is JsonNode settings)
        {
            var poll = settings.AsObject();
            Fields(poll,"id","path","body","status","success","failure","interval");
            Poll = new(Selector(poll["id"]), SafePath((string?)poll["path"], true), poll["body"]?.AsObject(),
                Selector(poll["status"]), States(poll["success"]), States(poll["failure"]), (int?)poll["interval"] ?? 2);
            if (Format == "binary" || Poll.Interval is < 1 or > 30 || Poll.Success.Overlaps(Poll.Failure) ||
                !Poll.Path.Contains("{{id}}") && Poll.Body == null) throw Invalid();
        }

        // Check both bodies before a paid submission. Bound reference expansion to one copy per request.
        ValidateBody(Body, false);
        if (Poll?.Body != null) ValidateBody(Poll.Body, true);
    }

    /// <summary>Dry-run substitutions to detect unsupported placeholders.</summary>
    private static void ValidateBody(JsonNode body, bool poll)
    {
        int references = 0;
        Expand(body, token =>
        {
            switch (token)
            {
                case "{{reference}}" or "{{base64}}" when ++references == 1:
                case "{{id}}" when poll:
                case "{{model}}" or "{{prompt}}" or "{{width}}" or "{{height}}" or "{{seconds}}" or "{{ratio}}":
                    return null;
                default: throw Invalid();
            }
        });
    }

    /// <summary>Substitute typed JSON values so prompt content cannot alter the request
    /// structure.</summary>
    internal static JsonNode? Expand(JsonNode? node, Func<string,JsonNode?> resolve)
    {
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var (key, value) in obj)
            {
                if (key.Contains("{{")) throw Invalid();
                var item = Expand(value, resolve);
                if (item != null || value == null) result[key] = item;
            }
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var value in array)
            {
                var item = Expand(value, resolve);
                if (item != null || value == null) result.Add(item);
            }
            return result;
        }
        if (node is JsonValue v && v.TryGetValue<string>(out var text) && text.Contains("{{"))
            return resolve(text);
        return node?.DeepClone();
    }
}
