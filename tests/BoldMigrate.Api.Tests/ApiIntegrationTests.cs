using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

public sealed class BoldMigrateApiFactory : WebApplicationFactory<Program>, IDisposable
{
    private readonly bool _ownsTempRoot;
    public string TempRoot { get; }
    public string? OverrideApiAccessToken { get; set; }

    public BoldMigrateApiFactory() : this(null) { }

    public BoldMigrateApiFactory(string? tempRoot)
    {
        _ownsTempRoot = string.IsNullOrEmpty(tempRoot);
        TempRoot = string.IsNullOrEmpty(tempRoot)
            ? Path.Combine(Path.GetTempPath(), "BoldMigrate_ApiTests_" + Guid.NewGuid().ToString("N"))
            : tempRoot;
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        var dataDir = Path.Combine(TempRoot, "data");
        var stagingDir = Path.Combine(TempRoot, "staging");
        var logsDir = Path.Combine(TempRoot, "logs");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(logsDir);

        builder.UseSetting("BoldMigrate:DatabasePath", Path.Combine(dataDir, "test.db"));
        builder.UseSetting("BoldMigrate:StagingRootPath", stagingDir);
        builder.UseSetting("BoldMigrate:LogsPath", logsDir);
        builder.UseSetting("BoldMigrate:UrlShimEnabled", "true");
        builder.UseSetting("BoldMigrate:UrlShimListenPath", "/ReportServer");
        if (!string.IsNullOrEmpty(OverrideApiAccessToken))
        {
            builder.UseSetting("BoldMigrate:ApiAccessToken", OverrideApiAccessToken);
        }
    }

    public new void Dispose()
    {
        base.Dispose();
        if (!_ownsTempRoot) return;
        try
        {
            if (Directory.Exists(TempRoot))
                Directory.Delete(TempRoot, recursive: true);
        }
        catch { }
    }
}

public class ApiIntegrationTests
{
    [Fact]
    public async Task SecurityHeaders_And_CsrfProtection_AreEnforced()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var healthRes = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        Assert.Equal("nosniff", healthRes.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("SAMEORIGIN", healthRes.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", healthRes.Headers.GetValues("Referrer-Policy").Single());

        // Cross-site browser POST without CSRF header must be blocked with 403
        using var crossSiteReq = new HttpRequestMessage(HttpMethod.Post, "/api/migration/runs")
        {
            Content = JsonContent.Create(new { name = "Blocked", sourceUrl = "http://ssrs.local/ReportServer" })
        };
        crossSiteReq.Headers.Add("Origin", "https://evil.example");
        crossSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
        var blocked = await client.SendAsync(crossSiteReq);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);

        // Request with matching CSRF cookie + X-BoldMigrate-Csrf header succeeds
        var csrfValue = "test-csrf-token-value";
        using var validReq = new HttpRequestMessage(HttpMethod.Post, "/api/migration/runs")
        {
            Content = JsonContent.Create(new { name = "Valid", sourceUrl = "http://ssrs.local/ReportServer" })
        };
        validReq.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={csrfValue}");
        validReq.Headers.Add(SecurityMiddleware.CsrfHeaderName, csrfValue);
        validReq.Headers.Add("Origin", "http://localhost");
        var ok = await client.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task ApiAccessToken_WhenConfigured_RejectsUnauthenticatedApiCalls()
    {
        using var factory = new BoldMigrateApiFactory { OverrideApiAccessToken = "secret-operator-token-123" };
        using var client = factory.CreateClient();

        var unauth = await client.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var authReq = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        authReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret-operator-token-123");
        var authed = await client.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, authed.StatusCode);
    }

    [Fact]
    public async Task SettingsController_RejectsReservedShimPath_And_LoadsRules()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        var badRes = await client.PutAsJsonAsync("/api/settings", new Dictionary<string, object>
        {
            ["UrlShim.ListenPath"] = "/api",
            ["UrlShim.Enabled"] = true,
            ["Validation.DataAccuracyThreshold"] = 99.5,
            ["Validation.SampleRowLimit"] = 10000,
            ["Extraction.MaxParallel"] = 4,
            ["Upload.MaxParallel"] = 4
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);

        var rulesRes = await client.GetAsync("/api/settings/rules");
        Assert.Equal(HttpStatusCode.OK, rulesRes.StatusCode);
        var rulesJson = await rulesRes.Content.ReadAsStringAsync();
        Assert.Contains("rules", rulesJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SettingsController_NormalizesAndPersistsConversionSettings()
    {
        var sharedRoot = Path.Combine(Path.GetTempPath(), "BoldMigrate_SettingsPersist_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sharedRoot);
        try
        {
            using (var factory1 = new BoldMigrateApiFactory(sharedRoot))
            using (var client1 = factory1.CreateClient())
            {
                var putRes = await client1.PutAsJsonAsync("/api/settings", new Dictionary<string, object?>
                {
                    ["UrlShim.ListenPath"] = "/ReportServer",
                    ["Conversion.KeepEvidence"] = false,
                    ["Conversion.MaxParallel"] = 99,
                    ["Conversion.DesignerMode"] = "online",
                    ["Conversion.MarkerStyle"] = "annotation",
                    ["Conversion.AcceptRate"] = 88,
                    ["Conversion.DataFolders"] = @"C:\CrystalData"
                });

                Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
                using var doc = JsonDocument.Parse(await putRes.Content.ReadAsStringAsync());
                Assert.False(doc.RootElement.GetProperty("Conversion.KeepEvidence").GetBoolean());
                // The ceiling is 16 now, not 4: an operator with the memory for it may ask for it.
                Assert.Equal(16, doc.RootElement.GetProperty("Conversion.MaxParallel").GetInt32());
                Assert.Equal("auto", doc.RootElement.GetProperty("Conversion.DesignerMode").GetString());
                Assert.Equal("Annotation", doc.RootElement.GetProperty("Conversion.MarkerStyle").GetString());
                Assert.Equal(88, doc.RootElement.GetProperty("Conversion.AcceptRate").GetInt32());
                Assert.Equal(@"C:\CrystalData", doc.RootElement.GetProperty("Conversion.DataFolders").GetString());
            }

            // Restart against the same data directory and confirm settings.json reloaded
            using (var factory2 = new BoldMigrateApiFactory(sharedRoot))
            using (var client2 = factory2.CreateClient())
            {
                var getRes = await client2.GetAsync("/api/settings");
                Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
                using var doc2 = JsonDocument.Parse(await getRes.Content.ReadAsStringAsync());
                Assert.False(doc2.RootElement.GetProperty("Conversion.KeepEvidence").GetBoolean());
                // Still 16 after the round trip through settings.json: the clamp did not quietly
                // rewrite what the operator asked for.
                Assert.Equal(16, doc2.RootElement.GetProperty("Conversion.MaxParallel").GetInt32());
                Assert.Equal("Annotation", doc2.RootElement.GetProperty("Conversion.MarkerStyle").GetString());
                Assert.Equal(@"C:\CrystalData", doc2.RootElement.GetProperty("Conversion.DataFolders").GetString());
            }
        }
        finally
        {
            try { if (Directory.Exists(sharedRoot)) Directory.Delete(sharedRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task ProgramStartup_UpgradesLegacySqliteSchema_WithoutDataLoss()
    {
        var legacyRoot = Path.Combine(Path.GetTempPath(), "BoldMigrate_LegacyDb_" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(legacyRoot, "data");
        Directory.CreateDirectory(dataDir);
        var dbPath = Path.Combine(dataDir, "test.db");
        var legacyRunId = Guid.NewGuid();
        var legacyItemId = Guid.NewGuid();
        var legacyRunStr = legacyRunId.ToString("D").ToUpperInvariant();
        var legacyItemStr = legacyItemId.ToString("D").ToUpperInvariant();

        try
        {
            // Seed a pre-Crystal SQLite database lacking the new columns and tables
            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"
                    CREATE TABLE MigrationRuns (
                        Id TEXT NOT NULL PRIMARY KEY,
                        Name TEXT NOT NULL,
                        Status TEXT NOT NULL,
                        CurrentStep INTEGER NOT NULL,
                        SourceServerUrl TEXT NOT NULL,
                        SourceVersion TEXT NOT NULL,
                        SourceApi TEXT NOT NULL,
                        DestinationServerUrl TEXT NOT NULL,
                        DestinationUserEmail TEXT NOT NULL,
                        CredentialMode TEXT NOT NULL,
                        CreatedUtc TEXT NOT NULL,
                        UpdatedUtc TEXT NOT NULL,
                        CreatedBy TEXT NOT NULL,
                        StagingPath TEXT NOT NULL
                    );
                    CREATE TABLE CatalogItems (
                        Id TEXT NOT NULL PRIMARY KEY,
                        RunId TEXT NOT NULL,
                        ItemType TEXT NOT NULL,
                        SourcePath TEXT NOT NULL,
                        SourceItemId TEXT NOT NULL,
                        Name TEXT NOT NULL,
                        ParentPath TEXT NOT NULL,
                        SizeBytes INTEGER NOT NULL,
                        ModifiedUtc TEXT NOT NULL,
                        StagedFilePath TEXT NULL,
                        Hash TEXT NULL,
                        DestinationItemId TEXT NULL
                    );
                    CREATE TABLE ReportRecords (
                        CatalogItemId TEXT NOT NULL PRIMARY KEY,
                        Bucket TEXT NOT NULL,
                        BlockReasonCode TEXT NULL,
                        State TEXT NOT NULL,
                        RdlSchemaVersion TEXT NULL,
                        DataSourceRefs TEXT NULL,
                        DataSetRefs TEXT NULL,
                        ParameterCount INTEGER NOT NULL,
                        UploadAttempts INTEGER NOT NULL,
                        IdempotencyKey TEXT NULL,
                        ExcludedReason TEXT NULL
                    );
                    CREATE TABLE ValidationResults (
                        Id TEXT NOT NULL PRIMARY KEY,
                        ReportId TEXT NOT NULL,
                        DataAccuracy TEXT NOT NULL,
                        VisualSimilarity TEXT NULL,
                        RowsSource INTEGER NOT NULL,
                        RowsDestination INTEGER NOT NULL,
                        LayoutShifts INTEGER NOT NULL,
                        SourcePageCount INTEGER NULL,
                        DestinationPageCount INTEGER NULL,
                        RenderSummary TEXT NULL,
                        ParameterSetHash TEXT NOT NULL,
                        RunUtc TEXT NOT NULL
                    );
                    INSERT INTO MigrationRuns (Id, Name, Status, CurrentStep, SourceServerUrl, SourceVersion, SourceApi, DestinationServerUrl, DestinationUserEmail, CredentialMode, CreatedUtc, UpdatedUtc, CreatedBy, StagingPath)
                    VALUES ('{legacyRunStr}', 'LegacySsrsRun', 'Discovered', 2, 'http://ssrs.local', '2019', 'RestV2', '', '', 'InMemory', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', 'op', '/tmp');
                    INSERT INTO CatalogItems (Id, RunId, ItemType, SourcePath, SourceItemId, Name, ParentPath, SizeBytes, ModifiedUtc)
                    VALUES ('{legacyItemStr}', '{legacyRunStr}', 'Report', '/Sales/Legacy', 'item-1', 'Legacy', '/Sales', 100, '2026-01-01T00:00:00Z');
                    INSERT INTO ReportRecords (CatalogItemId, Bucket, State, ParameterCount, UploadAttempts)
                    VALUES ('{legacyItemStr}', 'Clean', 'Discovered', 0, 0);";
                await cmd.ExecuteNonQueryAsync();
            }

            // Close SQLite connection pools before starting host
            SqliteConnection.ClearAllPools();

            using var factory = new BoldMigrateApiFactory(legacyRoot);
            using var client = factory.CreateClient();
            var health = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            using var scope = factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();

            var run = await store.GetRunAsync(legacyRunId);
            Assert.NotNull(run);
            Assert.Equal("LegacySsrsRun", run.Name);
            Assert.Equal(SourceKind.SsrsRest, run.SourceKind);

            var item = await store.GetCatalogItemAsync(legacyItemId);
            Assert.NotNull(item);
            Assert.Equal(SourceItemFormat.Rdl, item.SourceFormat);
            Assert.NotNull(item.ReportRecord);
            Assert.Equal(0, item.ReportRecord!.FidelityMapped);

            await store.AddFidelityFindingsAsync([
                new FidelityFinding { RunId = legacyRunId, CatalogItemId = legacyItemId, Path = "Report", Construct = "Test", Status = MapStatus.Mapped }
            ]);
            Assert.Single(await store.GetFidelityFindingsByRunAsync(legacyRunId));

            await store.AddConversionArtifactsAsync([
                new ConversionArtifact { RunId = legacyRunId, CatalogItemId = legacyItemId, Kind = "Log", RelativePath = "run.log", SizeBytes = 10 }
            ]);
            Assert.Single(await store.GetConversionArtifactsByRunAsync(legacyRunId));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(legacyRoot)) Directory.Delete(legacyRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task ScannerController_RejectsUnsupportedExtension()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        using var content = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes("not an rdl"));
        content.Add(fileContent, "file", "payload.exe");

        var res = await client.PostAsync("/api/scanner/analyse", content);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task MigrationController_EnforcesSrc007_RedactsSecrets_AndHidesBearerJwtOnDesignerConfig()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        var createRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "SecurityRun",
            sourceUrl = "http://ssrs.corp.local/ReportServer",
            forceNew = true
        });
        Assert.Equal(HttpStatusCode.OK, createRes.StatusCode);
        var run = await createRes.Content.ReadFromJsonAsync<MigrationRun>();
        Assert.NotNull(run);

        // 1. Basic auth over plain non-loopback HTTP must return SRC-007
        var src007Res = await client.PostAsJsonAsync($"/api/migration/runs/{run!.Id}/connect", new
        {
            sourceUrl = "http://ssrs.corp.local/ReportServer",
            username = "admin",
            password = "SecretPassword1!",
            authMode = "Basic"
        });
        Assert.Equal(HttpStatusCode.BadRequest, src007Res.StatusCode);
        var src007Body = await src007Res.Content.ReadAsStringAsync();
        Assert.Contains("SRC-007", src007Body);

        // 2. Seed staged data source with secret password + destination token, verify redaction & zero JWT exposure
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var staging = scope.ServiceProvider.GetRequiredService<IStagingStore>();
            var credStore = scope.ServiceProvider.GetRequiredService<ICredentialStore>();

            credStore.SetDestinationToken("super-secret-jwt-token");
            run.DestinationServerUrl = "http://boldreports.local:8090/reporting/site/site1";
            await store.UpdateRunAsync(run);

            var dsXml = Encoding.UTF8.GetBytes(@"<?xml version=""1.0"" encoding=""utf-8""?>
<RptDataSource xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2010/01/dataourcedefinition"">
  <ConnectionProperties>
    <Extension>SQL</Extension>
    <ConnectString>Server=sql.local;Database=Sales;User Id=sa;Password=TopSecretSqlPass!</ConnectString>
  </ConnectionProperties>
</RptDataSource>");
            var stagedPath = await staging.StageFileAsync(run.Id, "/DataSources/SalesDS.rsds", dsXml);

            await store.AddCatalogItemsAsync([
                new CatalogItem
                {
                    Id = Guid.NewGuid(),
                    RunId = run.Id,
                    ItemType = ItemType.DataSource,
                    Name = "SalesDS",
                    SourcePath = "/DataSources/SalesDS",
                    ParentPath = "/DataSources",
                    StagedFilePath = stagedPath
                }
            ]);
        }

        var dsRes = await client.GetAsync($"/api/migration/runs/{run.Id}/datasources");
        Assert.Equal(HttpStatusCode.OK, dsRes.StatusCode);
        var dsBody = await dsRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TopSecretSqlPass!", dsBody);

        var designerRes = await client.GetAsync($"/api/migration/runs/{run.Id}/designer-config");
        Assert.Equal(HttpStatusCode.OK, designerRes.StatusCode);
        var designerRaw = await designerRes.Content.ReadAsStringAsync();
        using var designerDoc = JsonDocument.Parse(designerRaw);
        Assert.Equal(string.Empty, designerDoc.RootElement.GetProperty("serviceAuthorizationToken").GetString());
        Assert.True(designerDoc.RootElement.GetProperty("hasAuthorizationToken").GetBoolean());
        Assert.DoesNotContain("super-secret-jwt-token", designerRaw);

        // 3. DeltaSync on unknown run returns 404 (not unhandled KeyNotFoundException 500)
        var missingDelta = await client.PostAsync($"/api/migration/runs/{Guid.NewGuid()}/delta-sync", null);
        Assert.Equal(HttpStatusCode.NotFound, missingDelta.StatusCode);
    }

    [Fact]
    public async Task UrlShim_BlocksUnsafeExternalRedirects_And_AllowsSameOrigin()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var run = new MigrationRun
            {
                Id = Guid.NewGuid(),
                Name = "ShimTest",
                Status = RunStatus.CutOver,
                SourceServerUrl = "http://ssrs.local/ReportServer",
                DestinationServerUrl = "https://reports.corp.local/reporting/site/site1",
                CreatedUtc = DateTime.UtcNow
            };
            await store.CreateRunAsync(run);
            await store.AddUrlMappingsAsync([
                new UrlMapping
                {
                    Id = Guid.NewGuid(),
                    RunId = run.Id,
                    SourcePath = "/Finance/Unsafe",
                    DestinationUrl = "https://attacker.example/phish"
                },
                new UrlMapping
                {
                    Id = Guid.NewGuid(),
                    RunId = run.Id,
                    SourcePath = "/Finance/Safe",
                    DestinationUrl = "https://reports.corp.local/reporting/site/site1/reports/123"
                }
            ]);
        }

        var unsafeRes = await client.GetAsync("/ReportServer?/Finance/Unsafe");
        Assert.Equal(HttpStatusCode.BadRequest, unsafeRes.StatusCode);

        var safeRes = await client.GetAsync("/ReportServer?/Finance/Safe&Year=2026");
        Assert.Equal(HttpStatusCode.Redirect, safeRes.StatusCode);
        Assert.Equal("https://reports.corp.local/reporting/site/site1/reports/123?Year=2026", safeRes.Headers.Location?.ToString());
    }
}
