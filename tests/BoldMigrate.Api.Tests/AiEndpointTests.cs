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

    // --- AI restructure of converted RDL --------------------------------------------------------

    private static async Task<(Guid RunId, Guid ReportId)> SeedConvertedReportAsync(BoldMigrateApiFactory factory, HttpClient client, string sourceKind)
    {
        var run = await client.SendAsync(Post("/api/migration/runs", new { name = "Restructure " + sourceKind, sourceKind, forceNew = true }));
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
                ItemType = BoldMigrate.Core.Enums.ItemType.Report
            }
        ]);
        await store.AddReportRecordAsync(new BoldMigrate.Core.Models.ReportRecord { CatalogItemId = reportId, ConversionRate = 70 });
        return (runId, reportId);
    }

    [Fact]
    public async Task RestructureIsNotOfferedForAnSsrsRun()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var run = await client.SendAsync(Post("/api/migration/runs", new { name = "SSRS", sourceUrl = "http://ssrs.local/ReportServer" }));
        using var runDoc = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var status = await client.GetAsync($"/api/migration/runs/{runId}/ai-restructure");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("applicable").GetBoolean());

        var bulk = await client.SendAsync(Post($"/api/migration/runs/{runId}/ai-restructure", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, bulk.StatusCode);
    }

    [Fact]
    public async Task WithoutAKeyRestructureExplainsItselfAndChangesNothing()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, reportId) = await SeedConvertedReportAsync(factory, client, "CrystalUpload");

        var status = await client.GetAsync($"/api/migration/runs/{runId}/ai-restructure");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using (var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("applicable").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("configured").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("running").GetBoolean());
        }

        var report = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure");
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        using (var doc = JsonDocument.Parse(await report.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("available").GetBoolean());
            Assert.Equal(ErrorCatalogue.Ai001, doc.RootElement.GetProperty("errorCode").GetString());
            Assert.NotEmpty(doc.RootElement.GetProperty("instructions").EnumerateArray());
        }

        var bulk = await client.SendAsync(Post($"/api/migration/runs/{runId}/ai-restructure", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, bulk.StatusCode);

        var accept = await client.SendAsync(Post($"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure/accept", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, accept.StatusCode);

        var revert = await client.SendAsync(Post($"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure/revert", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, revert.StatusCode);

        var candidate = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure/candidate.rdl");
        Assert.Equal(HttpStatusCode.NotFound, candidate.StatusCode);
    }

    [Fact]
    public async Task ARestructureOfAReportFromAnotherRunIsNotFound()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (_, reportId) = await SeedConvertedReportAsync(factory, client, "WordUpload");
        var (otherRunId, _) = await SeedConvertedReportAsync(factory, client, "PowerPointUpload");

        var res = await client.SendAsync(Post($"/api/migration/runs/{otherRunId}/reports/{reportId}/ai-restructure", new { }));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task ACrossSiteRestructureWithoutTheCsrfHeaderIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var (runId, reportId) = await SeedConvertedReportAsync(factory, client, "CrystalUpload");

        foreach (var url in new[]
        {
            $"/api/migration/runs/{runId}/ai-restructure",
            $"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure",
            $"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure/accept",
            $"/api/migration/runs/{runId}/reports/{reportId}/ai-restructure/revert"
        })
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { }) };
            req.Headers.Add("Origin", "https://evil.example");
            req.Headers.Add("Sec-Fetch-Site", "cross-site");

            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }
}
