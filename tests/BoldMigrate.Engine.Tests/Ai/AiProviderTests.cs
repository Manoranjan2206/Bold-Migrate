using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Infrastructure.Credentials;
using Xunit;

namespace BoldMigrate.Engine.Tests.Ai;

/// <summary>
/// No test here reaches a real provider. Every call is served by a stub handler, which is the
/// point: the parsing, the schema dialects and the failure mapping are what can silently break,
/// and none of them need a network.
/// </summary>
public class AiProviderTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        public StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _body = body;
            _status = status;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            };
        }
    }

    private static AiVisionRequest SampleRequest() => new()
    {
        Model = "test-model",
        SystemPrompt = "system",
        UserText = "context",
        Images =
        [
            new AiVisionImage { Label = "source", MediaType = "image/png", Data = [1, 2, 3] },
            new AiVisionImage { Label = "migrated", MediaType = "image/png", Data = [4, 5, 6] }
        ]
    };

    private const string Verdict =
        """{"verdict":"MinorDifferences","confidence":0.8,"similarityScore":92,"layoutOnly":true,"summary":"Shifted down.","recommendedAction":"accept","differences":[]}""";

    [Fact]
    public async Task AnthropicReadsTheForcedToolInput()
    {
        var body = "{\"content\":[{\"type\":\"tool_use\",\"name\":\"report_visual_verdict\",\"input\":"
                   + Verdict + "}],\"usage\":{\"input_tokens\":1200,\"output_tokens\":90}}";
        var handler = new StubHandler(body);
        var provider = new AnthropicVisionProvider(new HttpClient(handler), "sk-ant-test", "test-model", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1200, result.InputTokens);
        Assert.Equal(90, result.OutputTokens);
        using var parsed = JsonDocument.Parse(result.Json!);
        Assert.Equal("MinorDifferences", parsed.RootElement.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task AnthropicPinsTheSchemaWithForcedToolUseAndSendsTheKeyInAHeader()
    {
        var handler = new StubHandler("{\"content\":[{\"type\":\"tool_use\",\"input\":" + Verdict + "}]}");
        var provider = new AnthropicVisionProvider(new HttpClient(handler), "sk-ant-test", "test-model", 30);

        await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        var sent = JsonNode.Parse(handler.LastBody!)!.AsObject();
        Assert.Equal("tool", sent["tool_choice"]!["type"]!.GetValue<string>());
        Assert.Equal(AiVerdictSchema.ToolName, sent["tool_choice"]!["name"]!.GetValue<string>());
        Assert.True(handler.LastRequest!.Headers.Contains("x-api-key"));
        Assert.True(handler.LastRequest.Headers.Contains("anthropic-version"));

        // Each image is preceded by its own label, which is how the model knows which side is which.
        var content = sent["messages"]![0]!["content"]!.AsArray();
        Assert.Equal("source", content[0]!["text"]!.GetValue<string>());
        Assert.Equal("image", content[1]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenAiReadsTheMessageContentAndAsksForStrictJsonSchema()
    {
        var body = "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(Verdict)
                   + "}}],\"usage\":{\"prompt_tokens\":500,\"completion_tokens\":40}}";
        var handler = new StubHandler(body);
        var provider = OpenAiCompatibleVisionProvider.ForOpenAi(new HttpClient(handler), "sk-openai-test", "gpt-4o", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(500, result.InputTokens);

        var sent = JsonNode.Parse(handler.LastBody!)!.AsObject();
        Assert.Equal("json_schema", sent["response_format"]!["type"]!.GetValue<string>());
        Assert.True(sent["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AzureRoutesThroughTheDeploymentAndAuthenticatesWithApiKey()
    {
        var handler = new StubHandler(
            "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(Verdict) + "}}]}");
        var provider = OpenAiCompatibleVisionProvider.ForAzure(
            new HttpClient(handler), "azure-secret", "https://example.openai.azure.com/", "my-vision", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.True(result.Success);
        var url = handler.LastRequest!.RequestUri!.ToString();
        Assert.Contains("/openai/deployments/my-vision/chat/completions", url, StringComparison.Ordinal);
        Assert.DoesNotContain("//openai", url.Replace("https://", string.Empty), StringComparison.Ordinal);
        Assert.True(handler.LastRequest.Headers.Contains("api-key"));
    }

    [Fact]
    public async Task GeminiConcatenatesPartsAndNeverPutsTheKeyInTheUrl()
    {
        var half = Verdict[..40];
        var rest = Verdict[40..];
        var body = "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":" + JsonSerializer.Serialize(half)
                   + "},{\"text\":" + JsonSerializer.Serialize(rest) + "}]}}],"
                   + "\"usageMetadata\":{\"promptTokenCount\":10,\"candidatesTokenCount\":5}}";
        var handler = new StubHandler(body);
        var provider = new GeminiVisionProvider(new HttpClient(handler), "AIzaSyTestKeyValue", "gemini-2.0-flash", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.True(result.Success);
        using var parsed = JsonDocument.Parse(result.Json!);
        Assert.Equal(92, parsed.RootElement.GetProperty("similarityScore").GetInt32());

        var url = handler.LastRequest!.RequestUri!.ToString();
        Assert.DoesNotContain("AIza", url, StringComparison.Ordinal);
        Assert.True(handler.LastRequest.Headers.Contains("x-goog-api-key"));
    }

    [Fact]
    public async Task AnHttpErrorBecomesAi002AndNeverThrows()
    {
        var handler = new StubHandler("""{"error":{"message":"model not found"}}""", HttpStatusCode.NotFound);
        var provider = new AnthropicVisionProvider(new HttpClient(handler), "sk-ant-test", "nonexistent", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ErrorCatalogue.Ai002, result.ErrorCode);
        Assert.Contains("404", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingKeyIsAi001AndIsNotSentAnywhere()
    {
        var handler = new StubHandler("{}");
        var provider = new AnthropicVisionProvider(new HttpClient(handler), "", "test-model", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ErrorCatalogue.Ai001, result.ErrorCode);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task ATruncatedVerdictIsReportedRatherThanParsedHalfway()
    {
        var truncated = Verdict[..^20];
        var handler = new StubHandler(
            "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(truncated) + "}}]}");
        var provider = OpenAiCompatibleVisionProvider.ForOpenAi(new HttpClient(handler), "sk-openai-test", "gpt-4o", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ErrorCatalogue.Ai002, result.ErrorCode);
    }

    [Fact]
    public async Task AnErrorBodyThatEchoesTheKeyIsRedactedBeforeItReachesTheOperator()
    {
        var handler = new StubHandler(
            """{"error":{"message":"Invalid key sk-abcdefghijklmnopqrstuvwxyz012345"}}""",
            HttpStatusCode.Unauthorized);
        var provider = OpenAiCompatibleVisionProvider.ForOpenAi(
            new HttpClient(handler), "sk-abcdefghijklmnopqrstuvwxyz012345", "gpt-4o", 30);

        var result = await provider.CompleteAsync(SampleRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwxyz012345", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("[redacted]", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKeyProbeAsksForTextRatherThanPinningTheVerdictSchema()
    {
        var handler = new StubHandler("""{"content":[{"type":"text","text":"OK"}]}""");
        var provider = new AnthropicVisionProvider(new HttpClient(handler), "sk-ant-test", "test-model", 30);

        var result = await provider.TestKeyAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("test-model", result.Model);
        var sent = JsonNode.Parse(handler.LastBody!)!.AsObject();
        Assert.False(sent.ContainsKey("tools"));
    }

    private const string AnthropicUnauthorised =
        """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""";

    private static async Task<string> AnthropicRejects(string apiKey)
    {
        var handler = new StubHandler(AnthropicUnauthorised, HttpStatusCode.Unauthorized);
        var provider = new AnthropicVisionProvider(new HttpClient(handler), apiKey, "test-model", 30);

        var result = await provider.TestKeyAsync(CancellationToken.None);

        Assert.False(result.Success);
        return result.Message;
    }

    [Theory]
    // A Claude Code / Claude desktop sign-in token, the easiest thing to mistake for an API key.
    [InlineData("sk-ant-oat01-aaaaaaaaaaaaaaaaaaaaaaaa", "subscription sign-in token")]
    // An Admin key: real, but not a credential the Messages API takes.
    [InlineData("sk-ant-adm01-aaaaaaaaaaaaaaaaaaaaaaaa", "Admin key")]
    // Anything that is not an Anthropic key at all.
    [InlineData("sk-proj-aaaaaaaaaaaaaaaaaaaaaaaaaaaa", "begins with sk-ant-")]
    // Correctly shaped, so the key itself is the problem rather than its kind.
    [InlineData("sk-ant-api03-aaaaaaaaaaaaaaaaaaaaaaaa", "revoked")]
    public async Task A401NamesTheKindOfKeyItWasGivenInsteadOfRelayingTheProviderAlone(
        string apiKey, string expected)
    {
        var message = await AnthropicRejects(apiKey);

        // Anthropic's own words stay, because they are what the operator will search for.
        Assert.Contains("401", message, StringComparison.Ordinal);
        Assert.Contains("invalid x-api-key", message, StringComparison.Ordinal);
        Assert.Contains(expected, message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheAuthFailureHintNeverRepeatsAnyPartOfTheKey()
    {
        const string key = "sk-ant-oat01-zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz";

        var message = await AnthropicRejects(key);

        Assert.DoesNotContain(key, message, StringComparison.Ordinal);
        Assert.DoesNotContain("zzzz", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStatusOtherThan401Or403GetsNoKeyShapeHint()
    {
        // A missing model is not a credential problem, so guessing at the key would mislead.
        var handler = new StubHandler(
            """{"type":"error","error":{"type":"not_found_error","message":"model: nope"}}""",
            HttpStatusCode.NotFound);
        var provider = new AnthropicVisionProvider(
            new HttpClient(handler), "sk-ant-oat01-aaaaaaaaaaaa", "nope", 30);

        var result = await provider.TestKeyAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.DoesNotContain("subscription", result.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class AiJsonExtractorTests
{
    [Fact]
    public void PlainJsonIsReturnedUnchanged() =>
        Assert.Equal("""{"a":1}""", AiJsonExtractor.Extract("""{"a":1}"""));

    [Fact]
    public void AFencedBlockIsUnwrapped() =>
        Assert.Equal("""{"a":1}""", AiJsonExtractor.Extract("```json\n{\"a\":1}\n```"));

    [Fact]
    public void PreambleProseIsSkipped() =>
        Assert.Equal("""{"a":1}""", AiJsonExtractor.Extract("""Here is the verdict: {"a":1}"""));

    [Fact]
    public void ABraceInsideAStringDoesNotEndTheScan()
    {
        var json = """{"summary":"Report {Total} differs","ok":true}""";
        Assert.Equal(json, AiJsonExtractor.Extract("Result: " + json));
    }

    [Fact]
    public void ATruncatedObjectYieldsNothingRatherThanAPartialVerdict() =>
        Assert.Null(AiJsonExtractor.Extract("""{"verdict":"Match","confidence":0."""));

    [Fact]
    public void EmptyInputYieldsNothing() => Assert.Null(AiJsonExtractor.Extract("   "));
}

public class AiVerdictSchemaTests
{
    [Fact]
    public void OpenAiStrictRequiresEveryPropertyAndClosesEveryObject()
    {
        var schema = AiVerdictSchema.ForOpenAiStrict();

        AssertStrict(schema);

        static void AssertStrict(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array) AssertStrict(item);
                return;
            }

            if (node is not JsonObject obj) return;

            if (obj["type"]?.GetValue<string>() == "object")
            {
                Assert.False(obj["additionalProperties"]!.GetValue<bool>());
                var properties = obj["properties"]!.AsObject().Select(p => p.Key).OrderBy(x => x);
                var required = obj["required"]!.AsArray().Select(r => r!.GetValue<string>()).OrderBy(x => x);
                Assert.Equal(properties, required);
            }

            // Numeric bounds are not in OpenAI's supported subset and would fail the call.
            Assert.Null(obj["minimum"]);
            Assert.Null(obj["maximum"]);

            foreach (var child in obj) AssertStrict(child.Value);
        }
    }

    [Fact]
    public void GeminiDialectUsesUppercaseTypesAndDropsAdditionalProperties()
    {
        var schema = AiVerdictSchema.ForGemini();

        Assert.Equal("OBJECT", schema["type"]!.GetValue<string>());
        Assert.Null(schema["additionalProperties"]);
        Assert.NotNull(schema["propertyOrdering"]);

        var differences = schema["properties"]!["differences"]!.AsObject();
        Assert.Equal("ARRAY", differences["type"]!.GetValue<string>());
        Assert.Equal("OBJECT", differences["items"]!["type"]!.GetValue<string>());
        Assert.Null(differences["items"]!["additionalProperties"]);
    }

    [Fact]
    public void TheCanonicalSchemaIsUntouchedByTheDialectAdapters()
    {
        AiVerdictSchema.ForGemini();
        AiVerdictSchema.ForOpenAiStrict();

        var canonical = AiVerdictSchema.Canonical();
        Assert.Equal("object", canonical["type"]!.GetValue<string>());
        Assert.False(canonical["additionalProperties"]!.GetValue<bool>());
    }
}

public class AiProviderFactoryTests
{
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private static AiProviderFactory Build(MigrationSettings settings, ICredentialStore store) =>
        new(new StubHttpClientFactory(), store, settings);

    [Fact]
    public void NoKeyAnywhereIsAi001()
    {
        using var store = new InMemoryCredentialStore();
        var factory = Build(new MigrationSettings(), store);

        var resolution = factory.Resolve(apiKeyOverride: null);

        Assert.False(resolution.Ok);
        Assert.Equal(ErrorCatalogue.Ai001, resolution.ErrorCode);
    }

    [Fact]
    public void AnAnthropicKeyEnteredForCrystalRepairIsReusedForVisualReview()
    {
        using var store = new InMemoryCredentialStore();
        store.SetCrystalCredentials(new CrystalCredentialSet { AnthropicApiKey = "sk-ant-from-crystal" });

        var factory = Build(new MigrationSettings(), store);

        Assert.True(factory.HasKey(AiModels.Anthropic));
        Assert.Equal("crystal", factory.KeySource(AiModels.Anthropic));
        Assert.True(factory.Resolve().Ok);
    }

    [Fact]
    public void TheVaultWinsOverTheCrystalFallback()
    {
        using var store = new InMemoryCredentialStore();
        store.SetCrystalCredentials(new CrystalCredentialSet { AnthropicApiKey = "sk-ant-from-crystal" });
        store.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.Anthropic, ApiKey = "sk-ant-explicit" });

        var factory = Build(new MigrationSettings(), store);

        Assert.Equal("vault", factory.KeySource(AiModels.Anthropic));
    }

    [Fact]
    public void AzureNeedsBothAnEndpointAndADeployment()
    {
        using var store = new InMemoryCredentialStore();
        store.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.AzureOpenAi, ApiKey = "azure-secret" });
        var settings = new MigrationSettings { AiVisualProvider = AiModels.AzureOpenAi };

        var missingEndpoint = Build(settings, store).Resolve();
        Assert.False(missingEndpoint.Ok);
        Assert.Contains("endpoint", missingEndpoint.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        settings.AiVisualEndpoint = "https://example.openai.azure.com";
        var missingDeployment = Build(settings, store).Resolve();
        Assert.False(missingDeployment.Ok);
        Assert.Contains("deployment", missingDeployment.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        settings.AiVisualDeployment = "vision";
        Assert.True(Build(settings, store).Resolve().Ok);
    }

    [Theory]
    [InlineData("http://example.openai.azure.com")]          // plaintext
    [InlineData("https://169.254.169.254/metadata")]         // instance metadata
    [InlineData("https://metadata.google.internal")]
    [InlineData("not-a-url")]
    public void AnUnsafeAzureEndpointIsRefused(string endpoint)
    {
        using var store = new InMemoryCredentialStore();
        store.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.AzureOpenAi, ApiKey = "azure-secret" });

        var settings = new MigrationSettings
        {
            AiVisualProvider = AiModels.AzureOpenAi,
            AiVisualEndpoint = endpoint,
            AiVisualDeployment = "vision"
        };

        var resolution = Build(settings, store).Resolve();

        Assert.False(resolution.Ok);
        Assert.Equal(ErrorCatalogue.Ai002, resolution.ErrorCode);
    }

    [Fact]
    public void AnUnsavedKeyFromTheTestButtonIsUsedWithoutTouchingTheVault()
    {
        using var store = new InMemoryCredentialStore();
        var factory = Build(new MigrationSettings(), store);

        Assert.True(factory.Resolve(AiModels.OpenAi, "gpt-4o", "sk-trying-this-one").Ok);
        Assert.Empty(store.GetConfiguredAiProviders());
    }

    [Fact]
    public void AnUnknownProviderIsRejectedRatherThanDefaultedSilently()
    {
        using var store = new InMemoryCredentialStore();
        var resolution = Build(new MigrationSettings(), store).Resolve("some-other-vendor", apiKeyOverride: "k");

        Assert.False(resolution.Ok);
        Assert.Equal(ErrorCatalogue.Ai002, resolution.ErrorCode);
    }
}

public class AiCredentialVaultTests
{
    [Fact]
    public void KeysSurviveAnEncryptedVaultRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bm-ai-vault-" + Guid.NewGuid().ToString("n"));
        try
        {
            using (var store = new InMemoryCredentialStore(dir))
            {
                store.SetMode(BoldMigrate.Core.Enums.CredentialMode.DpapiLocal);
                store.SetAiProviderCredentials(new AiProviderCredentialSet
                {
                    ProviderId = AiModels.AzureOpenAi,
                    ApiKey = "azure-secret",
                    Endpoint = "https://example.openai.azure.com",
                    Deployment = "vision"
                });
            }

            using var reopened = new InMemoryCredentialStore(dir);
            var creds = reopened.GetAiProviderCredentials(AiModels.AzureOpenAi);

            Assert.NotNull(creds);
            Assert.Equal("azure-secret", creds!.ApiKey);
            Assert.Equal("vision", creds.Deployment);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void AVaultWrittenBeforeAiKeysExistedStillLoads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bm-ai-vault-" + Guid.NewGuid().ToString("n"));
        try
        {
            using (var old = new InMemoryCredentialStore(dir))
            {
                old.SetMode(BoldMigrate.Core.Enums.CredentialMode.DpapiLocal);
                old.SetDestinationToken("destination-token");
            }

            using var reopened = new InMemoryCredentialStore(dir);

            Assert.Equal("destination-token", reopened.GetDestinationToken());
            Assert.Empty(reopened.GetConfiguredAiProviders());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ClearAllRemovesAiKeysToo()
    {
        using var store = new InMemoryCredentialStore();
        store.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.OpenAi, ApiKey = "sk-openai" });

        store.ClearAll();

        Assert.Null(store.GetAiProviderCredentials(AiModels.OpenAi));
        Assert.Empty(store.GetConfiguredAiProviders());
    }

    [Fact]
    public void ClearRunCredentialsPreservesAiKeysAndCrystalLicense()
    {
        using var store = new InMemoryCredentialStore();
        store.SetSourceCredential("run-1", new NetworkCredential("u", "p"));
        store.SetDataSourceCredential("ds-1", new NetworkCredential("dbu", "dbp"));
        store.SetDestinationToken("jwt-token");
        store.SetCrystalCredentials(new CrystalCredentialSet
        {
            LicenseKey = "BOLD-LIC-123",
            IsOfflineKey = true,
            DatabaseLogonsJson = "[{\"user\":\"sa\"}]",
            AnthropicApiKey = "sk-ant-crystal"
        });
        store.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.OpenAi, ApiKey = "sk-openai-keep" });

        store.ClearRunCredentials();

        Assert.Null(store.GetSourceCredential("run-1"));
        Assert.Null(store.GetDataSourceCredential("ds-1"));
        Assert.Null(store.GetDestinationToken());
        Assert.Null(store.GetCrystalCredentials()?.DatabaseLogonsJson);
        Assert.Equal("BOLD-LIC-123", store.GetCrystalCredentials()?.LicenseKey);
        Assert.Equal("sk-ant-crystal", store.GetCrystalCredentials()?.AnthropicApiKey);
        Assert.Equal("sk-openai-keep", store.GetAiProviderCredentials(AiModels.OpenAi)?.ApiKey);
    }
}

public class AiRedactionTests
{
    [Theory]
    [InlineData("sk-abcdefghijklmnopqrstuvwx1234")]
    [InlineData("sk-ant-api03-abcdefghijklmnop")]
    [InlineData("AIzaSyA1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q")]
    public void ProviderKeysAreRedactedFromFreeText(string key)
    {
        var redacted = Redactor.RedactSecrets($"Provider refused the request with key {key} attached.");

        Assert.DoesNotContain(key, redacted, StringComparison.Ordinal);
        Assert.Contains("[redacted]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void AnApiKeyJsonFieldIsRedactedWhateverItsShape()
    {
        var redacted = Redactor.RedactSecrets("""{"providerId":"openai","apiKey":"totally-opaque-value"}""");

        Assert.DoesNotContain("totally-opaque-value", redacted, StringComparison.Ordinal);
        Assert.Contains("openai", redacted, StringComparison.Ordinal);
    }
}
