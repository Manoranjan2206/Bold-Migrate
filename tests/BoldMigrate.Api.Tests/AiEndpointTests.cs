using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The AI configuration surface. The rule these tests hold to is simple and worth stating: a key
/// goes in and never comes back out, and nothing here reaches a real provider.
/// </summary>
public class AiEndpointTests
{
    private const string Csrf = "test-csrf-token-value";

    private static HttpRequestMessage Post(string url, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        req.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        req.Headers.Add("Origin", "http://localhost");
        return req;
    }

    [Fact]
    public async Task ProvidersListsEveryProviderAndNeverReturnsAKey()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ICredentialStore>()
                .SetAiProviderCredentials(new AiProviderCredentialSet
                {
                    ProviderId = "openai",
                    ApiKey = "sk-this-must-never-be-returned"
                });
        }

        var res = await client.GetAsync("/api/migration/ai/providers");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-this-must-never-be-returned", payload, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(payload);
        var providers = doc.RootElement.GetProperty("providers").EnumerateArray().ToList();
        Assert.Equal(4, providers.Count);

        var openAi = providers.Single(p => p.GetProperty("id").GetString() == "openai");
        Assert.True(openAi.GetProperty("hasKey").GetBoolean());
        Assert.Equal("vault", openAi.GetProperty("keySource").GetString());

        var azure = providers.Single(p => p.GetProperty("id").GetString() == "azure-openai");
        Assert.True(azure.GetProperty("requiresEndpoint").GetBoolean());
        Assert.False(azure.GetProperty("hasKey").GetBoolean());
    }

    [Fact]
    public async Task SavingAKeyStoresItInTheVaultAndReportsOnlyThatItExists()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post(
            "/api/migration/ai/credentials",
            new { providerId = "anthropic", apiKey = "sk-ant-stored-by-the-test" }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-ant-stored-by-the-test", payload, StringComparison.Ordinal);
        Assert.Contains("\"hasKey\":true", payload, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var stored = scope.ServiceProvider.GetRequiredService<ICredentialStore>()
            .GetAiProviderCredentials("anthropic");
        Assert.Equal("sk-ant-stored-by-the-test", stored?.ApiKey);
    }

    [Fact]
    public async Task AnAzureEndpointPointingAtInstanceMetadataIsRefusedAtSaveTime()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post("/api/migration/ai/credentials", new
        {
            providerId = "azure-openai",
            apiKey = "azure-secret",
            endpoint = "http://169.254.169.254/latest/meta-data",
            deployment = "vision"
        }));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        using var scope = factory.Services.CreateScope();
        Assert.Null(scope.ServiceProvider.GetRequiredService<ICredentialStore>()
            .GetAiProviderCredentials("azure-openai"));
    }

    [Fact]
    public async Task TestKeyWithNoKeyConfiguredReportsAi001RatherThanCallingOut()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post("/api/migration/ai/test-key", new { providerId = "gemini" }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(ErrorCatalogue.Ai001, doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task TheVerdictEndpointSaysWhyThereIsNoVerdictInsteadOfFailing()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var run = await client.SendAsync(Post("/api/migration/runs", new
        {
            name = "AI verdict test",
            sourceUrl = "http://ssrs.local/ReportServer"
        }));
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        using var runDoc = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var reportId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<BoldMigrate.Core.Interfaces.IMigrationStore>();
            await store.AddCatalogItemsAsync(
            [
                new BoldMigrate.Core.Models.CatalogItem
                {
                    Id = reportId,
                    RunId = runId,
                    Name = "Invoice",
                    SourcePath = "/Finance/Invoice",
                    ItemType = BoldMigrate.Core.Enums.ItemType.Report
                }
            ]);
        }

        // No key configured: the GET must report AI-001 and stay a 200, because an unavailable
        // review is a normal state of the compare view, not an error in it.
        var res = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("available").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("configured").GetBoolean());
        Assert.Equal(ErrorCatalogue.Ai001, doc.RootElement.GetProperty("errorCode").GetString());

        // And a POST with a key but no renders must refuse before contacting anyone.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ICredentialStore>()
                .SetAiProviderCredentials(new AiProviderCredentialSet
                {
                    ProviderId = "anthropic",
                    ApiKey = "sk-ant-not-a-real-key"
                });
        }

        var posted = await client.SendAsync(Post(
            $"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict", new { refresh = true }));

        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        using var postedDoc = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        Assert.False(postedDoc.RootElement.GetProperty("available").GetBoolean());
        Assert.Contains("render", postedDoc.RootElement.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AiSettingsRoundTripThroughTheSettingsEndpoint()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var current = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.NotNull(current);

        var payload = current!.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        payload["Ai.Visual.Provider"] = "gemini";
        payload["Ai.Visual.Model"] = "gemini-2.0-flash";
        payload["Ai.Visual.TimeoutSeconds"] = 120;
        payload["Ai.MaxImageEdge"] = 1024;

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings") { Content = JsonContent.Create(payload) };
        put.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        put.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        put.Headers.Add("Origin", "http://localhost");
        var saved = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var reloaded = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.Equal("gemini", reloaded!["Ai.Visual.Provider"].GetString());
        Assert.Equal(120, reloaded["Ai.Visual.TimeoutSeconds"].GetInt32());
        Assert.Equal(1024, reloaded["Ai.MaxImageEdge"].GetInt32());
    }

    [Fact]
    public async Task AnOutOfRangeTimeoutIsClampedRatherThanRejected()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var current = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        var payload = current!.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        payload["Ai.Visual.TimeoutSeconds"] = 99999;

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings") { Content = JsonContent.Create(payload) };
        put.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        put.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        put.Headers.Add("Origin", "http://localhost");

        var saved = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var reloaded = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.Equal(600, reloaded!["Ai.Visual.TimeoutSeconds"].GetInt32());
    }

    /// <summary>
    /// The local-key scan is described to the operator without ever naming a key. On a build
    /// machine with no Claude install the honest answer is "nothing found", and that is a result,
    /// not a failure.
    /// </summary>
    [Fact]
    public async Task ProvidersDescribesTheLocalClaudeScanWithoutExposingAKey()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.GetAsync("/api/migration/ai/providers");
        var payload = await res.Content.ReadAsStringAsync();

        using var doc = JsonDocument.Parse(payload);
        var local = doc.RootElement.GetProperty("localClaude");

        Assert.True(local.GetProperty("enabled").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(local.GetProperty("detected").GetRawText()));

        // The block carries only a description: where a key was found, not what it is. (The
        // provider rows do mention the "sk-ant-" prefix, but as a hint to the operator, which is
        // why the check is scoped to this block rather than the whole payload.)
        foreach (var field in local.EnumerateObject())
        {
            Assert.DoesNotContain("sk-", field.Value.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task DetectLocalKeyRescansAndReportsTheAnthropicStatus()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post("/api/migration/ai/detect-local-key", new { }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var payload = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(payload);

        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("anthropic", doc.RootElement.GetProperty("providerId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("keySource").GetString()));
        Assert.True(doc.RootElement.TryGetProperty("localClaude", out _));
    }

    /// <summary>
    /// It runs a command on the operator's machine, so it is a mutating call and carries the same
    /// CSRF requirement as saving a key.
    /// </summary>
    [Fact]
    public async Task ACrossSiteDetectWithoutTheCsrfHeaderIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/migration/ai/detect-local-key");
        req.Headers.Add("Origin", "https://evil.example");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    // --- SSRS Viewer-only visual match & Crystal failed/missed AI recovery ------------------------

    private static async Task<(Guid RunId, Guid ReportId)> SeedConvertedReportAsync(
        BoldMigrateApiFactory factory,
        HttpClient client,
        string sourceKind,
        double? conversionRate = 70.0,
        BoldMigrate.Core.Enums.ReportState state = BoldMigrate.Core.Enums.ReportState.Analysed,
        BoldMigrate.Core.Enums.ReportBucket bucket = BoldMigrate.Core.Enums.ReportBucket.NeedsReview,
        string? blockReasonCode = null)
    {
        var run = await client.SendAsync(Post("/api/migration/runs", new { name = "Crystal AI " + sourceKind, sourceKind, forceNew = true }));
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        using var runDoc = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var reportId = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<BoldMigrate.Core.Interfaces.IMigrationStore>();
        await store.AddCatalogItemsAsync(
        [
            new BoldMigrate.Core.Models.CatalogItem
            {
                Id = reportId,
                RunId = runId,
                Name = "Invoice",
                SourcePath = "/Invoice.rpt",
                ItemType = BoldMigrate.Core.Enums.ItemType.Report,
                SourceFormat = sourceKind.StartsWith("Crystal", StringComparison.OrdinalIgnoreCase)
                    ? BoldMigrate.Core.Enums.SourceItemFormat.Rpt
                    : BoldMigrate.Core.Enums.SourceItemFormat.Rdl
            }
        ]);
        await store.AddReportRecordAsync(new BoldMigrate.Core.Models.ReportRecord
        {
            CatalogItemId = reportId,
            State = state,
            Bucket = bucket,
            BlockReasonCode = blockReasonCode,
            ConversionRate = conversionRate,
            ConversionOutcome = state == BoldMigrate.Core.Enums.ReportState.Blocked ? "Failed" : "ConvertedWithGaps"
        });
        return (runId, reportId);
    }

    [Fact]
    public async Task VisualVerdictRefusesOfficeRunsWithoutSourceRender()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        foreach (var kind in new[] { "WordUpload", "PowerPointUpload" })
        {
            var (runId, reportId) = await SeedConvertedReportAsync(factory, client, kind);

            var getRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict");
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var getDoc = JsonDocument.Parse(await getRes.Content.ReadAsStringAsync());
            Assert.False(getDoc.RootElement.GetProperty("available").GetBoolean());
            Assert.Contains("source render", getDoc.RootElement.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);

            var postRes = await client.SendAsync(Post($"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict", new { refresh = true }));
            Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
            using var postDoc = JsonDocument.Parse(await postRes.Content.ReadAsStringAsync());
            Assert.False(postDoc.RootElement.GetProperty("available").GetBoolean());
            Assert.Contains("source render", postDoc.RootElement.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task VisualVerdictSupportsCrystalWhenBothRendersExist()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, reportId) = await SeedConvertedReportAsync(factory, client, "CrystalUpload");

        // 1. Before renders are captured, GET reports that both Crystal and Bold Reports renders are needed.
        var missingRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict");
        Assert.Equal(HttpStatusCode.OK, missingRes.StatusCode);
        using (var missingDoc = JsonDocument.Parse(await missingRes.Content.ReadAsStringAsync()))
        {
            Assert.False(missingDoc.RootElement.GetProperty("available").GetBoolean());
            Assert.False(missingDoc.RootElement.GetProperty("hasImages").GetBoolean());
            Assert.Contains("Crystal render", missingDoc.RootElement.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);
        }

        // 2. Seed CrystalPreviewPng + BoldPreviewPng (and CrystalDesignPng + BoldDesignerPng) artifacts on disk.
        var tinyPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+X2Z0AAAAASUVORK5CYII=");
        using (var scope = factory.Services.CreateScope())
        {
            var staging = scope.ServiceProvider.GetRequiredService<BoldMigrate.Core.Interfaces.IStagingStore>();
            var store = scope.ServiceProvider.GetRequiredService<BoldMigrate.Core.Interfaces.IMigrationStore>();
            var runDir = staging.GetRunStagingPath(runId);
            var crystalDir = System.IO.Path.Combine(runDir, "crystal", reportId.ToString("N"));
            System.IO.Directory.CreateDirectory(crystalDir);

            await System.IO.File.WriteAllBytesAsync(System.IO.Path.Combine(crystalDir, "2-crystal-preview.png"), tinyPng);
            await System.IO.File.WriteAllBytesAsync(System.IO.Path.Combine(crystalDir, "8-bold-preview.png"), tinyPng);
            await System.IO.File.WriteAllBytesAsync(System.IO.Path.Combine(crystalDir, "1-crystal-design.png"), tinyPng);
            await System.IO.File.WriteAllBytesAsync(System.IO.Path.Combine(crystalDir, "7-bold-designer.png"), tinyPng);

            await store.AddConversionArtifactsAsync(
            [
                new BoldMigrate.Core.Models.ConversionArtifact
                {
                    Id = Guid.NewGuid(), RunId = runId, CatalogItemId = reportId,
                    Kind = "CrystalPreviewPng",
                    RelativePath = $"crystal/{reportId:N}/2-crystal-preview.png",
                    SizeBytes = tinyPng.Length
                },
                new BoldMigrate.Core.Models.ConversionArtifact
                {
                    Id = Guid.NewGuid(), RunId = runId, CatalogItemId = reportId,
                    Kind = "BoldPreviewPng",
                    RelativePath = $"crystal/{reportId:N}/8-bold-preview.png",
                    SizeBytes = tinyPng.Length
                },
                new BoldMigrate.Core.Models.ConversionArtifact
                {
                    Id = Guid.NewGuid(), RunId = runId, CatalogItemId = reportId,
                    Kind = "CrystalDesignPng",
                    RelativePath = $"crystal/{reportId:N}/1-crystal-design.png",
                    SizeBytes = tinyPng.Length
                },
                new BoldMigrate.Core.Models.ConversionArtifact
                {
                    Id = Guid.NewGuid(), RunId = runId, CatalogItemId = reportId,
                    Kind = "BoldDesignerPng",
                    RelativePath = $"crystal/{reportId:N}/7-bold-designer.png",
                    SizeBytes = tinyPng.Length
                }
            ]);
        }

        // 3. With both preview renders present (and design pair selectable), GET detects hasImages=true and prompts for AI key (AI-001).
        foreach (var pair in new[] { "crystal-preview", "bold-designer" })
        {
            var readyRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict?pairId={pair}");
            Assert.Equal(HttpStatusCode.OK, readyRes.StatusCode);
            using var readyDoc = JsonDocument.Parse(await readyRes.Content.ReadAsStringAsync());
            Assert.False(readyDoc.RootElement.GetProperty("available").GetBoolean());
            Assert.True(readyDoc.RootElement.GetProperty("hasImages").GetBoolean());
            Assert.False(readyDoc.RootElement.GetProperty("configured").GetBoolean());
            Assert.Equal(ErrorCatalogue.Ai001, readyDoc.RootElement.GetProperty("errorCode").GetString());
        }

        // 4. POST without an AI key reaches provider check and cleanly reports AI-001 rather than rejecting Crystal.
        var postNoKey = await client.SendAsync(Post(
            $"/api/migration/runs/{runId}/reports/{reportId}/ai-visual-verdict",
            new { refresh = true, pairId = "crystal-preview" }));
        Assert.Equal(HttpStatusCode.OK, postNoKey.StatusCode);
        using (var postDoc = JsonDocument.Parse(await postNoKey.Content.ReadAsStringAsync()))
        {
            Assert.False(postDoc.RootElement.GetProperty("available").GetBoolean());
            Assert.False(postDoc.RootElement.GetProperty("configured").GetBoolean());
            Assert.Equal(ErrorCatalogue.Ai001, postDoc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task CrystalAiRecoverIsNotOfferedForSsrsRun()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var run = await client.SendAsync(Post("/api/migration/runs", new { name = "SSRS", sourceUrl = "http://ssrs.local/ReportServer", forceNew = true }));
        using var runDoc = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var status = await client.GetAsync($"/api/migration/runs/{runId}/crystal/ai-recover");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("applicable").GetBoolean());

        var recover = await client.SendAsync(Post($"/api/migration/runs/{runId}/crystal/ai-recover", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, recover.StatusCode);
    }

    [Fact]
    public async Task WithoutAKeyCrystalAiRecoverReportsAi001AndDoesNotStart()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, _) = await SeedConvertedReportAsync(
            factory, client, "CrystalUpload",
            conversionRate: 0.0,
            state: BoldMigrate.Core.Enums.ReportState.Blocked,
            bucket: BoldMigrate.Core.Enums.ReportBucket.Blocked,
            blockReasonCode: "CR-NO-RDL");

        var status = await client.GetAsync($"/api/migration/runs/{runId}/crystal/ai-recover");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using (var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("applicable").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("configured").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("failedCount").GetInt32());
        }

        var recover = await client.SendAsync(Post($"/api/migration/runs/{runId}/crystal/ai-recover", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, recover.StatusCode);
        using (var doc = JsonDocument.Parse(await recover.Content.ReadAsStringAsync()))
        {
            Assert.Equal(ErrorCatalogue.Ai001, doc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task CrystalCredentialsStatusAndRecoverUnlockAllConfiguredModels()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, failedId) = await SeedConvertedReportAsync(
            factory, client, "CrystalUpload",
            conversionRate: 0.0,
            state: BoldMigrate.Core.Enums.ReportState.Blocked,
            bucket: BoldMigrate.Core.Enums.ReportBucket.Blocked,
            blockReasonCode: "CR-NO-RDL");

        // Configure OpenAI (non-Anthropic) and save its key in vault.
        var saveKey = await client.SendAsync(Post("/api/migration/ai/credentials", new
        {
            providerId = "openai",
            apiKey = "sk-test-openai-unlocked-1234567890"
        }));
        Assert.Equal(HttpStatusCode.OK, saveKey.StatusCode);

        var currentSettings = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        var settingsPayload = currentSettings!.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        settingsPayload["Ai.Visual.Provider"] = "openai";
        settingsPayload["Ai.Visual.Model"] = "gpt-4o";
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings") { Content = JsonContent.Create(settingsPayload) };
        put.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        put.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        put.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(put)).StatusCode);

        var credStatus = await client.GetAsync($"/api/migration/runs/{runId}/crystal/credentials/status");
        Assert.Equal(HttpStatusCode.OK, credStatus.StatusCode);
        using (var cDoc = JsonDocument.Parse(await credStatus.Content.ReadAsStringAsync()))
        {
            Assert.True(cDoc.RootElement.GetProperty("hasAiKey").GetBoolean());
            Assert.Equal("openai", cDoc.RootElement.GetProperty("aiProvider").GetString());
            Assert.Equal("gpt-4o", cDoc.RootElement.GetProperty("aiModel").GetString());
        }

        var recoverStatus = await client.GetAsync($"/api/migration/runs/{runId}/crystal/ai-recover");
        Assert.Equal(HttpStatusCode.OK, recoverStatus.StatusCode);
        using (var rDoc = JsonDocument.Parse(await recoverStatus.Content.ReadAsStringAsync()))
        {
            Assert.True(rDoc.RootElement.GetProperty("configured").GetBoolean());
            Assert.Equal("openai", rDoc.RootElement.GetProperty("provider").GetString());
            Assert.Equal("gpt-4o", rDoc.RootElement.GetProperty("model").GetString());
            Assert.Single(rDoc.RootElement.GetProperty("recoverable").EnumerateArray());
            Assert.Equal(failedId, rDoc.RootElement.GetProperty("recoverable")[0].GetProperty("reportId").GetGuid());
        }
    }

    [Fact]
    public async Task CrossSiteCrystalAiRecoverWithoutCsrfHeaderIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, _) = await SeedConvertedReportAsync(factory, client, "CrystalUpload");

        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/migration/runs/{runId}/crystal/ai-recover")
        {
            Content = JsonContent.Create(new { })
        };
        req.Headers.Add("Origin", "https://evil.example");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
