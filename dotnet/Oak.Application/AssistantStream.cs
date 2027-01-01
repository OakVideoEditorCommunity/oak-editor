using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    public event Action<string>? ReasoningReceived;
    internal TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(3);

    // Bound a single JSON document or event, not the cumulative wire
    // traffic of a stream. Many services repeat metadata on every token.
    private const int CompletionResponseLimit = 16 * 1024 * 1024;
    private const int RateLimitRetries = 2;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly string[] ReasoningFields = ["thinking", "reasoning_content", "reasoning"];

    private sealed class StreamedToolCall
    {
        public StringBuilder Id { get; } = new();
        public StringBuilder Type { get; } = new();
        public StringBuilder Name { get; } = new();
        public StringBuilder Arguments { get; } = new();

        /// <summary>Assemble the fragments of one streamed function call into a completion-compatible
        /// object.</summary>
        public JsonObject ToJson() => new()
        {
            ["id"] = Id.ToString(),
            ["type"] = Type.Length == 0 ? "function" : Type.ToString(),
            ["function"] = new JsonObject
            {
                ["name"] = Name.ToString(),
                ["arguments"] = Arguments.ToString()
            }
        };
    }

    /// <summary>Distinguish an omitted streaming field from a malformed non-string value.</summary>
    private static string? StreamString(JsonNode? value, string error)
    {
        if (value is null) return null;
        if (value is JsonValue scalar && scalar.TryGetValue(out string? text)) return text;
        throw new JsonException(error);
    }

    private sealed class ContextRejected : Exception { }

    /// <summary>Identify provider context-limit responses eligible for a compacted retry.</summary>
    private static bool IsContextError(string text) =>
        text.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("maximum context length", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("context window exceeded", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("context_length_error", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("input token count exceeds", StringComparison.OrdinalIgnoreCase);

    /// <summary>Extract the assistant message from a non-streaming completion envelope.</summary>
    private static JsonObject CompletionMessage(JsonNode? json)
    {
        if (json is JsonObject obj && obj["error"] is { } error && IsContextError(error.ToJsonString()))
            throw new ContextRejected();
        if (json?["choices"] is not JsonArray { Count: > 0 } choices ||
            choices[0]?["message"] is not JsonObject message)
            throw new JsonException("Missing assistant message");
        return message;
    }

    /// <summary>Retry-After for a 429, bounded so a server cannot stall the request indefinitely.</summary>
    private static TimeSpan RetryDelay(RetryConditionHeaderValue? header, int attempt)
    {
        TimeSpan delay = header?.Delta ?? (header?.Date is { } date
            ? date - DateTimeOffset.UtcNow
            : TimeSpan.FromSeconds(1 << attempt));
        if (delay < TimeSpan.Zero) return TimeSpan.Zero;
        return delay > MaxRetryDelay ? MaxRetryDelay : delay;
    }

    /// <summary>Retries a 429 only before any response body or tool call is consumed.</summary>
    private async Task<HttpResponseMessage> SendWithRetryAsync(string payload, CancellationTokenSource timeout)
    {
        var token = timeout.Token;
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            // Measure the actual encoded HTTP body, including the selected provider's tool schemas.
            if (request.Content.Headers.ContentLength > requestBudget) throw new ContextRejected();
            await AuthorizeAsync(request, token).ConfigureAwait(false);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < RateLimitRetries)
            {
                TimeSpan delay = RetryDelay(response.Headers.RetryAfter, attempt);
                response.Dispose();
                timeout.CancelAfter(IdleTimeout);
                await Task.Delay(delay, token).ConfigureAwait(false);
                timeout.CancelAfter(IdleTimeout);
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode;
                using (response)
                {
                    if (status == 413) throw new ContextRejected();
                    if (status is 400 or 422)
                    {
                        // Never surface provider payloads (possibly containing user data).
                        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                        byte[] prefix = new byte[8192];
                        int read = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, token).ConfigureAwait(false);
                        if (IsContextError(Encoding.UTF8.GetString(prefix, 0, read))) throw new ContextRejected();
                    }
                }
                throw new HttpRequestException($"HTTP {status}");
            }
            return response;
        }
    }

    /// <summary>Accept streamed events or a complete JSON response and return a single assistant
    /// message.</summary>
    private async Task<JsonObject> CompleteAsync(string payload, Action<string>? delta, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        // Each round has an inactivity deadline. Never extend the caller's cancellation token.
        timeout.CancelAfter(IdleTimeout);
        var token = timeout.Token;
        try
        {
            if (Responses) payload = ResponsesPayload(JsonNode.Parse(payload)!.AsObject(), chatGpt).ToJsonString(WireJson);
            using var response = await SendWithRetryAsync(payload, timeout).ConfigureAwait(false);
            timeout.CancelAfter(IdleTimeout);
            bool jsonBody = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) == true;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

            var encoding = new UTF8Encoding(false, true);
            using var body = new MemoryStream();
            using var line = new MemoryStream();
            var eventData = new StringBuilder();
            var content = new StringBuilder();
            var calls = new SortedDictionary<int, StreamedToolCall>();
            int decodedSize = 0;
            // Account for decoded text and tool fragments without overflowing the response budget.
            void Charge(int size)
            {
                if (size > CompletionResponseLimit - decodedSize)
                    throw new InvalidDataException("Response too large");
                decodedSize += size;
                // Text, reasoning and tool fragments count as progress. SSE comments do not.
                if (size > 0) timeout.CancelAfter(IdleTimeout);
            }
            bool hasEventData = false;
            bool sawEventData = false;
            bool done = false;
            JsonObject? completed = null;

            // Forward provider-supplied reasoning separately from the visible answer.
            void EmitReasoning(JsonObject source)
            {
                foreach (string field in ReasoningFields)
                {
                    if (source[field] is not JsonValue value || !value.TryGetValue<string>(out var reasoning) ||
                        string.IsNullOrEmpty(reasoning)) continue;
                    Charge(reasoning.Length);
                    ReasoningReceived?.Invoke(reasoning);
                    token.ThrowIfCancellationRequested();
                    break;
                }
            }

            // Build the final assistant record from accumulated text and indexed function calls.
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

            // Merge a completion chunk by tool index because arguments can span multiple events.
            void ParseDelta(string data)
            {
                if (JsonNode.Parse(data) is not JsonObject chunk)
                    throw new JsonException("Missing assistant delta");
                if (chunk["error"] is { } error && IsContextError(error.ToJsonString())) throw new ContextRejected();
                if (Responses)
                {
                    switch (StreamString(chunk["type"], "Invalid Responses event") ?? throw new JsonException("Missing Responses event"))
                    {
                        case "response.output_text.delta":
                        case "response.refusal.delta":
                            string part = StreamString(chunk["delta"], "Invalid Responses delta") ?? "";
                            Charge(part.Length);
                            delta?.Invoke(part);
                            break;
                        case "response.reasoning_summary_text.delta":
                            string summary = StreamString(chunk["delta"], "Invalid Responses delta") ?? "";
                            Charge(summary.Length);
                            ReasoningReceived?.Invoke(summary);
                            break;
                        case "response.function_call_arguments.delta":
                        case "response.reasoning_text.delta":
                        case "response.custom_tool_call_input.delta":
                            Charge(StreamString(chunk["delta"], "Invalid Responses delta")?.Length ?? 0);
                            break;
                        case "response.in_progress":
                        case "response.created":
                        case "response.output_item.added":
                        case "response.output_item.done":
                        case "response.content_part.added":
                            Charge(1);
                            break;
                        case "response.completed":
                            completed = ResponsesMessage(chunk["response"]);
                            done = true;
                            break;
                        case "response.failed":
                        case "response.incomplete":
                        case "error":
                            if (IsContextError(data)) throw new ContextRejected();
                            throw new JsonException("Responses request failed");
                    }
                    return;
                }
                JsonObject? change = null;
                if (chunk["choices"] is { } choicesNode)
                {
                    if (choicesNode is not JsonArray choices)
                        throw new JsonException("Missing assistant delta");
                    if (choices.Count > 0)
                    {
                        if (choices[0] is not JsonObject choice)
                            throw new JsonException("Missing assistant delta");
                        // A finish chunk may omit delta; any other shape is malformed.
                        change = choice["delta"] switch
                        {
                            JsonObject delta => delta,
                            null when choice["finish_reason"] is not null => null,
                            _ => throw new JsonException("Missing assistant delta")
                        };
                    }
                    else if (chunk["usage"] is not JsonObject)
                        throw new JsonException("Missing assistant delta");
                }
                else if (chunk["usage"] is not JsonObject)
                    throw new JsonException("Missing assistant delta");
                // Usage-only chunks and empty deltas are valid and carry nothing.
                if (change is null) return;
                EmitReasoning(change);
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
                    if (fragment is not JsonObject call) throw new JsonException("Invalid tool call fragment");
                    // Some compatible servers omit the index for a single function.
                    // Never merge ambiguous parallel calls into a single edit.
                    int index = 0;
                    if (call["index"] is null)
                    {
                        if (fragments.Count != 1 || calls.Count > 1 || (calls.Count == 1 && !calls.ContainsKey(0)))
                            throw new JsonException("Ambiguous tool call index");
                    }
                    else if (call["index"] is not JsonValue indexNode ||
                        !indexNode.TryGetValue(out index) || index < 0)
                        throw new JsonException("Invalid tool call index");
                    Charge(1);
                    if (!calls.TryGetValue(index, out var current))
                        calls.Add(index, current = new StreamedToolCall());
                    if (StreamString(call["id"], "Invalid tool call") is { } id) { Charge(id.Length); if (!current.Id.Equals(id.AsSpan())) current.Id.Append(id); }
                    if (StreamString(call["type"], "Invalid tool call") is { } type) { Charge(type.Length); if (!current.Type.Equals(type.AsSpan())) current.Type.Append(type); }
                    if (call["function"] is not { } functionNode) continue;
                    if (functionNode is not JsonObject function) throw new JsonException("Invalid tool call");
                    if (StreamString(function["name"], "Invalid tool call") is { } name)
                        { Charge(name.Length); if (!current.Name.Equals(name.AsSpan())) current.Name.Append(name); }
                    if ((function["arguments"] is JsonObject obj ? obj.ToJsonString() :
                        StreamString(function["arguments"], "Invalid tool arguments")) is { } arguments)
                        { Charge(arguments.Length); current.Arguments.Append(arguments); }
                }
            }

            // Process all data lines in a single event as one completion payload.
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

            // Decode a complete UTF-8 line before interpreting event boundaries or data fields.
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
                if (jsonBody && !sawEventData) timeout.CancelAfter(IdleTimeout);
                // Some compatible endpoints return ordinary JSON even when
                // stream=true. Retain this fallback only until the first SSE event.
                if (!sawEventData) body.Write(buffer, 0, count);
                foreach (byte value in buffer.AsSpan(0, count))
                {
                    // CR and LF may arrive in different reads. Counting the LF as another line
                    // would dispatch a partial event at a boundary the server never sent.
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
            if (done && Responses) return completed ?? throw new JsonException("Incomplete Responses stream");
            if (done) return Message();
            if (sawEventData) throw new JsonException("Incomplete assistant stream");
            var document = JsonNode.Parse(body.GetBuffer().AsSpan(0, (int)body.Length));
            var message = Responses ? ResponsesMessage(document) : CompletionMessage(document);
            EmitReasoning(message);
            foreach (string field in ReasoningFields) message.Remove(field);
            return message;
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new TimeoutException("AI request timed out", error);
        }
    }
}
