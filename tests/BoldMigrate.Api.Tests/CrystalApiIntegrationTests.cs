using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Workers.Protocol;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenMcdf;
using Xunit;

namespace BoldMigrate.Api.Tests;

public class CrystalApiIntegrationTests
{
    private static byte[] CreateValidOleBytes(string streamPayload = "CrystalApiSample")
    {
        using var root = RootStorage.CreateInMemory();
        using (var stream = root.CreateStream("ReportContent"))
        {
            var payload = Encoding.UTF8.GetBytes(streamPayload);
            stream.Write(payload, 0, payload.Length);
        }
        root.Flush();

        using var ms = new MemoryStream();
        root.BaseStream.Position = 0;
        root.BaseStream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string ReadDatabaseBytesAsText(string dbPath)
    {
        using var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.Latin1);
        return sr.ReadToEnd();
    }

    [Fact]
    public async Task SourcesEndpoints_ListAllFiveKinds_AndRunPreflightWithFolderValidation()
    {
        using var baseFactory = new BoldMigrateApiFactory();
        var allowedDir = Path.Combine(baseFactory.TempRoot, "crystal_src");
        Directory.CreateDirectory(allowedDir);

        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("BoldMigrate:AllowedLocalFolderRoots:0", baseFactory.TempRoot);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var listRes = await client.GetAsync("/api/sources");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        using var listDoc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync());
        var kinds = listDoc.RootElement.GetProperty("sources")
            .EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString())
            .ToList();

        Assert.Contains("SsrsRest", kinds);
        Assert.Contains("SsrsSoap", kinds);
        Assert.Contains("LocalRdlFolder", kinds);
        Assert.Contains("CrystalFolder", kinds);
        Assert.Contains("CrystalUpload", kinds);

        // Preflight GET with unknown sourceKind returns 400
        var badKindRes = await client.GetAsync("/api/sources/preflight?sourceKind=BogusKind");
        Assert.Equal(HttpStatusCode.BadRequest, badKindRes.StatusCode);

        // Preflight POST with traversal path flags folder probe as Fail
        var travRes = await client.PostAsJsonAsync("/api/sources/preflight", new
        {
            sourceKind = "CrystalFolder",
            folderPath = Path.Combine(baseFactory.TempRoot, "..", "escape")
        });
        Assert.Equal(HttpStatusCode.OK, travRes.StatusCode);
        using var travDoc = JsonDocument.Parse(await travRes.Content.ReadAsStringAsync());
        var travFolderProbe = travDoc.RootElement.GetProperty("probes").EnumerateArray()
            .First(p => p.GetProperty("id").GetString() == "folder");
        Assert.Equal("Fail", travFolderProbe.GetProperty("status").GetString());

        // Preflight POST with valid folder marks folder probe Pass
        var okRes = await client.PostAsJsonAsync("/api/sources/preflight", new
        {
            sourceKind = "CrystalFolder",
            folderPath = allowedDir
        });
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        using var okDoc = JsonDocument.Parse(await okRes.Content.ReadAsStringAsync());
        var okFolderProbe = okDoc.RootElement.GetProperty("probes").EnumerateArray()
            .First(p => p.GetProperty("id").GetString() == "folder");
        Assert.Equal("Pass", okFolderProbe.GetProperty("status").GetString());
    }

    [Fact]
    public async Task CrystalCredentialsEndpoints_EnforceCsrf_StoreInVault_AndNeverLeakSecrets()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "Crystal Secrets Run",
            sourceKind = "CrystalUpload",
            forceNew = true
        });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        const string licenseSecret = "BOLD-LIC-SECRET-9999";
        const string dbPasswordSecret = "DbSuperSecret!42";
        const string aiSecret = "sk-ant-secret-token-777";

        // Cross-site browser POST without CSRF header is blocked
        using (var csrfBlockedReq = new HttpRequestMessage(HttpMethod.Post, $"/api/migration/runs/{runId}/crystal/credentials")
        {
            Content = JsonContent.Create(new { licenseKey = licenseSecret })
        })
        {
            csrfBlockedReq.Headers.Add("Origin", "https://attacker.example");
            csrfBlockedReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            var csrfBlocked = await client.SendAsync(csrfBlockedReq);
            Assert.Equal(HttpStatusCode.Forbidden, csrfBlocked.StatusCode);
        }

        // Malformed databaseLogonsJson (object instead of array) returns 400
        var badLogons = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/crystal/credentials", new
        {
            databaseLogonsJson = """{"server":"sql"}"""
        });
        Assert.Equal(HttpStatusCode.BadRequest, badLogons.StatusCode);

        // Save Crystal secrets with valid CSRF token
        var csrfToken = "crystal-csrf-token";
        using var saveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/migration/runs/{runId}/crystal/credentials")
        {
            Content = JsonContent.Create(new
            {
                licenseKey = licenseSecret,
                isOfflineKey = true,
                databaseLogonsJson = $"[{{\"server\":\"sql\",\"password\":\"{dbPasswordSecret}\"}}]",
                anthropicApiKey = aiSecret
            })
        };
        saveReq.Headers.Add("Cookie", $"bm_csrf={csrfToken}");
        saveReq.Headers.Add("X-BoldMigrate-Csrf", csrfToken);
        var saveRes = await client.SendAsync(saveReq);
        Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);

        var saveJson = await saveRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(licenseSecret, saveJson, StringComparison.Ordinal);
        Assert.DoesNotContain(dbPasswordSecret, saveJson, StringComparison.Ordinal);
        Assert.DoesNotContain(aiSecret, saveJson, StringComparison.Ordinal);

        using var statusDoc = JsonDocument.Parse(saveJson);
        Assert.True(statusDoc.RootElement.GetProperty("hasLicenseKey").GetBoolean());
        Assert.True(statusDoc.RootElement.GetProperty("isOfflineKey").GetBoolean());
        Assert.True(statusDoc.RootElement.GetProperty("hasDatabaseLogons").GetBoolean());
        Assert.True(statusDoc.RootElement.GetProperty("hasAnthropicKey").GetBoolean());
        Assert.Equal("vault", statusDoc.RootElement.GetProperty("licenseSource").GetString());

        // GET status also contains boolean indicators only
        var statusRes = await client.GetAsync($"/api/migration/runs/{runId}/crystal/credentials/status");
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        var statusText = await statusRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(licenseSecret, statusText, StringComparison.Ordinal);
        Assert.DoesNotContain(dbPasswordSecret, statusText, StringComparison.Ordinal);
        Assert.DoesNotContain(aiSecret, statusText, StringComparison.Ordinal);

        // Neither SQLite DB nor logs contain plaintext secrets
        var dbPath = Path.Combine(factory.TempRoot, "data", "test.db");
        var dbText = ReadDatabaseBytesAsText(dbPath);
        Assert.DoesNotContain(licenseSecret, dbText, StringComparison.Ordinal);
        Assert.DoesNotContain(dbPasswordSecret, dbText, StringComparison.Ordinal);
        Assert.DoesNotContain(aiSecret, dbText, StringComparison.Ordinal);

        var logRes = await client.GetAsync($"/api/migration/runs/{runId}/log");
        var logText = await logRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(licenseSecret, logText, StringComparison.Ordinal);
        Assert.DoesNotContain(dbPasswordSecret, logText, StringComparison.Ordinal);
        Assert.DoesNotContain(aiSecret, logText, StringComparison.Ordinal);

        // Clearing database logons and Anthropic key updates vault flags cleanly
        using var clearReq = new HttpRequestMessage(HttpMethod.Post, $"/api/migration/runs/{runId}/crystal/credentials")
        {
            Content = JsonContent.Create(new
            {
                clearAnthropicKey = true,
                clearDatabaseLogons = true
            })
        };
        clearReq.Headers.Add("Cookie", $"bm_csrf={csrfToken}");
        clearReq.Headers.Add("X-BoldMigrate-Csrf", csrfToken);
        var clearRes = await client.SendAsync(clearReq);
        Assert.Equal(HttpStatusCode.OK, clearRes.StatusCode);
        using var clearDoc = JsonDocument.Parse(await clearRes.Content.ReadAsStringAsync());
        Assert.True(clearDoc.RootElement.GetProperty("hasLicenseKey").GetBoolean());
        Assert.False(clearDoc.RootElement.GetProperty("hasDatabaseLogons").GetBoolean());
        Assert.False(clearDoc.RootElement.GetProperty("hasAnthropicKey").GetBoolean());
    }

    [Fact]
    public async Task CrystalFolderDiscoveryAndUploadEndpoints_ValidateOleAndTraversalGuards()
    {
        using var baseFactory = new BoldMigrateApiFactory();
        var srcDir = Path.Combine(baseFactory.TempRoot, "crystal_src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllBytesAsync(Path.Combine(srcDir, "ValidFolderReport.rpt"), CreateValidOleBytes("Folder"));
        await File.WriteAllTextAsync(Path.Combine(srcDir, "BadFolderReport.rpt"), "not-ole");

        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("BoldMigrate:AllowedLocalFolderRoots:0", baseFactory.TempRoot);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 1. Create CrystalFolder run & reject traversal path
        var folderRunRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "Crystal Folder",
            sourceKind = "CrystalFolder",
            forceNew = true
        });
        Assert.Equal(HttpStatusCode.OK, folderRunRes.StatusCode);
        var folderRunId = JsonDocument.Parse(await folderRunRes.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        var badFolderRes = await client.PostAsJsonAsync($"/api/migration/runs/{folderRunId}/crystal/discover-folder", new
        {
            folderPath = Path.Combine(baseFactory.TempRoot, "..", "outside"),
            recursive = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, badFolderRes.StatusCode);

        // Valid folder discovery succeeds and tracks SRC-010 invalid file
        var goodFolderRes = await client.PostAsJsonAsync($"/api/migration/runs/{folderRunId}/crystal/discover-folder", new
        {
            folderPath = srcDir,
            recursive = true
        });
        Assert.Equal(HttpStatusCode.OK, goodFolderRes.StatusCode);
        using var discDoc = JsonDocument.Parse(await goodFolderRes.Content.ReadAsStringAsync());
        Assert.Equal(2, discDoc.RootElement.GetProperty("discoveredCount").GetInt32());
        Assert.Equal(1, discDoc.RootElement.GetProperty("validRptCount").GetInt32());
        Assert.Single(discDoc.RootElement.GetProperty("invalidFiles").EnumerateArray());

        // 2. Create CrystalUpload run & verify upload validation
        var uploadRunRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "Crystal Upload",
            sourceKind = "CrystalUpload",
            forceNew = true
        });
        var uploadRunId = JsonDocument.Parse(await uploadRunRes.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using (var invalidForm = new MultipartFormDataContent())
        {
            var exeContent = new ByteArrayContent(CreateValidOleBytes("Exe"));
            exeContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            invalidForm.Add(exeContent, "files", "malware.exe");

            var travContent = new ByteArrayContent(CreateValidOleBytes("Trav"));
            invalidForm.Add(travContent, "files", "../escape.rpt");

            var fakeOleContent = new ByteArrayContent(Encoding.UTF8.GetBytes("PlainTextNotOle"));
            invalidForm.Add(fakeOleContent, "files", "fake.rpt");

            var rejectedRes = await client.PostAsync($"/api/migration/runs/{uploadRunId}/crystal/upload", invalidForm);
            Assert.Equal(HttpStatusCode.BadRequest, rejectedRes.StatusCode);
            using var rejDoc = JsonDocument.Parse(await rejectedRes.Content.ReadAsStringAsync());
            Assert.Equal(0, rejDoc.RootElement.GetProperty("uploadedCount").GetInt32());
            Assert.Equal(3, rejDoc.RootElement.GetProperty("rejectedFiles").GetArrayLength());
            Assert.False(string.IsNullOrWhiteSpace(rejDoc.RootElement.GetProperty("message").GetString()));
        }

        using (var validForm = new MultipartFormDataContent())
        {
            var rptContent = new ByteArrayContent(CreateValidOleBytes("Uploaded"));
            rptContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            validForm.Add(rptContent, "files", "Finance/Quarterly.rpt");

            var okRes = await client.PostAsync($"/api/migration/runs/{uploadRunId}/crystal/upload", validForm);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            using var okDoc = JsonDocument.Parse(await okRes.Content.ReadAsStringAsync());
            Assert.Equal(1, okDoc.RootElement.GetProperty("uploadedCount").GetInt32());
        }
    }

    [Fact]
    public async Task CrystalConversion_Artifacts_Fidelity_Exports_Reclassify_And_SupportBundle_WorkEndToEnd()
    {
        var fakeWorker = new ApiFakeCrystalWorkerClient();

        using var baseFactory = new BoldMigrateApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("BoldMigrate:AllowedLocalFolderRoots:0", baseFactory.TempRoot);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICrystalWorkerClient>();
                services.AddSingleton<ICrystalWorkerClient>(fakeWorker);
                services.RemoveAll<ICrystalPreflightService>();
                services.AddSingleton<ICrystalPreflightService>(new ApiStubPreflightService());
            });
        });

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 1. Create CrystalUpload run & upload 1 valid .rpt
        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "Crystal API E2E",
            sourceKind = "CrystalUpload",
            forceNew = true
        });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);
        var runId = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using (var form = new MultipartFormDataContent())
        {
            var rptBytes = new ByteArrayContent(CreateValidOleBytes("SalesSummary"));
            form.Add(rptBytes, "files", "Sales/SalesSummary.rpt");
            var upRes = await client.PostAsync($"/api/migration/runs/{runId}/crystal/upload", form);
            Assert.Equal(HttpStatusCode.OK, upRes.StatusCode);
        }

        // 2. Trigger conversion & poll until Analysed (including markerStyle + repairExpressions contract fields)
        var convRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/crystal/convert", new
        {
            designerMode = "local",
            keepEvidence = true,
            markerStyle = "annotation",
            repairExpressions = true
        });
        Assert.Equal(HttpStatusCode.Accepted, convRes.StatusCode);

        JsonDocument? pollDoc = null;
        for (var i = 0; i < 60; i++)
        {
            var pRes = await client.GetAsync($"/api/migration/runs/{runId}/poll");
            Assert.Equal(HttpStatusCode.OK, pRes.StatusCode);
            pollDoc = JsonDocument.Parse(await pRes.Content.ReadAsStringAsync());
            if (pollDoc.RootElement.GetProperty("status").GetString() == "Analysed")
                break;
            await Task.Delay(50);
        }
        Assert.NotNull(pollDoc);
        Assert.Equal("Analysed", pollDoc!.RootElement.GetProperty("status").GetString());
        Assert.Equal("CrystalUpload", pollDoc.RootElement.GetProperty("sourceKind").GetString());
        Assert.True(pollDoc.RootElement.GetProperty("reportsConverted").GetInt32() >= 1);
        Assert.NotNull(fakeWorker.LastRequest);
        Assert.Equal("Annotation", fakeWorker.LastRequest!.Options.MarkerStyle);
        Assert.True(fakeWorker.LastRequest.Options.RepairExpressions);
        pollDoc.Dispose();

        // 3. Reports endpoint includes Crystal fields
        var reportsRes = await client.GetAsync($"/api/migration/runs/{runId}/reports");
        Assert.Equal(HttpStatusCode.OK, reportsRes.StatusCode);
        using var reportsDoc = JsonDocument.Parse(await reportsRes.Content.ReadAsStringAsync());
        var primaryReport = reportsDoc.RootElement.EnumerateArray()
            .First(r => r.GetProperty("name").GetString() == "SalesSummary");
        var reportId = primaryReport.GetProperty("id").GetGuid();
        Assert.Equal("Rpt", primaryReport.GetProperty("sourceFormat").GetString());
        Assert.Equal("NEEDS REVIEW", primaryReport.GetProperty("conversionVerdict").GetString());

        // 4. Run-level & report-level fidelity endpoints
        var runFidRes = await client.GetAsync($"/api/migration/runs/{runId}/fidelity");
        Assert.Equal(HttpStatusCode.OK, runFidRes.StatusCode);
        using var runFidDoc = JsonDocument.Parse(await runFidRes.Content.ReadAsStringAsync());
        Assert.Equal(1, runFidDoc.RootElement.GetProperty("totals").GetProperty("mapped").GetInt32());
        Assert.Equal(1, runFidDoc.RootElement.GetProperty("totals").GetProperty("noEquivalent").GetInt32());

        var repFidRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/fidelity");
        Assert.Equal(HttpStatusCode.OK, repFidRes.StatusCode);
        using var repFidDoc = JsonDocument.Parse(await repFidRes.Content.ReadAsStringAsync());
        Assert.Equal(2, repFidDoc.RootElement.GetProperty("findings").GetArrayLength());

        // 5. Crystal artifacts list + parsed CSV tables + artifact download + traversal guard
        var artsRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/crystal-artifacts");
        Assert.Equal(HttpStatusCode.OK, artsRes.StatusCode);
        using var artsDoc = JsonDocument.Parse(await artsRes.Content.ReadAsStringAsync());
        Assert.True(artsDoc.RootElement.GetProperty("artifacts").GetArrayLength() >= 4);
        Assert.Equal("Pass", artsDoc.RootElement.GetProperty("designChecks")[0].GetProperty("Result").GetString());
        Assert.Equal("=Fields!Rev.Value", artsDoc.RootElement.GetProperty("expressions")[0].GetProperty("TargetExpression").GetString());

        var pngRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/crystal-artifacts/CrystalPreviewPng");
        Assert.Equal(HttpStatusCode.OK, pngRes.StatusCode);
        Assert.Equal("image/png", pngRes.Content.Headers.ContentType?.MediaType);

        var fileAliasRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/crystal-artifacts/preview.png");
        Assert.Equal(HttpStatusCode.OK, fileAliasRes.StatusCode);
        Assert.Equal("image/png", fileAliasRes.Content.Headers.ContentType?.MediaType);

        var badKindRes = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/crystal-artifacts/bad..kind");
        Assert.Equal(HttpStatusCode.BadRequest, badKindRes.StatusCode);

        // 6. Source screenshot fallback serves CrystalPreviewPng cleanly
        var sourcePngRes = await client.GetAsync($"/api/migration/runs/{runId}/screenshots/{reportId}/source.png");
        Assert.Equal(HttpStatusCode.OK, sourcePngRes.StatusCode);
        Assert.Equal("image/png", sourcePngRes.Content.Headers.ContentType?.MediaType);

        // 7. Validation-summary surfaces Crystal artifact URLs (including BoldDesignerPng)
        var valSumRes = await client.GetAsync($"/api/migration/runs/{runId}/validation-summary");
        Assert.Equal(HttpStatusCode.OK, valSumRes.StatusCode);
        using var valSumDoc = JsonDocument.Parse(await valSumRes.Content.ReadAsStringAsync());
        var card = valSumDoc.RootElement.GetProperty("reports").EnumerateArray()
            .First(c => c.GetProperty("reportId").GetGuid() == reportId);
        Assert.True(card.GetProperty("crystalArtifactsAvailable").GetBoolean());
        Assert.Contains("CrystalDesignPng", card.GetProperty("crystalDesignThumbUrl").GetString());
        Assert.Contains("CrystalPreviewPng", card.GetProperty("crystalPreviewThumbUrl").GetString());
        Assert.Contains("BoldDesignerPng", card.GetProperty("boldDesignerThumbUrl").GetString());

        // 7b. Sample-data viewer route accepts BoldReports Viewer PostReportAction cleanly for offline DB reports
        var sampleViewerRes = await client.PostAsJsonAsync(
            $"/api/preview/runs/{runId}/viewer-sample/PostReportAction",
            new Dictionary<string, object>
            {
                ["reportAction"] = "ReportLoad",
                ["reportPath"] = "/SalesSummary",
                ["viewerToken"] = "test-sample-token"
            });
        Assert.Equal(HttpStatusCode.OK, sampleViewerRes.StatusCode);

        // 8. Exports endpoints
        foreach (var exportName in new[] { "fidelity.csv", "summary.csv", "summary.html", "inventory.csv", "item-results.json", "converted-rdl.zip" })
        {
            var expRes = await client.GetAsync($"/api/migration/runs/{runId}/exports/{exportName}");
            Assert.Equal(HttpStatusCode.OK, expRes.StatusCode);
            var bytes = await expRes.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(bytes);
        }
        var missingExp = await client.GetAsync($"/api/migration/runs/{runId}/exports/nonexistent.csv");
        Assert.Equal(HttpStatusCode.NotFound, missingExp.StatusCode);

        // 9. Reclassify endpoint + 404 guards on missing run
        var reclassRes = await client.PostAsync($"/api/migration/runs/{runId}/reclassify", null);
        Assert.Equal(HttpStatusCode.OK, reclassRes.StatusCode);
        using var reclassDoc = JsonDocument.Parse(await reclassRes.Content.ReadAsStringAsync());
        Assert.True(reclassDoc.RootElement.GetProperty("reclassifiedCount").GetInt32() >= 1);

        var missingRunId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/migration/runs/{missingRunId}/reclassify", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/migration/runs/{missingRunId}/crystal/convert", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/migration/runs/{missingRunId}/exports/fidelity.csv")).StatusCode);

        // 10. Support bundle includes redacted fidelity-findings.json and crystal-preflight.json
        var bundleRes = await client.GetAsync($"/api/diagnostics/runs/{runId}/support-bundle");
        Assert.Equal(HttpStatusCode.OK, bundleRes.StatusCode);
        var bundleBytes = await bundleRes.Content.ReadAsByteArrayAsync();
        using var ms = new MemoryStream(bundleBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var fidEntry = zip.GetEntry("fidelity-findings.json");
        var pfEntry = zip.GetEntry("crystal-preflight.json");
        Assert.NotNull(fidEntry);
        Assert.NotNull(pfEntry);

        using var sr = new StreamReader(fidEntry!.Open());
        var fidJson = await sr.ReadToEndAsync();
        Assert.Contains("CrossTabObject", fidJson);
        Assert.DoesNotContain("WorkerSecret!", fidJson);
    }

    private sealed class ApiStubPreflightService : ICrystalPreflightService
    {
        public Task<CrystalPreflightReport> RunPreflightAsync(
            SourceKind sourceKind,
            string? folderPath = null,
            IReadOnlyList<string>? allowedLocalRoots = null,
            CancellationToken ct = default)
        {
            return Task.FromResult(new CrystalPreflightReport
            {
                Ready = true,
                IsWindows = true,
                CrystalRuntimeInstalled = true,
                CrystalRuntimeBitness = "x64",
                WorkerAvailable = true,
                BoldLicenseConfigured = true,
                BoldLicenseValid = true
            });
        }
    }

    private sealed class ApiFakeCrystalWorkerClient : ICrystalWorkerClient
    {
        public CrystalWorkerRequest? LastRequest { get; private set; }

        private static readonly byte[] MinimalPng =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
            0xDE, 0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41,
            0x54, 0x08, 0xD7, 0x63, 0xF8, 0xFF, 0xFF, 0x3F,
            0x00, 0x05, 0xFE, 0x02, 0xFE, 0xDC, 0xCC, 0x59,
            0xE7, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
            0x44, 0xAE, 0x42, 0x60, 0x82
        ];

        public async Task<CrystalWorkerExecutionResult> ConvertAsync(
            CrystalWorkerRequest request,
            string? preferredBitness = null,
            Func<CrystalWorkerEvent, Task>? onEvent = null,
            CancellationToken ct = default)
        {
            LastRequest = request;
            Directory.CreateDirectory(request.OutputRoot);
            Directory.CreateDirectory(Path.Combine(request.WorkRoot, "evidence"));

            var rdl = """
                <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <Body><Height>2in</Height></Body>
                  <Width>6in</Width>
                </Report>
                """;
            await File.WriteAllTextAsync(Path.Combine(request.OutputRoot, "SalesSummary.rdl"), rdl, ct);
            await File.WriteAllBytesAsync(Path.Combine(request.WorkRoot, "evidence", "design.png"), MinimalPng, ct);
            await File.WriteAllBytesAsync(Path.Combine(request.WorkRoot, "evidence", "preview.png"), MinimalPng, ct);
            await File.WriteAllTextAsync(Path.Combine(request.WorkRoot, "evidence", "design_checks.csv"),
                "Check,Result,Detail\nMargins,Pass,Exact match\n", ct);
            await File.WriteAllTextAsync(Path.Combine(request.WorkRoot, "evidence", "expressions.csv"),
                "Formula,TargetExpression,Status\n{@Rev},=Fields!Rev.Value,Translated\n", ct);

            var exec = new CrystalWorkerExecutionResult
            {
                Result = new CrystalWorkerResultDto
                {
                    Outcome = "ConvertedWithGaps",
                    Verdict = "NEEDS REVIEW",
                    ConversionRate = 91.2,
                    MappingRate = 92.0,
                    ExpressionRate = 90.0,
                    DesignRate = 95.0,
                    PreviewRate = 88.0,
                    Summary = "Converted with 1 gap; Password=WorkerSecret!",
                    Outputs = ["SalesSummary.rdl"]
                }
            };

            exec.Findings.Add(new CrystalWorkerFindingDto
            {
                Path = "Sections/Body",
                Construct = "FieldObject",
                Status = "Mapped",
                Detail = "Mapped field cleanly"
            });
            exec.Findings.Add(new CrystalWorkerFindingDto
            {
                Path = "Sections/Footer/Crosstab1",
                Construct = "CrossTabObject",
                Status = "NoEquivalent",
                Detail = "Review custom summary cell with Password=WorkerSecret!",
                ArticleUrl = "https://help.boldreports.com/tablix"
            });

            exec.Artifacts.Add(new CrystalWorkerArtifactDto { Kind = "CrystalDesignPng", RelativePath = "evidence/design.png", SizeBytes = MinimalPng.Length });
            exec.Artifacts.Add(new CrystalWorkerArtifactDto { Kind = "CrystalPreviewPng", RelativePath = "evidence/preview.png", SizeBytes = MinimalPng.Length });
            exec.Artifacts.Add(new CrystalWorkerArtifactDto { Kind = "BoldDesignerPng", RelativePath = "evidence/design.png", SizeBytes = MinimalPng.Length });
            exec.Artifacts.Add(new CrystalWorkerArtifactDto { Kind = "DesignChecksCsv", RelativePath = "evidence/design_checks.csv", SizeBytes = 40 });
            exec.Artifacts.Add(new CrystalWorkerArtifactDto { Kind = "ExpressionsCsv", RelativePath = "evidence/expressions.csv", SizeBytes = 55 });

            return exec;
        }
    }

    [Fact]
    public void StagedSampleDataBuilder_GeneratesTypedRows_And_PreservesDiskFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BoldMigrate_SampleDataTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var rdlPath = Path.Combine(tempDir, "Activ1.rdl");
            var originalXml = """
                <?xml version="1.0" encoding="utf-8"?>
                <Report xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner" xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <DataSources>
                    <DataSource Name="c__tcswin_artrans_mdb">
                      <ConnectionProperties>
                        <DataProvider>SQL</DataProvider>
                        <ConnectString>Data Source=c:\tcswin\artrans.mdb;Initial Catalog=</ConnectString>
                      </ConnectionProperties>
                    </DataSource>
                  </DataSources>
                  <DataSets>
                    <DataSet Name="Sales">
                      <Query>
                        <DataSourceName>c__tcswin_artrans_mdb</DataSourceName>
                        <CommandText>SELECT InvoiceNumber, InvoiceDate, GrossAmount FROM Sales</CommandText>
                      </Query>
                      <Fields>
                        <Field Name="InvoiceNumber"><DataField>InvoiceNumber</DataField><rd:TypeName>System.String</rd:TypeName></Field>
                        <Field Name="InvoiceDate"><DataField>InvoiceDate</DataField><rd:TypeName>System.DateTime</rd:TypeName></Field>
                        <Field Name="GrossAmount"><DataField>GrossAmount</DataField><rd:TypeName>System.Decimal</rd:TypeName></Field>
                      </Fields>
                      <Filters>
                        <Filter><FilterExpression>=Fields!InvoiceNumber.Value = Parameters!INV.Value</FilterExpression><Operator>Equal</Operator><FilterValues><FilterValue>true</FilterValue></FilterValues></Filter>
                      </Filters>
                    </DataSet>
                  </DataSets>
                  <ReportParameters>
                    <ReportParameter Name="INV"><DataType>String</DataType><Prompt>Invoice</Prompt></ReportParameter>
                  </ReportParameters>
                  <Body><Height>2in</Height></Body>
                  <Width>6in</Width>
                </Report>
                """;
            File.WriteAllText(rdlPath, originalXml);

            var runId = Guid.NewGuid();
            var catalog = new BoldMigrate.Engine.Preview.StagedCatalog(runId,
            [
                new CatalogItem
                {
                    Id = Guid.NewGuid(),
                    RunId = runId,
                    ItemType = ItemType.Report,
                    SourcePath = "/Activ1",
                    Name = "Activ1",
                    ParentPath = "/",
                    StagedFilePath = rdlPath
                }
            ]);

            var prepared = BoldMigrate.Api.Preview.StagedSampleDataBuilder.PrepareLocalPreview(catalog, "/Activ1");
            Assert.NotNull(prepared);
            using var stream = prepared!.RdlStream;

            var salesDs = Assert.Single(prepared.DataSources);
            Assert.Equal("Sales", salesDs.Name);
            var table = Assert.IsType<System.Data.DataTable>(salesDs.Value);
            Assert.Equal(5, table.Rows.Count);
            Assert.Equal(typeof(DateTime), table.Columns["InvoiceDate"]!.DataType);
            Assert.Equal(typeof(decimal), table.Columns["GrossAmount"]!.DataType);

            using var sr = new StreamReader(stream, leaveOpen: true);
            var inMemoryRdl = sr.ReadToEnd();
            Assert.DoesNotContain(@"c:\tcswin\artrans.mdb", inMemoryRdl, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<Filters>", inMemoryRdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<DefaultValue>", inMemoryRdl, StringComparison.OrdinalIgnoreCase);

            // Original staged RDL on disk must stay completely unmodified.
            Assert.Equal(originalXml, File.ReadAllText(rdlPath));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void StagedSampleDataBuilder_InfersDateTimeLookupTypes_And_InjectsDefaultValues_ForDataSetValidValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BoldMigrate_SampleParamTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var rdlPath = Path.Combine(tempDir, "AIRCUST.rdl");
            File.WriteAllText(rdlPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <Report xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner" xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <DataSources>
                    <DataSource Name="c__tcswin_artrans_mdb">
                      <ConnectionProperties>
                        <DataProvider>SQL</DataProvider>
                        <ConnectString>Data Source=c:\tcswin\artrans.mdb;Initial Catalog=</ConnectString>
                      </ConnectionProperties>
                    </DataSource>
                  </DataSources>
                  <DataSets>
                    <DataSet Name="DATE_FROM_Values">
                      <Query>
                        <DataSourceName>c__tcswin_artrans_mdb</DataSourceName>
                        <CommandText>SELECT DISTINCT InvoiceDate AS Value FROM Sales</CommandText>
                      </Query>
                      <Fields>
                        <Field Name="Value"><DataField>Value</DataField></Field>
                      </Fields>
                    </DataSet>
                  </DataSets>
                  <ReportParameters>
                    <ReportParameter Name="DATE_FROM">
                      <DataType>DateTime</DataType>
                      <Prompt>PERIOD START DATE?</Prompt>
                      <ValidValues>
                        <DataSetReference>
                          <DataSetName>DATE_FROM_Values</DataSetName>
                          <ValueField>Value</ValueField>
                          <LabelField>Value</LabelField>
                        </DataSetReference>
                      </ValidValues>
                    </ReportParameter>
                  </ReportParameters>
                  <Body><Height>2in</Height></Body>
                  <Width>6in</Width>
                </Report>
                """);

            var runId = Guid.NewGuid();
            var catalog = new BoldMigrate.Engine.Preview.StagedCatalog(runId,
            [
                new CatalogItem
                {
                    Id = Guid.NewGuid(),
                    RunId = runId,
                    ItemType = ItemType.Report,
                    SourcePath = "/AIRCUST",
                    Name = "AIRCUST",
                    ParentPath = "/",
                    StagedFilePath = rdlPath
                }
            ]);

            var prepared = BoldMigrate.Api.Preview.StagedSampleDataBuilder.PrepareLocalPreview(catalog, "/AIRCUST");
            Assert.NotNull(prepared);
            using var stream = prepared!.RdlStream;

            var lookupDs = Assert.Single(prepared.DataSources);
            var lookupTable = Assert.IsType<System.Data.DataTable>(lookupDs.Value);
            Assert.Equal(typeof(DateTime), lookupTable.Columns["Value"]!.DataType);

            using var sr = new StreamReader(stream, leaveOpen: true);
            var inMemoryRdl = sr.ReadToEnd();
            Assert.Contains("<DefaultValue>", inMemoryRdl, StringComparison.OrdinalIgnoreCase);
            // The default is the lookup dataset's first generated row. Sample dates are now fixed
            // rather than relative to today, so a preview — and a visual diff taken from one —
            // reproduces tomorrow exactly as it did today.
            Assert.Contains("2023-01-15", inMemoryRdl, StringComparison.Ordinal);
            Assert.DoesNotContain("<DataSetReference>", inMemoryRdl, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CrystalRun_CutoverGates_OmitSsrsShim_And_RdlEndpoint_DoesNotDuplicateTransformedXml()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();
        var createResp = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "SSRS Live Migration",
            sourceUrl = "",
            forceNew = true
        });
        createResp.EnsureSuccessStatusCode();
        using var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var runId = createDoc.RootElement.GetProperty("id").GetString()!;

        using var form = new MultipartFormDataContent();
        using var bytesContent = new ByteArrayContent(CreateValidOleBytes("SampleCrystal"));
        form.Add(bytesContent, "files", "SampleCrystal.rpt");
        var uploadResp = await client.PostAsync($"/api/migration/runs/{runId}/crystal/upload", form);
        uploadResp.EnsureSuccessStatusCode();

        // Uploading a Crystal report upgrades a generic run name away from "SSRS Live Migration"
        var activeResp = await client.GetAsync($"/api/migration/runs/{runId}");
        activeResp.EnsureSuccessStatusCode();
        using var runDoc = JsonDocument.Parse(await activeResp.Content.ReadAsStringAsync());
        Assert.Equal("Crystal Reports Migration", runDoc.RootElement.GetProperty("name").GetString());

        // Cutover gates on Crystal runs must not include the SSRS URL compatibility shim gate
        var gatesResp = await client.GetAsync($"/api/migration/runs/{runId}/cutover");
        gatesResp.EnsureSuccessStatusCode();
        var gatesJson = await gatesResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("URL compatibility shim", gatesJson, StringComparison.OrdinalIgnoreCase);

        // RDL diff endpoint must keep originalRdl empty for Crystal .rpt items instead of duplicating staged RDL
        var reportsResp = await client.GetAsync($"/api/migration/runs/{runId}/reports");
        reportsResp.EnsureSuccessStatusCode();
        using var reportsDoc = JsonDocument.Parse(await reportsResp.Content.ReadAsStringAsync());
        var reportId = reportsDoc.RootElement[0].GetProperty("id").GetString()!;

        var rdlResp = await client.GetAsync($"/api/migration/runs/{runId}/reports/{reportId}/rdl");
        rdlResp.EnsureSuccessStatusCode();
        using var rdlDoc = JsonDocument.Parse(await rdlResp.Content.ReadAsStringAsync());
        Assert.Equal(string.Empty, rdlDoc.RootElement.GetProperty("originalRdl").GetString());
    }
}
