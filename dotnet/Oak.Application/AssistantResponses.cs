using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    /// <summary>Keep renewable ChatGPT tokens on the two fixed first-party routes.</summary>
    private async Task AuthorizeAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        if (!chatGpt) return;
        if (request.RequestUri != ChatGptLogin.Endpoint && request.RequestUri != ChatGptLogin.Models)
            throw new InvalidOperationException("Invalid ChatGPT endpoint");
        var bearer = await ChatGptLogin.Current.AccessAsync(cancel).ConfigureAwait(false);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    }

    /// <summary>Translate the bounded Oak transcript at the wire boundary, after context reduction.</summary>
    internal static JsonObject ResponsesPayload(JsonObject body, bool plan)
    {
        var input = new JsonArray();
        var result = new JsonObject
        {
            ["model"] = (string?)body["model"], ["stream"] = true, ["store"] = false, ["input"] = input
        };
        if (plan) result["include"] = new JsonArray("reasoning.encrypted_content");
        foreach (var row in body["messages"]!.AsArray())
        {
            var message = row!.AsObject();
            string role = (string)message["role"]!;
            if (role == "tool")
            {
                input.Add((JsonNode)new JsonObject
                {
                    ["type"] = "function_call_output", ["call_id"] = (string?)message["tool_call_id"],
                    ["output"] = (string?)message["content"]
                });
                continue;
            }
            if (message["opaque"] is JsonArray reasoning)
                foreach (var item in reasoning) input.Add(item!.DeepClone());
            if (message["content"] is { } content)
            {
                var entry = new JsonObject { ["role"] = role == "system" ? "developer" : role };
                if (content is JsonArray parts)
                {
                    var converted = new JsonArray();
                    foreach (var part in parts)
                        converted.Add((JsonNode)((string?)part!["type"] == "image_url"
                            ? new JsonObject { ["type"] = "input_image", ["image_url"] = (string?)part["image_url"]!["url"] }
                            : new JsonObject { ["type"] = "input_text", ["text"] = (string?)part["text"] }));
                    entry["content"] = converted;
                }
                else entry["content"] = content.DeepClone();
                input.Add((JsonNode)entry);
            }
            if (message["tool_calls"] is not JsonArray calls) continue;
            foreach (var call in calls)
            {
                var invocation = call!["function"]!.DeepClone().AsObject();
                invocation["type"] = "function_call";
                invocation["call_id"] = (string?)call["id"];
                if (plan) invocation["namespace"] = "oak";
                input.Add((JsonNode)invocation);
            }
        }
        if (body["tools"] is JsonArray tools)
        {
            var functions = new JsonArray();
            foreach (var tool in tools)
            {
                var function = tool!["function"]!.DeepClone().AsObject();
                function["type"] = "function";
                function["strict"] = false;
                functions.Add((JsonNode)function);
            }
            result["tools"] = plan ? new JsonArray(new JsonObject
            {
                ["type"] = "namespace", ["name"] = "oak", ["description"] = "Oak video editor", ["tools"] = functions
            }) : functions;
        }
        return result;
    }

    /// <summary>Dispatch only complete calls. Encrypted reasoning stays inside the tool loop.</summary>
    internal static JsonObject ResponsesMessage(JsonNode? response)
    {
        const string invalid = "Invalid Responses output";
        if (response is not JsonObject) throw new JsonException(invalid);
        if (response["status"] is { } status && StreamString(status, invalid) != "completed" || response["output"] is not JsonArray output)
        {
            if (response["error"] is { } error && IsContextError(error.ToJsonString())) throw new ContextRejected();
            throw new JsonException("Incomplete Responses output");
        }
        var calls = new JsonArray();
        var opaque = new JsonArray();
        var text = new System.Text.StringBuilder();
        foreach (var item in output)
        {
            if (item is not JsonObject) throw new JsonException(invalid);
            switch (StreamString(item["type"], invalid) ?? throw new JsonException(invalid))
            {
                case "message":
                    if (item["content"] is not JsonArray parts) throw new JsonException(invalid);
                    foreach (var part in parts)
                    {
                        if (part is not JsonObject) throw new JsonException(invalid);
                        text.Append(StreamString(part["text"], invalid) ?? StreamString(part["refusal"], invalid));
                    }
                    break;
                case "reasoning" when item["encrypted_content"] != null:
                    opaque.Add(item.DeepClone());
                    break;
                case "function_call":
                    calls.Add((JsonNode)new JsonObject
                    {
                        ["id"] = StreamString(item["call_id"], invalid), ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = StreamString(item["name"], invalid),
                            ["arguments"] = StreamString(item["arguments"], invalid)
                        }
                    });
                    break;
            }
        }
        var reply = new JsonObject { ["role"] = "assistant" };
        if (text.Length > 0) reply["content"] = text.ToString();
        if (calls.Count > 0) reply["tool_calls"] = calls;
        if (opaque.Count > 0) reply["opaque"] = opaque;
        return reply;
    }
}
