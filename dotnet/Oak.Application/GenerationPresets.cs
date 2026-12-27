using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationAdapter
{
    /// <summary>Build the preset request and result selectors for this provider.</summary>
    internal static GenerationAdapter Preset(GenerationProfile profile, GenerationRequest request)
    {
        var poll = new JsonObject { ["id"] = "id", ["status"] = "status" };
        var spec = new JsonObject { ["poll"] = poll };
        var body = new JsonObject { ["model"] = "{{model}}" };
        spec["body"] = body;
        switch (profile.Provider)
        {
            case "runway":
                spec["headers"] = new JsonObject { ["X-Runway-Version"] = "2024-11-06" };
                spec["path"] = !request.Video ? "text_to_image" :
                    request.Reference == null ? "text_to_video" : "image_to_video";
                body["promptText"] = "{{prompt}}";
                body["ratio"] = $"{request.Width}:{request.Height}";
                if (request.Video)
                {
                    body["duration"] = "{{seconds}}";
                    body["promptImage"] = "{{reference}}";
                }
                else if (request.Reference != null)
                    body["referenceImages"] = new JsonArray(new JsonObject { ["uri"] = "{{reference}}", ["tag"] = "ref" });
                poll["path"] = "tasks/{{id}}";
                poll["success"] = new JsonArray("SUCCEEDED");
                poll["failure"] = new JsonArray("FAILED", "CANCELED", "CANCELLED");
                spec["result"] = "output.0";
                break;

            case "replicate":
                // Official models use owner/name in the route. Input schemas differ by model.
                var parts = profile.Model.Split('/');
                if (parts.Length != 2 || parts.Any(s => s.Length == 0 || s is "." or ".." ||
                    s.Any(c => !char.IsAsciiLetterOrDigit(c) && !"-_.".Contains(c))))
                    throw new ArgumentException("Replicate requires owner/model");
                spec["path"] = $"models/{profile.Model}/predictions";
                var input = new JsonObject { ["prompt"] = "{{prompt}}", ["aspect_ratio"] = "{{ratio}}" };
                if (request.Video) input["duration"] = "{{seconds}}";
                if (request.Reference != null && profile.Model == "black-forest-labs/flux-schnell")
                    throw new ArgumentException("FLUX Schnell does not take a reference");
                input[request.Video ? "start_image" : "image"] = "{{reference}}";
                spec["body"] = new JsonObject { ["input"] = input };
                poll["path"] = "predictions/{{id}}";
                poll["success"] = new JsonArray("succeeded");
                poll["failure"] = new JsonArray("failed", "canceled", "aborted");
                spec["result"] = "output";
                break;

            case "luma":
                // Dream Machine keyframes require public URLs. Never publish local frames implicitly.
                if (request.Reference != null) throw new ArgumentException("Luma requires a hosted reference");
                spec["path"] = "generations";
                body["prompt"] = "{{prompt}}";
                body["duration"] = $"{request.Seconds}s";
                body["aspect_ratio"] = "{{ratio}}";
                body["resolution"] = request.Height switch
                {
                    540 => "540p", 720 => "720p", 1080 => "1080p", 2160 => "4k",
                    _ => throw new ArgumentException("Unsupported Luma resolution")
                };
                poll["path"] = "generations/{{id}}";
                poll["status"] = "state";
                poll["success"] = new JsonArray("completed");
                poll["failure"] = new JsonArray("failed");
                spec["result"] = "assets.video";
                break;
            default: throw Invalid();
        }
        return new(spec);
    }
}
