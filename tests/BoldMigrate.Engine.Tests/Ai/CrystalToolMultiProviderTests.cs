using System.Text.Json.Nodes;
using BoldReports.Convertor.CrystalReportToSSRS.AiAssistant;

namespace BoldMigrate.Engine.Tests.Ai;

public class CrystalToolMultiProviderTests
{
    [Theory]
    [InlineData("openai", "gpt-4o", "claude-opus-5-5", "gpt-4o")]
    [InlineData("gemini", "gemini-3.8-flash", "claude-opus-5-5", "gemini-3.8-flash")]
    [InlineData("anthropic", "claude-sonnet-5-5", "gpt-4o", "claude-sonnet-5-5")]
    public void ResolveFromEnvironmentHandlesAllProvidersAndReplacesCrossProviderDefaults(
        string provider, string expectedModel, string requestModel, string expectedFallback)
    {
        var env = new Dictionary<string, string?>
        {
            ["AI_PROVIDER"] = provider,
            ["AI_API_KEY"] = "test-secret-key"
        };

        var cfg = MultiProviderHelper.ResolveFromEnvironment(requestModel, k => env.TryGetValue(k, out var v) ? v : null);
        Assert.Equal(provider, cfg.ProviderId);
        Assert.Equal(expectedFallback, cfg.Model);
        Assert.Equal(expectedModel, cfg.Model);
    }

    [Fact]
    public void ResolveFromEnvironmentRejectsAzureMetadataAndLocalhostEndpoints()
    {
        var env = new Dictionary<string, string?>
        {
            ["AI_PROVIDER"] = "azure-openai",
            ["AI_API_KEY"] = "azure-key",
            ["AI_ENDPOINT"] = "http://169.254.169.254/latest/meta-data",
            ["AI_DEPLOYMENT"] = "my-deploy"
        };

        Assert.Throws<InvalidOperationException>(() =>
            MultiProviderHelper.ResolveFromEnvironment("gpt-4o", k => env.TryGetValue(k, out var v) ? v : null));

        env["AI_ENDPOINT"] = "https://my-resource.openai.azure.com";
        var ok = MultiProviderHelper.ResolveFromEnvironment(null, k => env.TryGetValue(k, out var v) ? v : null);
        Assert.Equal("azure-openai", ok.ProviderId);
        Assert.Equal("my-deploy", ok.Deployment);
        Assert.Equal("https://my-resource.openai.azure.com", ok.Endpoint);
    }

    [Theory]
    [InlineData("fix")]
    [InlineData("assess")]
    public void CrystalPromptSchemasConvertCleanlyToOpenAiStrictAndGeminiDialects(string task)
    {
        var (_, _, schema) = Prompts.For(task);

        var openAi = MultiProviderHelper.ToOpenAiStrict(schema);
        AssertStrictObject(openAi);

        var gemini = MultiProviderHelper.ToGeminiSchema(schema);
        Assert.Equal("OBJECT", gemini["type"]!.GetValue<string>());
        AssertGeminiClean(gemini);

        static void AssertStrictObject(JsonNode? node)
        {
            if (node is JsonArray arr)
            {
                foreach (var child in arr) AssertStrictObject(child);
                return;
            }
            if (node is not JsonObject obj) return;
            if (obj["type"]?.GetValue<string>() == "object")
            {
                Assert.False(obj["additionalProperties"]!.GetValue<bool>());
                var props = obj["properties"]!.AsObject().Select(p => p.Key).OrderBy(x => x);
                var req = obj["required"]!.AsArray().Select(r => r!.GetValue<string>()).OrderBy(x => x);
                Assert.Equal(props, req);
            }
            foreach (var kv in obj) AssertStrictObject(kv.Value);
        }

        static void AssertGeminiClean(JsonNode? node)
        {
            if (node is JsonArray arr)
            {
                foreach (var child in arr) AssertGeminiClean(child);
                return;
            }
            if (node is not JsonObject obj) return;
            Assert.False(obj.ContainsKey("additionalProperties"));
            if (obj.TryGetPropertyValue("type", out var t) && t is JsonValue)
            {
                var str = t.GetValue<string>();
                Assert.Equal(str.ToUpperInvariant(), str);
            }
            foreach (var kv in obj) AssertGeminiClean(kv.Value);
        }
    }

    [Fact]
    public void ExtractJsonObjectUnwrapsMarkdownFences()
    {
        var wrapped = "```json\n{\"results\":[],\"notes\":\"ok\"}\n```";
        var parsed = MultiProviderHelper.ExtractJsonObject(wrapped);
        Assert.NotNull(parsed);
        Assert.Equal("ok", parsed!["notes"]!.GetValue<string>());
    }
}
