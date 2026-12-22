using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    // Bound a single JSON document or event, not the cumulative wire
    // traffic of a stream. Many services repeat metadata on every token.
    private const int CompletionResponseLimit = 16 * 1024 * 1024;

    private sealed class StreamedToolCall
    {
        public StringBuilder Id { get; } = new();
        public StringBuilder Type { get; } = new();
        public StringBuilder Name { get; } = new();
        public StringBuilder Arguments { get; } = new();

        public JsonObject ToJson() => new()
        {
            ["id"] = Id.ToString(),
            ["type"] = Type.ToString(),
            ["function"] = new JsonObject
            {
                ["name"] = Name.ToString(),
                ["arguments"] = Arguments.ToString()
            }
        };
    }

    private static string? StreamString(JsonNode? value, string error)
    {
        if (value is null) return null;
        if (value is JsonValue scalar && scalar.TryGetValue(out string? text)) return text;
        throw new JsonException(error);
    }

    private static JsonObject CompletionMessage(JsonNode? json)
    {
        if (json?["choices"] is not JsonArray { Count: > 0 } choices ||
            choices[0]?["message"] is not JsonObject message)
            throw new JsonException("Missing assistant message");
        return message;
    }

    private async Task<JsonObject> CompleteAsync(string payload, Action<string>? delta, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(client.Timeout);
        var token = timeout.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

            var encoding = new UTF8Encoding(false, true);
            using var body = new MemoryStream();
            using var line = new MemoryStream();
            var eventData = new StringBuilder();
            var content = new StringBuilder();
            var calls = new SortedDictionary<int, StreamedToolCall>();
            int decodedSize = 0;
            void Charge(int size)
            {
                if (size > CompletionResponseLimit - decodedSize)
                    throw new InvalidDataException("Response too large");
                decodedSize += size;
            }
            bool hasEventData = false;
            bool sawEventData = false;
            bool done = false;

            JsonObject Message()
            {
                var message = new JsonObject { ["role"] = "assistant" };
                if (content.Length > 0) message["content"] = content.ToString();
                if (calls.Count > 0)
                {
                    var array = new JsonArray();
                    foreach (var call in calls.Values) array.Add((JsonNode)call.ToJson());
                    message["tool_calls"] = array;
                }
                if (content.Length == 0 && calls.Count == 0)
                    throw new JsonException("Missing assistant message");
                return message;
            }

            void ParseDelta(string data)
            {
                if (JsonNode.Parse(data) is not JsonObject chunk)
                    throw new JsonException("Missing assistant delta");
                if (chunk["choices"] is JsonArray { Count: 0 })
                {
                    // Mimo closes a stream with a usage-only trailer: an empty choices
                    // array carrying usage, then [DONE]. It has no delta to parse, and it
                    // arrives after the tool-call round the caller already returned, so
                    // dropping it keeps tool calls working. A missing or non-array
                    // choices member, or an empty one without usage, is still malformed.
                    if (chunk["usage"] is null)
                        throw new JsonException("Missing assistant delta");
                    return;
                }
                if (chunk["choices"] is not JsonArray { Count: > 0 } choices)
                    throw new JsonException("Missing assistant delta");
                if (choices[0]?["delta"] is not JsonObject change)
                    throw new JsonException("Missing assistant delta");
                string? text = StreamString(change["content"], "Invalid assistant delta");
                if (text is { Length: > 0 })
                {
                    Charge(text.Length);
                    content.Append(text);
                    delta?.Invoke(text);
                    token.ThrowIfCancellationRequested();
                }
                if (change["tool_calls"] is not { } node) return;
                if (node is not JsonArray fragments) throw new JsonException("Invalid tool call");
                foreach (var fragment in fragments)
                {
                    if (fragment is not JsonObject call ||
                        call["index"] is not JsonValue indexNode ||
                        !indexNode.TryGetValue(out int index) || index < 0)
                        throw new JsonException("Invalid tool call");
                    Charge(1);
                    if (!calls.TryGetValue(index, out var current))
                        calls.Add(index, current = new StreamedToolCall());
                    if (StreamString(call["id"], "Invalid tool call") is { } id) { Charge(id.Length); current.Id.Append(id); }
                    if (StreamString(call["type"], "Invalid tool call") is { } type) { Charge(type.Length); current.Type.Append(type); }
                    if (call["function"] is not { } functionNode) continue;
                    if (functionNode is not JsonObject function) throw new JsonException("Invalid tool call");
                    if (StreamString(function["name"], "Invalid tool call") is { } name)
                        { Charge(name.Length); current.Name.Append(name); }
                    if (StreamString(function["arguments"], "Invalid tool call") is { } arguments)
                        { Charge(arguments.Length); current.Arguments.Append(arguments); }
                }
            }

            void DispatchEvent()
            {
                if (!hasEventData) return;
                string data = eventData.ToString();
                eventData.Clear();
                hasEventData = false;
                if (data.Trim() == "[DONE]")
                {
                    done = true;
                    return;
                }
                if (data.Length > 0) ParseDelta(data);
            }

            void DispatchLine()
            {
                string value;
                try
                {
                    value = encoding.GetString(line.GetBuffer(), 0, (int)line.Length);
                }
                catch (DecoderFallbackException error)
                {
                    throw new JsonException("Invalid response encoding", error);
                }
                line.SetLength(0);
                if (value.Length == 0)
                {
                    DispatchEvent();
                    return;
                }
                if (value[0] == ':') return;
                if (value.StartsWith("data:", StringComparison.Ordinal))
                {
                    string data = value[5..];
                    if (data.StartsWith(' ')) data = data[1..];
                    if (hasEventData) eventData.Append('\n');
                    eventData.Append(data);
                    if (eventData.Length > CompletionResponseLimit)
                        throw new InvalidDataException("Response too large");
                    hasEventData = true;
                    sawEventData = true;
                }
                else if (value == "data")
                {
                    if (hasEventData) eventData.Append('\n');
                    if (eventData.Length > CompletionResponseLimit)
                        throw new InvalidDataException("Response too large");
                    hasEventData = true;
                    sawEventData = true;
                }
            }

            var buffer = new byte[16384];
            bool afterCarriageReturn = false;
            while (!done)
            {
                token.ThrowIfCancellationRequested();
                int count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (count == 0) break;
                // Some compatible endpoints return ordinary JSON even when
                // stream=true. Retain this fallback only until the first SSE event.
                if (!sawEventData) body.Write(buffer, 0, count);
                foreach (byte value in buffer.AsSpan(0, count))
                {
                    if (afterCarriageReturn)
                    {
                        afterCarriageReturn = false;
                        if (value == (byte)'\n') continue;
                    }
                    if (value == (byte)'\r' || value == (byte)'\n')
                    {
                        DispatchLine();
                        afterCarriageReturn = value == (byte)'\r';
                        if (done) break;
                    }
                    else
                    {
                        if (line.Length >= CompletionResponseLimit)
                            throw new InvalidDataException("Response too large");
                        line.WriteByte(value);
                    }
                }
                if (sawEventData) body.SetLength(0);
                else if (body.Length > CompletionResponseLimit)
                    throw new InvalidDataException("Response too large");
            }
            if (done) return Message();
            if (sawEventData) throw new JsonException("Incomplete assistant stream");
            return CompletionMessage(JsonNode.Parse(body.GetBuffer().AsSpan(0, (int)body.Length)));
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new TimeoutException("AI request timed out", error);
        }
    }
}
