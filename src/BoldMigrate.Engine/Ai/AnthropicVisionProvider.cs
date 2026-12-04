using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Anthropic Messages API.
///
/// Structured output is obtained with <em>forced tool use</em> rather than a prompt instruction:
/// the verdict schema is declared as the tool's input_schema and <c>tool_choice</c> names it, so
/// the model has no path that returns prose. In practice this is the most reliable of the four
/// providers, which is why it is the shipped default.
/// </summary>
public sealed class AnthropicVisionProvider : AiVisionProviderBase
{
    public const string ApiHost = "https://api.anthropic.com";
    private const string AnthropicVersion = "2023-06-01";

    public AnthropicVisionProvider(HttpClient http, string apiKey, string model, int timeoutSeconds)
        : base(http, apiKey, model, timeoutSeconds)
    {
    }

    public override string ProviderId => AiModels.Anthropic;

    protected override string BuildUrl() => $"{ApiHost}/v1/messages";

    protected override void ApplyAuth(HttpRequestMessage message)
    {
        message.Headers.TryAddWithoutValidation("x-api-key", ApiKey);
        message.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
    }

    /// <summary>
    /// Anthropic answers every unusable credential with the same "invalid x-api-key", which leaves
    /// an operator who pasted a real-looking string with nowhere to go. The prefix says which kind
    /// of string it is, and the kinds fail for different reasons, so name the kind. Only the kind
    /// is reported — never the key, never a fragment of it.
    /// </summary>
    protected override string? DescribeAuthFailure()
    {
        if (ApiKey.StartsWith("sk-ant-oat", StringComparison.OrdinalIgnoreCase))
        {
            return "That key is a Claude subscription sign-in token (sk-ant-oat…), which the "
                 + "Anthropic API does not accept. Create an API key at console.anthropic.com.";
        }

        if (ApiKey.StartsWith("sk-ant-adm", StringComparison.OrdinalIgnoreCase))
        {
            return "That key is an Anthropic Admin key (sk-ant-adm…). Admin keys manage an "
                 + "organisation and cannot call the Messages API; use an API key (sk-ant-api…).";
        }

        if (!ApiKey.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase))
        {
            return "An Anthropic API key begins with sk-ant-; this one does not, so it is likely "
                 + "a key for another service or an incomplete copy.";
        }

        return "The key is shaped like an Anthropic API key, so it has most likely been revoked, "
             + "or belongs to an organisation or workspace without access to this model.";
    }

    protected override JsonObject BuildBody(AiVisionRequest request)
    {
        var content = ImageAndLabelParts(
            request,
            image => new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = image.MediaType,
                    ["data"] = Convert.ToBase64String(image.Data)
                }
            },
            text => new JsonObject { ["type"] = "text", ["text"] = text });

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = content }
            }
        };

        if (request.StructuredOutput)
        {
            body["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = request.EffectiveSchema.Name,
                    ["description"] = request.EffectiveSchema.Description,
                    ["input_schema"] = request.EffectiveSchema.Canonical()
                }
            };
            body["tool_choice"] = new JsonObject
            {
                ["type"] = "tool",
                ["name"] = request.EffectiveSchema.Name
            };
        }

        return body;
    }

    protected override (string? Payload, int? InputTokens, int? OutputTokens) ReadResponse(JsonElement root, bool structured)
    {
        int? inputTokens = null, outputTokens = null;
        if (root.TryGetProperty("usage", out var usage))
        {
            inputTokens = ReadInt(usage, "input_tokens");
            outputTokens = ReadInt(usage, "output_tokens");
        }

        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return (null, inputTokens, outputTokens);
        }

        var wanted = structured ? "tool_use" : "text";

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            if (!block.TryGetProperty("type", out var type) || type.GetString() != wanted) continue;

            if (structured && block.TryGetProperty("input", out var input))
            {
                return (input.GetRawText(), inputTokens, outputTokens);
            }

            if (!structured && block.TryGetProperty("text", out var text))
            {
                return (text.GetString(), inputTokens, outputTokens);
            }
        }

        return (null, inputTokens, outputTokens);
    }
}
