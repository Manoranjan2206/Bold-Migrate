using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoldReports.Convertor.CrystalReportToSSRS.AiAssistant;

internal sealed record ResolvedProviderConfig(
    string ProviderId,
    string ApiKey,
    string Model,
    string? Endpoint,
    string? Deployment);

internal static class MultiProviderHelper
{
    public const int OpenAiMaxOutputTokens = 16384;
    public const int GeminiMaxOutputTokens = 65536;
    public const int OpenAiDocCharLimit = 260_000;
    public const int DefaultDocCharLimit = 900_000;

    public static string NormalizeProvider(string? provider, Func<string, string?> getEnv)
    {
        if (!string.IsNullOrWhiteSpace(provider))
        {
            return provider.Trim().ToLowerInvariant() switch
            {
                "openai" => "openai",
                "gemini" or "google" => "gemini",
                "azure-openai" or "azure" or "azureopenai" => "azure-openai",
                _ => "anthropic"
            };
        }

        if (!string.IsNullOrWhiteSpace(getEnv("ANTHROPIC_API_KEY"))) return "anthropic";
        if (!string.IsNullOrWhiteSpace(getEnv("OPENAI_API_KEY"))) return "openai";
        if (!string.IsNullOrWhiteSpace(getEnv("GEMINI_API_KEY"))) return "gemini";
        if (!string.IsNullOrWhiteSpace(getEnv("AZURE_OPENAI_API_KEY"))) return "azure-openai";
        return "anthropic";
    }

    public static ResolvedProviderConfig ResolveFromEnvironment(string? requestModel, Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;

        var provider = NormalizeProvider(getEnv("AI_PROVIDER"), getEnv);
        var envKey = getEnv("AI_API_KEY");
        var apiKey = !string.IsNullOrWhiteSpace(envKey)
            ? envKey.Trim()
            : provider switch
            {
                "openai" => getEnv("OPENAI_API_KEY")?.Trim(),
                "gemini" => getEnv("GEMINI_API_KEY")?.Trim(),
                "azure-openai" => getEnv("AZURE_OPENAI_API_KEY")?.Trim(),
                _ => getEnv("ANTHROPIC_API_KEY")?.Trim()
            };

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException($"No API key configured for provider '{provider}'. Set AI_API_KEY or configure the key in Settings -> AI.");
        }

        var endpoint = getEnv("AI_ENDPOINT")?.Trim().TrimEnd('/');
        var deployment = getEnv("AI_DEPLOYMENT")?.Trim();
        var envModel = getEnv("AI_MODEL")?.Trim();

        var defaultModel = provider switch
        {
            "openai" => "gpt-4o",
            "gemini" => "gemini-3.8-flash",
            "azure-openai" => deployment ?? string.Empty,
            _ => "claude-sonnet-5-5"
        };

        string chosenModel;
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            chosenModel = envModel;
        }
        else if (!string.IsNullOrWhiteSpace(requestModel))
        {
            var req = requestModel.Trim();
            // Do not send a hardcoded Anthropic default model id to OpenAI/Gemini/Azure when no AI_MODEL was overridden.
            var looksAnthropic = req.StartsWith("claude-", StringComparison.OrdinalIgnoreCase);
            var looksOpenAi = req.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) || req.StartsWith("o1", StringComparison.OrdinalIgnoreCase) || req.StartsWith("o3", StringComparison.OrdinalIgnoreCase) || req.StartsWith("o4", StringComparison.OrdinalIgnoreCase);
            var looksGemini = req.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase);

            chosenModel = provider switch
            {
                "openai" when looksAnthropic || looksGemini => defaultModel,
                "gemini" when looksAnthropic || looksOpenAi => defaultModel,
                "azure-openai" => !string.IsNullOrWhiteSpace(deployment) ? deployment : req,
                "anthropic" when looksOpenAi || looksGemini => defaultModel,
                _ => req
            };
        }
        else
        {
            chosenModel = defaultModel;
        }

        if (provider == "azure-openai")
        {
            ValidateAzureEndpoint(endpoint);
            if (string.IsNullOrWhiteSpace(deployment))
            {
                throw new InvalidOperationException("Azure OpenAI deployment name (AI_DEPLOYMENT) is required.");
            }
            if (string.IsNullOrWhiteSpace(chosenModel))
            {
                chosenModel = deployment;
            }
        }

        return new ResolvedProviderConfig(provider, apiKey, chosenModel, endpoint, deployment);
    }

    public static void ValidateAzureEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Azure OpenAI endpoint URL (AI_ENDPOINT) is missing or invalid.");
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Azure OpenAI endpoint must use HTTPS.");
        }
        var host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Azure OpenAI endpoint points to a disallowed local host.");
        }
        if (IPAddress.TryParse(host, out var ip))
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            {
                throw new InvalidOperationException("Azure OpenAI endpoint points to a loopback/unspecified IP.");
            }
            var bytes = ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6
                ? ip.MapToIPv4().GetAddressBytes()
                : ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                if (bytes[0] == 10
                    || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    || (bytes[0] == 192 && bytes[1] == 168)
                    || (bytes[0] == 169 && bytes[1] == 254))
                {
                    throw new InvalidOperationException("Azure OpenAI endpoint points to a private or link-local metadata address.");
                }
            }
        }
    }

    public static int MaxDocumentChars(string providerId) =>
        providerId is "openai" or "azure-openai" ? OpenAiDocCharLimit : DefaultDocCharLimit;

    public static JsonObject ToOpenAiStrict(Dictionary<string, JsonElement> schema)
    {
        var root = JsonNode.Parse(JsonSerializer.Serialize(schema))?.AsObject()
            ?? throw new InvalidOperationException("Invalid schema");
        EnforceStrict(root);
        return root;

        static void EnforceStrict(JsonNode? node)
        {
            if (node is JsonArray arr)
            {
                foreach (var child in arr) EnforceStrict(child);
                return;
            }
            if (node is not JsonObject obj) return;

            var type = obj["type"]?.GetValue<string>();
            if (string.Equals(type, "object", StringComparison.OrdinalIgnoreCase))
            {
                obj["additionalProperties"] = false;
                if (obj["properties"] is JsonObject props)
                {
                    var req = new JsonArray();
                    foreach (var kv in props)
                    {
                        req.Add(kv.Key);
                        EnforceStrict(kv.Value);
                    }
                    obj["required"] = req;
                }
            }
            else if (string.Equals(type, "array", StringComparison.OrdinalIgnoreCase) && obj["items"] != null)
            {
                EnforceStrict(obj["items"]);
            }
        }
    }

    public static JsonObject ToGeminiSchema(Dictionary<string, JsonElement> schema)
    {
        var root = JsonNode.Parse(JsonSerializer.Serialize(schema))?.AsObject()
            ?? throw new InvalidOperationException("Invalid schema");
        Convert(root);
        return root;

        static void Convert(JsonNode? node)
        {
            if (node is JsonArray arr)
            {
                foreach (var child in arr) Convert(child);
                return;
            }
            if (node is not JsonObject obj) return;

            obj.Remove("additionalProperties");
            if (obj["type"]?.GetValue<string>() is string t && !string.IsNullOrWhiteSpace(t))
            {
                obj["type"] = t.ToUpperInvariant();
            }
            if (obj["properties"] is JsonObject props)
            {
                foreach (var kv in props)
                {
                    Convert(kv.Value);
                }
            }
            if (obj["items"] != null)
            {
                Convert(obj["items"]);
            }
        }
    }

    public static JsonObject? ExtractJsonObject(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0) trimmed = trimmed[(firstNewline + 1)..];
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) trimmed = trimmed[..lastFence];
            trimmed = trimmed.Trim();
        }
        try
        {
            if (JsonNode.Parse(trimmed) is JsonObject direct) return direct;
        }
        catch (JsonException)
        {
            // Fall back to balanced brace extraction below.
        }
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                if (JsonNode.Parse(trimmed[start..(end + 1)]) is JsonObject slice) return slice;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return null;
    }

    public static async Task<(string Model, string StopReason, long InputTokens, long OutputTokens, JsonObject Answer)> CallOpenAiCompatibleAsync(
        ResolvedProviderConfig cfg,
        string task,
        string systemPrompt,
        IReadOnlyList<(string Kind, string Text, byte[]? PngBytes)> parts,
        Dictionary<string, JsonElement> schema,
        long requestedMaxTokens,
        CancellationToken ct = default)
    {
        var maxTokens = Math.Clamp(requestedMaxTokens, 1024, OpenAiMaxOutputTokens);
        var userContent = new JsonArray();
        foreach (var p in parts)
        {
            if (p.Kind == "image" && p.PngBytes != null)
            {
                userContent.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = "data:image/png;base64," + Convert.ToBase64String(p.PngBytes),
                        ["detail"] = "high"
                    }
                });
            }
            else
            {
                userContent.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = p.Text
                });
            }
        }

        var body = new JsonObject
        {
            ["model"] = cfg.Model,
            ["temperature"] = 0,
            ["max_completion_tokens"] = maxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = userContent }
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "crystal_" + task,
                    ["strict"] = true,
                    ["schema"] = ToOpenAiStrict(schema)
                }
            }
        };

        var url = cfg.ProviderId == "azure-openai"
            ? $"{cfg.Endpoint}/openai/deployments/{Uri.EscapeDataString(cfg.Deployment!)}/chat/completions?api-version=2024-10-21"
            : "https://api.openai.com/v1/chat/completions";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (cfg.ProviderId == "azure-openai")
        {
            req.Headers.TryAddWithoutValidation("api-key", cfg.ApiKey);
        }
        else
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
        }

        using var res = await http.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{cfg.ProviderId} HTTP {(int)res.StatusCode}: {ExtractProviderError(raw)}");
        }

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var model = root.TryGetProperty("model", out var mProp) ? mProp.GetString() ?? cfg.Model : cfg.Model;
        long inTok = 0, outTok = 0;
        if (root.TryGetProperty("usage", out var usage))
        {
            if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt64(out var pv)) inTok = pv;
            if (usage.TryGetProperty("completion_tokens", out var ctProp) && ctProp.TryGetInt64(out var cv)) outTok = cv;
        }
        var choices = root.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0 ? ch[0] : default;
        if (choices.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidDataException($"{cfg.ProviderId} returned no choices.");
        }
        var stopReason = choices.TryGetProperty("finish_reason", out var fr) ? fr.GetString() ?? "stop" : "stop";
        string? contentText = null;
        if (choices.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var msgContent))
        {
            contentText = msgContent.ValueKind == JsonValueKind.String ? msgContent.GetString() : msgContent.ToString();
        }
        var parsed = ExtractJsonObject(contentText);
        if (parsed == null)
        {
            throw new InvalidDataException(stopReason == "length"
                ? $"the answer was cut off at {maxTokens} output tokens"
                : "the answer is not valid JSON.");
        }
        return (model, stopReason, inTok, outTok, parsed);
    }

    public static async Task<(string Model, string StopReason, long InputTokens, long OutputTokens, JsonObject Answer)> CallGeminiAsync(
        ResolvedProviderConfig cfg,
        string systemPrompt,
        IReadOnlyList<(string Kind, string Text, byte[]? PngBytes)> parts,
        Dictionary<string, JsonElement> schema,
        long requestedMaxTokens,
        CancellationToken ct = default)
    {
        var maxTokens = Math.Clamp(requestedMaxTokens, 1024, GeminiMaxOutputTokens);
        var userParts = new JsonArray();
        foreach (var p in parts)
        {
            if (p.Kind == "image" && p.PngBytes != null)
            {
                userParts.Add(new JsonObject
                {
                    ["inlineData"] = new JsonObject
                    {
                        ["mimeType"] = "image/png",
                        ["data"] = Convert.ToBase64String(p.PngBytes)
                    }
                });
            }
            else
            {
                userParts.Add(new JsonObject { ["text"] = p.Text });
            }
        }

        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = systemPrompt } }
            },
            ["contents"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["parts"] = userParts }
            },
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0,
                ["maxOutputTokens"] = maxTokens,
                ["responseMimeType"] = "application/json",
                ["responseSchema"] = ToGeminiSchema(schema)
            }
        };

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(cfg.Model)}:generateContent";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("x-goog-api-key", cfg.ApiKey);

        using var res = await http.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"gemini HTTP {(int)res.StatusCode}: {ExtractProviderError(raw)}");
        }

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        long inTok = 0, outTok = 0;
        if (root.TryGetProperty("usageMetadata", out var usage))
        {
            if (usage.TryGetProperty("promptTokenCount", out var pt) && pt.TryGetInt64(out var pv)) inTok = pv;
            if (usage.TryGetProperty("candidatesTokenCount", out var ctProp) && ctProp.TryGetInt64(out var cv)) outTok = cv;
        }
        if (!root.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array || cands.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Gemini returned no candidates.");
        }
        var cand = cands[0];
        var stopReason = cand.TryGetProperty("finishReason", out var fr) ? fr.GetString() ?? "STOP" : "STOP";
        var sb = new StringBuilder();
        if (cand.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var resParts) && resParts.ValueKind == JsonValueKind.Array)
        {
            foreach (var rp in resParts.EnumerateArray())
            {
                if (rp.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                {
                    sb.Append(txt.GetString());
                }
            }
        }
        var parsed = ExtractJsonObject(sb.ToString());
        if (parsed == null)
        {
            throw new InvalidDataException(string.Equals(stopReason, "MAX_TOKENS", StringComparison.OrdinalIgnoreCase)
                ? $"the answer was cut off at {maxTokens} output tokens"
                : "the answer is not valid JSON.");
        }
        return (cfg.Model, stopReason, inTok, outTok, parsed);
    }

    private static string ExtractProviderError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "empty response";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                {
                    var text = msg.GetString() ?? raw;
                    return text.Length <= 350 ? text : text[..350] + "...";
                }
                if (err.ValueKind == JsonValueKind.String)
                {
                    var text = err.GetString() ?? raw;
                    return text.Length <= 350 ? text : text[..350] + "...";
                }
            }
        }
        catch
        {
            // Return shortened body below.
        }
        return raw.Length <= 350 ? raw : raw[..350] + "...";
    }
}
