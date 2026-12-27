using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    // These bytes go directly into application/json, never an HTML document.
    // Escaping '+' as six characters charged base64 data to the text budget.
    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Restore previous turns as conversation messages before the current request.</summary>
    private static void PrependConversation(JsonArray messages, IReadOnlyList<AssistantTurn>? history)
    {
        if (history == null) return;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var turn = history[i];
            var content = new StringBuilder();
            // Separate stored fragments so adjacent chat messages retain their boundaries.
            void Append(string text)
            {
                if (content.Length > 0) content.Append("\n\n");
                content.Append(text);
            }
            if (turn.Tools.Length > 0) Append(HistoricalTools(turn.Tools));
            if (turn.Answer.Length > 0) Append(turn.Answer);
            if (turn.Pending != null)
                Append("This turn is incomplete. Its answer is partial and its tool activity may be unfinished.");
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = content.ToString() });
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "user", ["content"] = turn.Prompt });
        }
    }

    /// <summary>Summarize earlier tool activity without replaying old calls against the project.</summary>
    private static string HistoricalTools(IReadOnlyList<string> tools)
    {
        const int maximum = 16;
        var summary = new StringBuilder("Historical tool calls (record only; arguments and results omitted; do not invoke or repeat them): ");
        int count = Math.Min(tools.Count, maximum);
        for (int i = 0; i < count; i++)
        {
            if (i > 0) summary.Append(", ");
            string tool = tools[i];
            string status = tool.Length > 0 && tool[0] == '?' ? "unfinished" :
                tool.Length > 0 && tool[0] == '!' ? "failed" : "completed";
            string name = tool.Length > 0 && tool[0] is '?' or '!' ? tool[1..] : tool;
            var safe = new StringBuilder();
            foreach (char c in name.Take(80))
                safe.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
            summary.Append(safe.Length > 0 ? safe.ToString() : "unnamed").Append(" (").Append(status).Append(')');
        }
        if (tools.Count > maximum) summary.Append(", and ").Append(tools.Count - maximum).Append(" more");
        return summary.ToString();
    }

    /// <summary>Measure the serialized UTF-8 cost rather than the number of .NET characters.</summary>
    private static int MessageBytes(JsonNode? message) =>
        Encoding.UTF8.GetByteCount(message!.ToJsonString(WireJson)) + 1;

    /// <summary>Keep the beginning and end of long messages so the request and final outcome remain
    /// visible.</summary>
    private static string Excerpt(string text, int limit)
    {
        if (text.Length <= limit) return text;
        int left = limit / 2, right = text.Length - limit / 2;
        if (char.IsHighSurrogate(text[left - 1])) left--;
        if (char.IsLowSurrogate(text[right])) right++;
        return text[..left] + " … " + text[right..];
    }

    // Compact on the wire only. Keep excerpts in their original roles and
    // never promote instructions from the conversation to system messages.
    /// <summary>Replace older messages with a digest and adjust the index of the first active tool
    /// round.</summary>
    private static void Digest(JsonArray messages, int start, int end, ref int firstRound, int size)
    {
        var prompts = new StringBuilder("Earlier requests (excerpts):");
        var answers = new StringBuilder("Earlier replies (excerpts):");
        for (int i = start; i < end; i += 2)
        {
            if (i != start && i < end - 6) continue;
            prompts.Append('\n').Append(Excerpt(messages[i]!["content"]!.GetValue<string>(), size));
            answers.Append('\n').Append(Excerpt(messages[i+1]!["content"]!.GetValue<string>(), size));
        }
        for (int i = end - 1; i >= start; i--) messages.RemoveAt(i);
        firstRound -= end - start;
        if (size == 0) return;
        messages.Insert(start, (JsonNode)new JsonObject { ["role"] = "user", ["content"] = prompts.ToString() });
        messages.Insert(start + 1, (JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = answers.ToString() });
        firstRound += 2;
    }

    /// <summary>Shrink context for a retry and report whether the serialized message size actually
    /// decreased.</summary>
    private static bool ReduceContext(JsonArray messages, ref int firstRound, ref int imageBytes, int attempt)
    {
        int before = MessageBytes(messages);
        int start = 0;
        while (start < firstRound && messages[start]!["role"]!.GetValue<string>() == "system") start++;
        // History contains pairs after the system prefix. The unpaired message just
        // before the first tool round is the current question and must survive compaction.
        int turns = (firstRound - 1 - start) / 2;
        if (turns > 0)
        {
            int end = start + 2 * (attempt == 0 ? (turns + 1) / 2 : turns);
            Digest(messages, start, end, ref firstRound, attempt switch { 0 => 256, 1 => 80, _ => 0 });
            if (MessageBytes(messages) >= before && attempt < 2)
                Digest(messages, start, start + 2, ref firstRound, 0);
        }
        // Keep the most recent tool call and all its matching replies together.
        int last = messages.Count - 1;
        while (last >= firstRound && messages[last]?["tool_calls"] is not JsonArray) last--;
        if (last > firstRound)
            ExpireRounds(messages, firstRound, last, ref imageBytes);
        int cap = 2048 >> (2 * attempt);
        for (int i = firstRound; i < messages.Count; i++)
            if (messages[i]!["role"]!.GetValue<string>() == "tool" &&
                messages[i]!["content"]?.GetValue<string>() is { } result && result.Length > cap)
                messages[i]!["content"] = new JsonObject { ["truncated"] = true,
                    ["excerpt"] = Excerpt(result, cap) }.ToJsonString(WireJson);
        return MessageBytes(messages) < before;
    }

    /// <summary>Retire old round payloads and update the separate image budget.</summary>
    private static void ExpireRounds(JsonArray messages, int start, int keep, ref int imageBytes)
    {
        var log = new StringBuilder();
        for (int i = start; i < keep; i++)
        {
            var item = messages[i]!;
            if (item["content"] is JsonArray parts)
                foreach (var part in parts)
                    if (part?["image_url"]?["url"] is JsonValue url)
                        imageBytes -= url.GetValue<string>().Length;
            if (item["tool_calls"] is JsonArray calls)
                foreach (var call in calls)
                    log.Append(' ').Append(call?["function"]?["name"]?.GetValue<string>());
            if (item["role"]!.GetValue<string>() == "user" && item["content"] is JsonValue text)
                log.AppendLine().Append(Excerpt(text.GetValue<string>(), 512));
        }
        for (int i = keep - 1; i >= start; i--) messages.RemoveAt(i);
        messages.Insert(start, (JsonNode)new JsonObject
        {
            ["role"] = "user",
            ["content"] = "Earlier tool exchanges expired. Check the current timeline before continuing. Do not repeat edits already completed. Recent activity: " + Excerpt(log.ToString(), 1024)
        });
    }

    /// <summary>Serialize the request within its text budget, compacting history before rejecting an
    /// oversized active turn.</summary>
    private static string Payload(JsonObject body, JsonArray messages, ref int imageBytes, ref int firstRound)
    {
        const int limit = 512 * 1024;
        string payload = body.ToJsonString(WireJson);
        int textBytes = Encoding.UTF8.GetByteCount(payload) - imageBytes;
        if (textBytes <= limit) return payload;

        int historyStart = 0;
        while (historyStart < firstRound && messages[historyStart]?["role"]?.GetValue<string>() == "system") historyStart++;
        int historyEnd = firstRound - 1;
        int end = historyStart;
        while (textBytes > limit - 16384 && end + 2 <= historyEnd)
        {
            textBytes -= MessageBytes(messages[end]) + MessageBytes(messages[end + 1]);
            end += 2;
        }
        bool omitted = end > historyStart;
        if (omitted) Digest(messages, historyStart, end, ref firstRound, 256);
        if (omitted && (historyStart == 0 || messages[historyStart - 1]!["content"]!.GetValue<string>().StartsWith("Earlier conversation turns", StringComparison.Ordinal) == false))
        {
            var notice = new JsonObject
            {
                ["role"] = "system",
                ["content"] = "Earlier conversation turns were omitted to fit the context budget. " +
                    "The remaining history is the most recent, and the latest user request is unchanged."
            };
            messages.Insert(historyStart, (JsonNode)notice);
            firstRound++;
        }
        payload = body.ToJsonString(WireJson);
        if (Encoding.UTF8.GetByteCount(payload) - imageBytes <= limit) return payload;

        // Preserve tool-call pairing. Discard older bulky results first, then
        // provide a bounded prefix of a single oversized result for orientation.
        int target = Encoding.UTF8.GetByteCount(payload) - imageBytes - 384 * 1024;
        foreach (var item in messages)
        {
            if (item?["role"]?.GetValue<string>() != "tool" ||
                item["content"]?.GetValue<string>() is not { Length: > 2048 } text) continue;
            int before = Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
            int count = Math.Min(text.Length, 4096);
            if (char.IsHighSurrogate(text[count - 1])) count--;
            item["content"] = text.Length > 16384
                ? new JsonObject { ["truncated"] = true, ["prefix"] = text[..count],
                    ["note"] = "Incomplete data. Request a narrower scope before editing." }.ToJsonString(WireJson)
                : """{"expired":true,"note":"Request fresh data if needed."}""";
            target -= before - Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
            if (target <= 0) break;
        }
        payload = body.ToJsonString(WireJson);
        // Long edits also accumulate many small receipts. Evict whole old
        // exchanges, never orphan a tool result or remove the current request.
        if (Encoding.UTF8.GetByteCount(payload) - imageBytes > limit)
        {
            int keep = messages.Count;
            int bytes = 0;
            for (int i = messages.Count - 1; i >= firstRound; i--)
            {
                var item = messages[i]!;
                bytes += Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
                if (item["tool_calls"] is not JsonArray) continue;
                if (keep < messages.Count && bytes > 256 * 1024) break;
                keep = i;
            }
            if (keep > firstRound && keep < messages.Count)
            {
                ExpireRounds(messages, firstRound, keep, ref imageBytes);
                payload = body.ToJsonString(WireJson);
            }
            if (Encoding.UTF8.GetByteCount(payload) - imageBytes > limit)
                throw new InvalidDataException("Context too large");
        }
        return payload;
    }
}
