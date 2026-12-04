using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Google Gemini generateContent.
///
/// Two details are deliberate. The key goes in the <c>x-goog-api-key</c> header and never in the
/// documented <c>?key=</c> query parameter, because a query string is logged by proxies, caches
/// and the server itself — a secret does not belong in a URL. And the schema is sent in Gemini's
/// own restricted OpenAPI dialect (see <see cref="AiVerdictSchema.ForGemini"/>), which rejects
/// <c>additionalProperties</c> and wants uppercase type names.
/// </summary>
public sealed class GeminiVisionProvider : AiVisionProviderBase
{
    public const string ApiHost = "https://generativelanguage.googleapis.com";

    public GeminiVisionProvider(HttpClient http, string apiKey, string model, int timeoutSeconds)
        : base(http, apiKey, model, timeoutSeconds)
    {
    }

    public override string ProviderId => AiModels.Gemini;

    protected override string BuildUrl() =>
        $"{ApiHost}/v1beta/models/{Uri.EscapeDataString(Model)}:generateContent";

    protected override void ApplyAuth(HttpRequestMessage message) =>
        message.Headers.TryAddWithoutValidation("x-goog-api-key", ApiKey);

    protected override JsonObject BuildBody(AiVisionRequest request)
    {
        var parts = ImageAndLabelParts(
            request,
            image => new JsonObject
            {
                ["inlineData"] = new JsonObject
                {
                    ["mimeType"] = image.MediaType,
                    ["data"] = Convert.ToBase64String(image.Data)
                }
            },
            text => new JsonObject { ["text"] = text });

        var generationConfig = new JsonObject
        {
            ["maxOutputTokens"] = request.MaxOutputTokens,
            ["temperature"] = 0
        };

        if (request.StructuredOutput)
        {
            generationConfig["responseMimeType"] = "application/json";
            generationConfig["responseSchema"] = request.EffectiveSchema.ForGemini();
        }

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = request.SystemPrompt } }
            },
            ["contents"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["parts"] = parts }
            },
            ["generationConfig"] = generationConfig
        };
    }

    protected override (string? Payload, int? InputTokens, int? OutputTokens) ReadResponse(JsonElement root, bool structured)
    {
        int? inputTokens = null, outputTokens = null;
        if (root.TryGetProperty("usageMetadata", out var usage))
        {
            inputTokens = ReadInt(usage, "promptTokenCount");
            outputTokens = ReadInt(usage, "candidatesTokenCount");
        }

        if (!root.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            return (null, inputTokens, outputTokens);
        }

        if (!candidates[0].TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
        {
            return (null, inputTokens, outputTokens);
        }

        // Gemini may split one JSON payload over several text parts, so they are concatenated
        // rather than taking the first.
        var builder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object
                && part.TryGetProperty("text", out var text)
                && text.ValueKind == JsonValueKind.String)
            {
                builder.Append(text.GetString());
            }
        }

        return (builder.Length == 0 ? null : builder.ToString(), inputTokens, outputTokens);
    }
}
