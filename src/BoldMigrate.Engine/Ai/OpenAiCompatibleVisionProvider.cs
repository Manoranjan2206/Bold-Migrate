using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// OpenAI chat completions, and Azure OpenAI, which speaks the same wire format.
///
/// The two differ only in routing and authentication: Azure puts the model in the URL as a
/// deployment name and authenticates with <c>api-key</c>, where OpenAI puts the model in the body
/// and uses a bearer token. Azure is also the only provider whose host the operator supplies, so
/// it is the only one that needs an SSRF check — see <c>AiProviderFactory</c>, which refuses to
/// construct an Azure provider for a host <c>OutboundUrlGuard</c> rejects.
/// </summary>
public sealed class OpenAiCompatibleVisionProvider : AiVisionProviderBase
{
    public const string PublicApiHost = "https://api.openai.com";
    public const string AzureApiVersion = "2024-10-21";

    private readonly bool _azure;
    private readonly string _endpoint;

    private OpenAiCompatibleVisionProvider(
        HttpClient http, string apiKey, string model, int timeoutSeconds, bool azure, string endpoint)
        : base(http, apiKey, model, timeoutSeconds)
    {
        _azure = azure;
        _endpoint = endpoint.TrimEnd('/');
    }

    public static OpenAiCompatibleVisionProvider ForOpenAi(HttpClient http, string apiKey, string model, int timeoutSeconds) =>
        new(http, apiKey, model, timeoutSeconds, azure: false, PublicApiHost);

    /// <summary>
    /// <paramref name="deployment"/> is what Azure calls the model, so it is passed as the model.
    /// </summary>
    public static OpenAiCompatibleVisionProvider ForAzure(
        HttpClient http, string apiKey, string endpoint, string deployment, int timeoutSeconds) =>
        new(http, apiKey, deployment, timeoutSeconds, azure: true, endpoint);

    public override string ProviderId => _azure ? AiModels.AzureOpenAi : AiModels.OpenAi;

    protected override string BuildUrl() =>
        _azure
            ? $"{_endpoint}/openai/deployments/{Uri.EscapeDataString(Model)}/chat/completions?api-version={AzureApiVersion}"
            : $"{PublicApiHost}/v1/chat/completions";

    protected override void ApplyAuth(HttpRequestMessage message)
    {
        if (_azure) message.Headers.TryAddWithoutValidation("api-key", ApiKey);
        else message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ApiKey);
    }

    protected override JsonObject BuildBody(AiVisionRequest request)
    {
        var content = ImageAndLabelParts(
            request,
            image => new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject
                {
                    ["url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Data)}",
                    ["detail"] = "high"
                }
            },
            text => new JsonObject { ["type"] = "text", ["text"] = text });

        var body = new JsonObject
        {
            // Azure takes the model from the URL, but sending it too is accepted and keeps the
            // request identical between the two.
            ["model"] = request.Model,
            ["max_completion_tokens"] = request.MaxOutputTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = content }
            }
        };

        if (request.StructuredOutput)
        {
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = request.EffectiveSchema.Name,
                    ["strict"] = true,
                    ["schema"] = request.EffectiveSchema.ForOpenAiStrict()
                }
            };
        }

        return body;
    }

    protected override (string? Payload, int? InputTokens, int? OutputTokens) ReadResponse(JsonElement root, bool structured)
    {
        int? inputTokens = null, outputTokens = null;
        if (root.TryGetProperty("usage", out var usage))
        {
            inputTokens = ReadInt(usage, "prompt_tokens");
            outputTokens = ReadInt(usage, "completion_tokens");
        }

        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return (null, inputTokens, outputTokens);
        }

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message)) return (null, inputTokens, outputTokens);

        // A refusal is a successful HTTP call that deliberately returns no content; surfacing it
        // beats reporting "no usable content".
        if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
        {
            var text = refusal.GetString();
            if (!string.IsNullOrWhiteSpace(text)) return (null, inputTokens, outputTokens);
        }

        if (!message.TryGetProperty("content", out var content)) return (null, inputTokens, outputTokens);

        return (content.ValueKind == JsonValueKind.String ? content.GetString() : content.GetRawText(),
            inputTokens, outputTokens);
    }
}
