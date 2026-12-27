using System.Net.Http;
using System.Text.Json;

namespace Oak.Application;

public enum AssistantFailureKind
{
    Stopped,
    Config,
    Network,
    Api,
    Timeout,
    BadResponse,
    TooLarge,
    ToolLimit,
    Generation,
    Unknown
}

public readonly record struct AssistantFailure(AssistantFailureKind Kind, string Detail);

/// <summary>Pure rules and failure classification shared by the assistant panel and its tests.</summary>
public static class AssistantChat
{
    /// <summary>A send needs configuration and a non-empty draft; an active run queues instead of blocking.</summary>
    public static bool CanSend(bool configured, bool draftNonEmpty) => configured && draftNonEmpty;

    /// <summary>Plain Enter sends; Shift+Enter stays with the composer and pending prompts own Enter.</summary>
    public static bool EnterSends(string key, bool shift, bool pendingConfirm) =>
        key == "enter" && !shift && !pendingConfirm;

    /// <summary>A poller or completion callback spawned for an older run must not touch the new one.</summary>
    public static bool GenerationStale(long current, long spawned) => current != spawned;

    /// <summary>
    /// Status strip precedence: error (with its concrete detail), then a queued line,
    /// then the busy line with optional progress text.
    /// </summary>
    public static string? ComposeStatus(string? errorText, string? errorDetail,
        string? queuedText, bool busy, string? busyText, string? progress)
    {
        if (!string.IsNullOrEmpty(errorText))
        {
            string detail = errorDetail?.Trim() ?? "";
            return detail.Length == 0 ? errorText : $"{errorText} — {detail}";
        }
        if (!string.IsNullOrEmpty(queuedText)) return queuedText;
        if (busy)
        {
            string text = busyText?.Trim() ?? "";
            string step = progress?.Trim() ?? "";
            if (step.Length == 0) return text.Length == 0 ? null : text;
            return text.Length == 0 ? step : $"{text} — {step}";
        }
        return null;
    }

    /// <summary>Select the user-facing failure category, distinguishing an explicit stop from transport
    /// cancellation.</summary>
    public static AssistantFailure Classify(Exception error, bool stopRequested)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is GenerationFailure generation) return new(AssistantFailureKind.Generation, generation.Message);
        if (error is OperationCanceledException)
            return stopRequested
                ? new(AssistantFailureKind.Stopped, "")
                : new(AssistantFailureKind.Timeout, Detail(error));
        if (error is TimeoutException)
            return new(AssistantFailureKind.Timeout, Detail(error));
        if (error is HttpRequestException http)
        {
            // Oak.Application.Assistant throws HttpRequestException("HTTP 503")
            // without attaching StatusCode, so the message prefix is the signal too.
            bool serviceError = http.StatusCode is not null ||
                http.Message.StartsWith("HTTP ", StringComparison.OrdinalIgnoreCase);
            return serviceError
                ? new(AssistantFailureKind.Api, Detail(error))
                : new(AssistantFailureKind.Network, Detail(error));
        }
        if (error is JsonException)
            return new(AssistantFailureKind.BadResponse, Detail(error));
        if (error is InvalidDataException invalid)
        {
            string message = invalid.Message;
            if (message.Contains("Tool limit", StringComparison.OrdinalIgnoreCase))
                return new(AssistantFailureKind.ToolLimit, Detail(error));
            if (message.Contains("Context too large", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("Response too large", StringComparison.OrdinalIgnoreCase))
                return new(AssistantFailureKind.TooLarge, Detail(error));
            return new(AssistantFailureKind.BadResponse, Detail(error));
        }
        if (error is ArgumentException argument)
        {
            string message = argument.Message;
            if (message.Contains("OAK_AI_BASE_URL", StringComparison.Ordinal) ||
                message.Contains("Endpoint changed", StringComparison.Ordinal))
                return new(AssistantFailureKind.Config, Detail(error));
            if (message.Contains("Prompt too long", StringComparison.OrdinalIgnoreCase))
                return new(AssistantFailureKind.TooLarge, Detail(error));
            return new(AssistantFailureKind.Unknown, Detail(error));
        }
        if (error is InvalidOperationException operation)
        {
            if (operation.Message.Contains("AI_NOT_CONFIGURED", StringComparison.Ordinal))
                return new(AssistantFailureKind.Config, "");
            return new(AssistantFailureKind.Unknown, Detail(error));
        }
        return new(AssistantFailureKind.Unknown, Detail(error));
    }

    /// <summary>Bound the exception detail added to the status display.</summary>
    private static string Detail(Exception error)
    {
        string message = error.Message.Trim();
        if (message.Length == 0) return "";
        return message.Length <= 300 ? message : message[..300];
    }
}
