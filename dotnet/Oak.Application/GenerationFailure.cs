namespace Oak.Application;

// Only controlled categories cross the chat boundary. Response bodies can
// contain secrets, signed URLs or the user's prompt. Never retry a paid job.
internal sealed class GenerationFailure(string code) : Exception(code)
{
    /// <summary>Classify transport failures without exposing the entire exception.</summary>
    internal static GenerationFailure From(Exception error) => new(error switch
    {
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        HttpRequestException => "network",
        TimeoutException or OperationCanceledException => "timeout",
        ArgumentException => "parameters",
        InvalidDataException or System.Text.Json.JsonException or FormatException => "response",
        _ => "service"
    });
}
