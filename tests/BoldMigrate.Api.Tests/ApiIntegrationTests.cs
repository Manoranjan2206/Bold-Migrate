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

    [Fact]
    public async Task StagedReportRenderer_ProducesNonEmptyPdfBytes()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new { name = "Renderer PDF Test", sourceKind = "WordUpload", forceNew = true });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = scope.ServiceProvider.GetRequiredService<IStagingStore>();
        var renderer = scope.ServiceProvider.GetRequiredService<IStagedReportRenderer>();

        var rdlBytes = Encoding.UTF8.GetBytes(@"<?xml version=""1.0"" encoding=""utf-8""?>
<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"" xmlns:rd=""http://schemas.microsoft.com/SQLServer/reporting/reportdesigner"">
  <ReportSections>
    <ReportSection>
      <Body>
        <ReportItems>
          <Textbox Name=""TitleBox"">
            <CanGrow>true</CanGrow>
            <Paragraphs><Paragraph><TextRuns><TextRun><Value>Render Verification</Value><Style /></TextRun></TextRuns><Style /></Paragraph></Paragraphs>
            <Top>0.2in</Top>
            <Left>0.2in</Left>
            <Height>0.5in</Height>
            <Width>3in</Width>
            <Style />
          </Textbox>
        </ReportItems>
        <Height>1in</Height>
        <Style />
      </Body>
      <Width>4in</Width>
      <Page>
        <PageHeight>11in</PageHeight>
        <PageWidth>8.5in</PageWidth>
        <Style />
      </Page>
    </ReportSection>
  </ReportSections>
</Report>");
        var stagedPath = await staging.StageFileAsync(runId, "/RenderCheck.rdl", rdlBytes);
        await store.AddCatalogItemsAsync([
            new CatalogItem
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                ItemType = ItemType.Report,
                Name = "RenderCheck",
                SourcePath = "/RenderCheck",
                ParentPath = "/",
                StagedFilePath = stagedPath
            }
        ]);

        var pdf = await renderer.RenderStagedReportAsync(runId, "/RenderCheck", "PDF", new Dictionary<string, string>());
        Assert.NotNull(pdf);
        Assert.True(pdf!.Length > 100, $"Expected non-empty PDF bytes, got {pdf.Length}.");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public async Task BulkRemapDataSources_RedactsPasswordsInPreviewResponses()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new { name = "Remap Redact", sourceUrl = "http://ssrs.local/ReportServer", forceNew = true });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var staging = scope.ServiceProvider.GetRequiredService<IStagingStore>();
            var rsdsBytes = Encoding.UTF8.GetBytes(@"<DataSourceDefinition xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2006/03/reportdatasource"">
  <Extension>SQL</Extension>
  <ConnectString>Data Source=old-sql.corp;Initial Catalog=Sales;User ID=sa;Password=TopSecretPassword99!</ConnectString>
  <CredentialRetrieval>Store</CredentialRetrieval>
</DataSourceDefinition>");
            var stagedPath = await staging.StageFileAsync(runId, "/DataSources/ProdDS.rsds", rsdsBytes);
            await store.AddCatalogItemsAsync([
                new CatalogItem
                {
                    Id = Guid.NewGuid(),
                    RunId = runId,
                    ItemType = ItemType.DataSource,
                    Name = "ProdDS",
                    SourcePath = "/DataSources/ProdDS",
                    ParentPath = "/DataSources",
                    StagedFilePath = stagedPath
                }
            ]);
        }

        var remapRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/datasources/bulk-remap", new
        {
            findServer = "old-sql.corp",
            replaceServer = "new-sql.corp",
            dryRun = true
        });
        Assert.Equal(HttpStatusCode.OK, remapRes.StatusCode);
        var raw = await remapRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TopSecretPassword99!", raw, StringComparison.Ordinal);
        Assert.Contains("new-sql.corp", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SkipValidation_And_ValidateAll_PreserveExcludedAndBlockedStates()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new { name = "Validation Exclude Guard", sourceUrl = "http://ssrs.local/ReportServer", forceNew = true });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var excludedId = Guid.NewGuid();
        var blockedId = Guid.NewGuid();
        var activeId = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            await store.AddCatalogItemsAsync([
                new CatalogItem { Id = excludedId, RunId = runId, ItemType = ItemType.Report, Name = "ExcludedRpt", SourcePath = "/ExcludedRpt", ParentPath = "/" },
                new CatalogItem { Id = blockedId, RunId = runId, ItemType = ItemType.Report, Name = "BlockedRpt", SourcePath = "/BlockedRpt", ParentPath = "/" },
                new CatalogItem { Id = activeId, RunId = runId, ItemType = ItemType.Report, Name = "ActiveRpt", SourcePath = "/ActiveRpt", ParentPath = "/" }
            ]);
            await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = excludedId, State = ReportState.Excluded, Bucket = ReportBucket.Clean, ExcludedReason = "Deselected" });
            await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = blockedId, State = ReportState.Blocked, Bucket = ReportBucket.Blocked });
            await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = activeId, State = ReportState.Analysed, Bucket = ReportBucket.Clean });
        }

        var skipRes = await client.PostAsync($"/api/migration/runs/{runId}/skip-validation", null);
        Assert.Equal(HttpStatusCode.OK, skipRes.StatusCode);

        using (var verifyScope = factory.Services.CreateScope())
        {
            var store = verifyScope.ServiceProvider.GetRequiredService<IMigrationStore>();
            Assert.Equal(ReportState.Excluded, (await store.GetReportRecordAsync(excludedId))!.State);
            Assert.Equal(ReportState.Blocked, (await store.GetReportRecordAsync(blockedId))!.State);
            Assert.Equal(ReportState.AutoPassed, (await store.GetReportRecordAsync(activeId))!.State);
            Assert.Empty(await store.GetValidationResultsAsync(excludedId));
            Assert.Empty(await store.GetValidationResultsAsync(blockedId));
            Assert.NotEmpty(await store.GetValidationResultsAsync(activeId));
        }
    }

    [Fact]
    public async Task BoldDeleteTool_BlocksLinkLocalMetadataUrls()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var res = await client.PostAsJsonAsync("/api/tools/bold-delete/list", new
        {
            url = "http://169.254.169.254/latest/meta-data",
            email = "admin@example.com",
            password = "secret"
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task LocalFolderDiscover_StagesRdlAndAutoDetectedSiblings_IntoAnalysedRun()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "bm_lf_test_" + Guid.NewGuid().ToString("N"));
        var reportsDir = Path.Combine(tempRoot, "Reports");
        var salesDir = Path.Combine(reportsDir, "Sales");
        var dsDir = Path.Combine(tempRoot, "Datasources");
        var dsetDir = Path.Combine(tempRoot, "Datasets");
        Directory.CreateDirectory(salesDir);
        Directory.CreateDirectory(dsDir);
        Directory.CreateDirectory(dsetDir);

        const string validRdl = """
            <?xml version="1.0" encoding="utf-8"?>
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
              <DataSources>
                <DataSource Name="SalesDB">
                  <DataSourceReference>SalesDB</DataSourceReference>
                </DataSource>
              </DataSources>
              <ReportSections>
                <ReportSection>
                  <Body><Height>2in</Height></Body>
                  <Width>6in</Width>
                  <Page><PageHeight>11in</PageHeight><PageWidth>8.5in</PageWidth></Page>
                </ReportSection>
              </ReportSections>
            </Report>
            """;
        var validRdlPath = Path.Combine(salesDir, "RevenueSummary.rdl");
        await File.WriteAllTextAsync(validRdlPath, validRdl);
        var originalBytes = await File.ReadAllBytesAsync(validRdlPath);

        // Include an XXE/DOCTYPE malformed file to confirm SafeXml rejects it without aborting valid reports.
        await File.WriteAllTextAsync(
            Path.Combine(reportsDir, "Malformed.rdl"),
            "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Report>&xxe;</Report>");

        await File.WriteAllTextAsync(
            Path.Combine(dsDir, "SalesDB.rsds"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <DataSourceDefinition xmlns="http://schemas.microsoft.com/sqlserver/reporting/2006/03/reportdatasource">
              <Extension>SQL</Extension>
              <ConnectString>Data Source=localhost;Initial Catalog=Sales</ConnectString>
              <CredentialRetrieval>Integrated</CredentialRetrieval>
            </DataSourceDefinition>
            """);

        await File.WriteAllTextAsync(
            Path.Combine(dsetDir, "MonthlyOrders.rsd"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <SharedDataSet xmlns="http://schemas.microsoft.com/sqlserver/reporting/2010/01/shareddatasetdefinition">
              <DataSet Name="MonthlyOrders">
                <Query>
                  <DataSourceReference>SalesDB</DataSourceReference>
                  <CommandText>SELECT 1</CommandText>
                </Query>
              </DataSet>
            </SharedDataSet>
            """);

        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

            var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
            {
                name = "Local .RDL Folder",
                sourceUrl = "",
                forceNew = true,
                sourceKind = "LocalRdlFolder"
            });
            Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
            using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
            var runId = runDoc.RootElement.GetProperty("id").GetGuid();

            var discoverRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/local-folder/discover", new
            {
                reportFolder = reportsDir,
                recursive = true
            });
            Assert.Equal(HttpStatusCode.OK, discoverRes.StatusCode);

            using var discDoc = JsonDocument.Parse(await discoverRes.Content.ReadAsStringAsync());
            Assert.True(discDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(1, discDoc.RootElement.GetProperty("discoveredReports").GetInt32());
            Assert.Equal(1, discDoc.RootElement.GetProperty("discoveredDataSources").GetInt32());
            Assert.Equal(1, discDoc.RootElement.GetProperty("discoveredDataSets").GetInt32());
            Assert.Equal(1, discDoc.RootElement.GetProperty("discoveredFolders").GetInt32());
            var invalid = discDoc.RootElement.GetProperty("invalidFiles").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains(invalid, msg => msg != null && msg.Contains("Malformed.rdl", StringComparison.OrdinalIgnoreCase));

            var reportsRes = await client.GetAsync($"/api/migration/runs/{runId}/reports");
            Assert.Equal(HttpStatusCode.OK, reportsRes.StatusCode);
            using var reportsDoc = JsonDocument.Parse(await reportsRes.Content.ReadAsStringAsync());
            var reports = reportsDoc.RootElement.EnumerateArray().ToList();
            Assert.Single(reports);
            Assert.Equal("RevenueSummary", reports[0].GetProperty("name").GetString());
            Assert.Equal("/Sales", reports[0].GetProperty("folder").GetString());

            var pollRes = await client.GetAsync($"/api/migration/runs/{runId}/poll");
            Assert.Equal(HttpStatusCode.OK, pollRes.StatusCode);
            using var pollDoc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            Assert.Equal("Analysed", pollDoc.RootElement.GetProperty("status").GetString());
            Assert.Equal("LocalRdlFolder", pollDoc.RootElement.GetProperty("sourceKind").GetString());
            Assert.Equal(1, pollDoc.RootElement.GetProperty("reportsTotal").GetInt32());

            // Invariant 1: source files on disk remain completely unmodified.
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(validRdlPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LocalFolderDiscover_RejectsPathTraversalAndUncPaths()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "Local .RDL Folder",
            sourceUrl = "",
            forceNew = true,
            sourceKind = "LocalRdlFolder"
        });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var traversalRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/local-folder/discover", new
        {
            reportFolder = @"C:\exports\..\secrets"
        });
        Assert.Equal(HttpStatusCode.BadRequest, traversalRes.StatusCode);

        var uncRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/local-folder/discover", new
        {
            reportFolder = @"\\fileserver\shared\reports"
        });
        Assert.Equal(HttpStatusCode.BadRequest, uncRes.StatusCode);
    }

    [Fact]
    public async Task UrlShim_MatchesCaseInsensitive_And_SkipsAbandonedRuns()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var abandoned = new MigrationRun
            {
                Id = Guid.NewGuid(),
                Name = "AbandonedRun",
                Status = RunStatus.Abandoned,
                SourceServerUrl = "http://ssrs.local/ReportServer",
                DestinationServerUrl = "https://reports.corp.local/reporting/site/site1",
                CreatedUtc = DateTime.UtcNow.AddMinutes(5)
            };
            var active = new MigrationRun
            {
                Id = Guid.NewGuid(),
                Name = "ActiveRun",
                Status = RunStatus.CutOver,
                SourceServerUrl = "http://ssrs.local/ReportServer",
                DestinationServerUrl = "https://reports.corp.local/reporting/site/site1",
                CreatedUtc = DateTime.UtcNow
            };
            await store.CreateRunAsync(abandoned);
            await store.CreateRunAsync(active);
            await store.AddUrlMappingsAsync([
                new UrlMapping
                {
                    Id = Guid.NewGuid(),
                    RunId = abandoned.Id,
                    SourcePath = "/Finance/Monthly",
                    DestinationUrl = "https://reports.corp.local/reporting/site/site1/reports/abandoned"
                },
                new UrlMapping
                {
                    Id = Guid.NewGuid(),
                    RunId = active.Id,
                    SourcePath = "/Finance/Monthly",
                    DestinationUrl = "https://reports.corp.local/reporting/site/site1/reports/active"
                }
            ]);
        }

        // Different casing and omitted leading slash should still resolve to active non-abandoned run
        var hit = await client.GetAsync("/ReportServer?/finance/monthly");
        Assert.Equal(HttpStatusCode.Redirect, hit.StatusCode);
        Assert.Equal("https://reports.corp.local/reporting/site/site1/reports/active", hit.Headers.Location?.ToString());

        var miss = await client.GetAsync("/ReportServer?/Unknown/Report");
        Assert.Equal(HttpStatusCode.NotFound, miss.StatusCode);
    }

    [Fact]
    public async Task ScannerController_ReturnsRichMetadataAndCompatibilityWarnings()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        const string rdl2008 = """
            <?xml version="1.0" encoding="utf-8"?>
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2008/01/reportdefinition">
              <DataSources>
                <DataSource Name="SalesDS"><DataSourceReference>/DataSources/SalesDS</DataSourceReference></DataSource>
              </DataSources>
              <DataSets>
                <DataSet Name="OrdersDS">
                  <SharedDataSet><SharedDataSetReference>/DataSets/Orders</SharedDataSetReference></SharedDataSet>
                </DataSet>
              </DataSets>
              <ReportParameters>
                <ReportParameter Name="Year"><DataType>Integer</DataType></ReportParameter>
              </ReportParameters>
              <CodeModules><CodeModule>CustomHelper, Version=1.0.0.0</CodeModule></CodeModules>
              <Body><Height>2in</Height></Body>
              <Width>6in</Width>
            </Report>
            """;

        using var content = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(rdl2008));
        content.Add(fileContent, "file", "LegacyCheck.rdl");

        var res = await client.PostAsync("/api/scanner/analyse", content);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("LegacyCheck.rdl", root.GetProperty("fileName").GetString());
        Assert.Equal("2016", root.GetProperty("schemaVersion").GetString());
        Assert.Equal("NeedsReview", root.GetProperty("bucket").GetString());
        Assert.Equal("CF-ASSEMBLY", root.GetProperty("blockReasonCode").GetString());
        Assert.Equal(1, root.GetProperty("parameterCount").GetInt32());

        var featureTags = root.GetProperty("featureTags").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("CustomAssembly", featureTags);
        Assert.Contains("SharedDataSource", featureTags);
        Assert.Contains("SharedDataSet", featureTags);

        var dsNames = root.GetProperty("dataSourceNames").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("SalesDS", dsNames);

        var dsetRefs = root.GetProperty("sharedDataSetReferences").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("/DataSets/Orders", dsetRefs);

        var warnings = root.GetProperty("warnings").EnumerateArray().ToList();
        Assert.Contains(warnings, w =>
            w.GetProperty("code").GetString() == "CF-ASSEMBLY" &&
            w.GetProperty("bucket").GetString() == "NeedsReview" &&
            !string.IsNullOrWhiteSpace(w.GetProperty("article").GetString()));
    }

    [Fact]
    public async Task DiagnosticsController_ReportPdfAndSummary_SupportTxtAndHtmlWithEncoding()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        Guid runId;
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var run = new MigrationRun
            {
                Id = Guid.NewGuid(),
                Name = "Run <script>alert(1)</script>",
                SourceKind = SourceKind.SsrsRest,
                SourceServerUrl = "http://ssrs.local/ReportServer",
                Status = RunStatus.Analysed,
                CurrentStep = 2
            };
            runId = run.Id;
            await store.CreateRunAsync(run);

            var rptId = Guid.NewGuid();
            await store.AddCatalogItemsAsync([
                new CatalogItem
                {
                    Id = rptId,
                    RunId = run.Id,
                    ItemType = ItemType.Report,
                    Name = "Q1 <Report>",
                    SourcePath = "/Sales/Q1 <Report>",
                    ParentPath = "/Sales"
                }
            ]);
            await store.AddReportRecordAsync(new ReportRecord
            {
                CatalogItemId = rptId,
                State = ReportState.AutoPassed,
                Bucket = ReportBucket.Clean,
                ConversionVerdict = "CONVERTED 100%"
            });
        }

        var txtRes = await client.GetAsync($"/api/diagnostics/runs/{runId}/report-pdf");
        Assert.Equal(HttpStatusCode.OK, txtRes.StatusCode);
        Assert.Equal("text/plain", txtRes.Content.Headers.ContentType?.MediaType);
        Assert.Contains("BOLD MIGRATE", await txtRes.Content.ReadAsStringAsync());

        var htmlFromPdfRoute = await client.GetAsync($"/api/diagnostics/runs/{runId}/report-pdf?format=html");
        Assert.Equal(HttpStatusCode.OK, htmlFromPdfRoute.StatusCode);
        Assert.Equal("text/html", htmlFromPdfRoute.Content.Headers.ContentType?.MediaType);
        var htmlBody = await htmlFromPdfRoute.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert(1)</script>", htmlBody);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", htmlBody);
        Assert.Contains("Q1 &lt;Report&gt;", htmlBody);

        var summaryHtmlRes = await client.GetAsync($"/api/diagnostics/runs/{runId}/report-summary");
        Assert.Equal(HttpStatusCode.OK, summaryHtmlRes.StatusCode);
        Assert.Equal("text/html", summaryHtmlRes.Content.Headers.ContentType?.MediaType);

        var summaryTxtRes = await client.GetAsync($"/api/diagnostics/runs/{runId}/report-summary?format=txt");
        Assert.Equal(HttpStatusCode.OK, summaryTxtRes.StatusCode);
        Assert.Equal("text/plain", summaryTxtRes.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task MigrationController_Fetch_HandlesLocalRdlFolderAndEmptyBodySsrsRuns()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "bm_fetch_lf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        await File.WriteAllTextAsync(Path.Combine(tempRoot, "Daily.rdl"), """
            <?xml version="1.0" encoding="utf-8"?>
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
              <Body><Height>2in</Height></Body>
              <Width>6in</Width>
            </Report>
            """);

        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

            // 1. LocalRdlFolder run with no SourceFolderPath and no body -> 400 Bad Request
            var lfRes = await client.PostAsJsonAsync("/api/migration/runs", new
            {
                name = "Local Fetch Test",
                sourceUrl = "",
                forceNew = true,
                sourceKind = "LocalRdlFolder"
            });
            Assert.Equal(HttpStatusCode.OK, lfRes.StatusCode);
            var lfRunId = JsonDocument.Parse(await lfRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

            var missingPathRes = await client.PostAsync($"/api/migration/runs/{lfRunId}/fetch", null);
            Assert.Equal(HttpStatusCode.BadRequest, missingPathRes.StatusCode);
            Assert.Contains("Folder path is required", await missingPathRes.Content.ReadAsStringAsync());

            // 2. LocalRdlFolder /fetch with folderPath in JSON body -> stages & assesses cleanly
            var discoverViaFetchRes = await client.PostAsJsonAsync($"/api/migration/runs/{lfRunId}/fetch", new
            {
                folderPath = tempRoot,
                recursive = true
            });
            Assert.Equal(HttpStatusCode.OK, discoverViaFetchRes.StatusCode);
            using var fetchDoc = JsonDocument.Parse(await discoverViaFetchRes.Content.ReadAsStringAsync());
            Assert.True(fetchDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(1, fetchDoc.RootElement.GetProperty("discoveredReports").GetInt32());

            // 3. Once SourceFolderPath is set, empty POST /fetch succeeds with 202 Accepted
            var refetchRes = await client.PostAsync($"/api/migration/runs/{lfRunId}/fetch", null);
            Assert.Equal(HttpStatusCode.Accepted, refetchRes.StatusCode);

            // 4. SSRS run with empty POST /fetch (no Content-Type) does not fail with 415
            var ssrsRes = await client.PostAsJsonAsync("/api/migration/runs", new
            {
                name = "SSRS Fetch Test",
                sourceUrl = "http://ssrs.local/ReportServer",
                forceNew = true,
                sourceKind = "SsrsRest"
            });
            Assert.Equal(HttpStatusCode.OK, ssrsRes.StatusCode);
            var ssrsRunId = JsonDocument.Parse(await ssrsRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
            var ssrsFetchRes = await client.PostAsync($"/api/migration/runs/{ssrsRunId}/fetch", null);
            Assert.Equal(HttpStatusCode.Accepted, ssrsFetchRes.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LocalFolder_UploadAndBrowse_EnforceGuardsAndStageReports()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "bm_lf_browse_" + Guid.NewGuid().ToString("N"));
        var subDir = Path.Combine(tempRoot, "Finance");
        Directory.CreateDirectory(subDir);

        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

            // 1. Browse valid folder & reject UNC / traversal paths
            var okBrowse = await client.GetAsync($"/api/migration/local-folder/browse?path={Uri.EscapeDataString(tempRoot)}");
            Assert.Equal(HttpStatusCode.OK, okBrowse.StatusCode);
            using var browseDoc = JsonDocument.Parse(await okBrowse.Content.ReadAsStringAsync());
            Assert.Contains(browseDoc.RootElement.GetProperty("directories").EnumerateArray(),
                d => d.GetProperty("name").GetString() == "Finance");

            var uncBrowse = await client.GetAsync("/api/migration/local-folder/browse?path=" + Uri.EscapeDataString(@"\\fileserver\share"));
            Assert.Equal(HttpStatusCode.Forbidden, uncBrowse.StatusCode);

            var traversalBrowse = await client.GetAsync("/api/migration/local-folder/browse?path=" + Uri.EscapeDataString(@"C:\foo\..\bar"));
            Assert.Equal(HttpStatusCode.BadRequest, traversalBrowse.StatusCode);

            // 2. Upload folder selection (.rdl + relative path) -> stages cleanly into LocalRdlFolder run
            var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
            {
                name = "Local Upload Test",
                sourceUrl = "",
                forceNew = true,
                sourceKind = "LocalRdlFolder"
            });
            Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
            var runId = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

            using var form = new MultipartFormDataContent();
            var rdlBytes = System.Text.Encoding.UTF8.GetBytes("""
                <?xml version="1.0" encoding="utf-8"?>
                <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <Body><Height>2in</Height></Body>
                  <Width>6in</Width>
                </Report>
                """);
            form.Add(new ByteArrayContent(rdlBytes), "files", "MonthlySales.rdl");
            form.Add(new StringContent("Finance/MonthlySales.rdl"), "relativePaths");
            form.Add(new StringContent("FinanceExport"), "sourceLabel");

            var upRes = await client.PostAsync($"/api/migration/runs/{runId}/local-folder/upload", form);
            Assert.Equal(HttpStatusCode.OK, upRes.StatusCode);
            using var upDoc = JsonDocument.Parse(await upRes.Content.ReadAsStringAsync());
            Assert.True(upDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(1, upDoc.RootElement.GetProperty("discoveredReports").GetInt32());

            var repRes = await client.GetAsync($"/api/migration/runs/{runId}/reports");
            Assert.Equal(HttpStatusCode.OK, repRes.StatusCode);
            Assert.Contains("/Finance/MonthlySales", await repRes.Content.ReadAsStringAsync());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
