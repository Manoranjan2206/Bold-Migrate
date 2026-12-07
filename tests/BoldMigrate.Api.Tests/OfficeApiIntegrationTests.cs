using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Workers.Protocol;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// End-to-end coverage for the Word / PowerPoint intake and conversion endpoints, driven through
/// the real HTTP pipeline with an in-process stand-in for the out-of-process converter workers.
/// </summary>
public class OfficeApiIntegrationTests
{
    private const string MinimalRdl =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
          <Body><Height>2in</Height><ReportItems /></Body>
          <Width>6in</Width>
        </Report>
        """;

    private static byte[] BuildOoxml(string partPrefix)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var ct = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open(), Encoding.UTF8))
            {
                ct.Write("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\" />");
            }
            using var part = new StreamWriter(zip.CreateEntry($"{partPrefix}/main.xml").Open(), Encoding.UTF8);
            part.Write("<root />");
        }
        return ms.ToArray();
    }

    private static ByteArrayContent OctetStream(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    private static async Task<Guid> CreateRunAsync(HttpClient client, string name, string sourceKind)
    {
        var res = await client.PostAsJsonAsync("/api/migration/runs", new { name, sourceKind, forceNew = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task SourcesEndpoint_AdvertisesWordAndPowerPointUploadKinds()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var res = await client.GetAsync("/api/sources");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var kinds = doc.RootElement.GetProperty("sources")
            .EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString())
            .ToList();

        Assert.Contains("WordUpload", kinds);
        Assert.Contains("PowerPointUpload", kinds);
    }

    [Fact]
    public async Task OfficeUpload_RejectsUnknownKindTraversalWrongExtensionAndNonOfficeBytes()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runId = await CreateRunAsync(client, "Word Upload Guards", "WordUpload");

        // An unknown or non-Office source kind is refused outright.
        using (var form = new MultipartFormDataContent())
        {
            form.Add(OctetStream(BuildOoxml("word")), "files", "A.docx");
            var res = await client.PostAsync($"/api/migration/runs/{runId}/office/upload?sourceKind=CrystalUpload", form);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // No files at all.
        using (var form = new MultipartFormDataContent())
        {
            var res = await client.PostAsync($"/api/migration/runs/{runId}/office/upload?sourceKind=WordUpload", form);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Traversal, wrong extension, and renamed non-Office bytes are each rejected.
        using (var form = new MultipartFormDataContent())
        {
            form.Add(OctetStream(BuildOoxml("word")), "files", "../escape.docx");
            form.Add(OctetStream(BuildOoxml("ppt")), "files", "Deck.pptx");
            form.Add(OctetStream(Encoding.UTF8.GetBytes("plain text")), "files", "Fake.docx");

            var res = await client.PostAsync($"/api/migration/runs/{runId}/office/upload?sourceKind=WordUpload", form);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            Assert.Equal(0, doc.RootElement.GetProperty("uploadedCount").GetInt32());
            Assert.Equal(3, doc.RootElement.GetProperty("rejectedFiles").GetArrayLength());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("message").GetString()));
        }

        // Nothing escaped the run's staging folder.
        Assert.False(File.Exists(Path.Combine(factory.TempRoot, "escape.docx")));
        Assert.False(File.Exists(Path.Combine(factory.TempRoot, "staging", "escape.docx")));
    }

    [Fact]
    public async Task OfficeUpload_OnMissingRun_Returns404()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        using var form = new MultipartFormDataContent();
        form.Add(OctetStream(BuildOoxml("word")), "files", "A.docx");

        var res = await client.PostAsync($"/api/migration/runs/{Guid.NewGuid()}/office/upload?sourceKind=WordUpload", form);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task OfficeConvert_OnANonOfficeRun_IsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runId = await CreateRunAsync(client, "Crystal Run", "CrystalUpload");

        var res = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/office/convert", new { });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var missing = await client.PostAsJsonAsync($"/api/migration/runs/{Guid.NewGuid()}/office/convert", new { });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task OfficeUpload_MutatingCall_RequiresCsrfHeaderForCrossSiteBrowserPost()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runId = await CreateRunAsync(client, "Word CSRF", "WordUpload");

        using var form = new MultipartFormDataContent();
        form.Add(OctetStream(BuildOoxml("word")), "files", "A.docx");

        using var req = new HttpRequestMessage(
            HttpMethod.Post, $"/api/migration/runs/{runId}/office/upload?sourceKind=WordUpload")
        {
            Content = form
        };
        req.Headers.Add("Origin", "https://attacker.example");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task OfficeUploadThenConvert_PopulatesLibraryFidelityLedgerAndExports()
    {
        var fakeWorker = new ApiFakeOfficeWorkerClient();

        using var baseFactory = new BoldMigrateApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IOfficeWorkerClient>();
                services.AddSingleton<IOfficeWorkerClient>(fakeWorker);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runId = await CreateRunAsync(client, "PowerPoint E2E", "PowerPointUpload");

        using (var form = new MultipartFormDataContent())
        {
            form.Add(OctetStream(BuildOoxml("ppt")), "files", "Marketing/CompanySales.pptx");
            form.Add(OctetStream(BuildOoxml("ppt")), "files", "Marketing/Roadmap.pptx");

            var res = await client.PostAsync($"/api/migration/runs/{runId}/office/upload?sourceKind=PowerPointUpload", form);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("uploadedCount").GetInt32());
            Assert.Equal("PowerPointUpload", doc.RootElement.GetProperty("sourceKind").GetString());
            Assert.Equal(0, doc.RootElement.GetProperty("rejectedFiles").GetArrayLength());
        }

        var convertRes = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/office/convert", new { });
        Assert.Equal(HttpStatusCode.Accepted, convertRes.StatusCode);

        // The conversion is queued in the background; wait for the run to reach Analysed.
        string? status = null;
        for (var i = 0; i < 80; i++)
        {
            await Task.Delay(150);
            var pollRes = await client.GetAsync($"/api/migration/runs/{runId}/poll");
            if (pollRes.StatusCode != HttpStatusCode.OK) continue;
            using var pollDoc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            status = pollDoc.RootElement.GetProperty("status").GetString();
            if (status is "Analysed") break;
        }
        Assert.Equal("Analysed", status);

        // Step 2 library shows both decks with their conversion verdict.
        var reportsRes = await client.GetAsync($"/api/migration/runs/{runId}/reports");
        Assert.Equal(HttpStatusCode.OK, reportsRes.StatusCode);
        using (var reportsDoc = JsonDocument.Parse(await reportsRes.Content.ReadAsStringAsync()))
        {
            var reports = reportsDoc.RootElement.EnumerateArray().ToList();
            Assert.Equal(2, reports.Count);
            Assert.All(reports, r => Assert.Equal("CONVERTED 100%", r.GetProperty("conversionVerdict").GetString()));
            Assert.All(reports, r => Assert.Equal("Analysed", r.GetProperty("status").GetString()));
            Assert.All(reports, r => Assert.Equal("Pptx", r.GetProperty("sourceFormat").GetString()));
            Assert.All(reports, r => Assert.Equal(1, r.GetProperty("fidelity").GetProperty("mapped").GetInt32()));
        }

        // The fidelity ledger the Step 2 UI reads is populated for Office runs.
        var fidelityRes = await client.GetAsync($"/api/migration/runs/{runId}/fidelity");
        Assert.Equal(HttpStatusCode.OK, fidelityRes.StatusCode);
        using (var fidDoc = JsonDocument.Parse(await fidelityRes.Content.ReadAsStringAsync()))
        {
            var constructs = fidDoc.RootElement.GetProperty("constructs").EnumerateArray().ToList();
            Assert.NotEmpty(constructs);
            Assert.Contains(constructs, c => c.GetProperty("construct").GetString() == "Slide");
        }

        // The shared conversion export package works for Office runs too.
        var summaryRes = await client.GetAsync($"/api/migration/runs/{runId}/exports/summary.html");
        Assert.Equal(HttpStatusCode.OK, summaryRes.StatusCode);
        var summaryHtml = await summaryRes.Content.ReadAsStringAsync();
        Assert.Contains("PowerPoint Migration Summary", summaryHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Crystal Migration Summary", summaryHtml, StringComparison.Ordinal);

        var csvRes = await client.GetAsync($"/api/migration/runs/{runId}/exports/fidelity.csv");
        Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
        Assert.Contains("Slide", await csvRes.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connect_WithBlankSourceUrl_ReturnsJsonBadRequestInsteadOfUnhandledException()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var runId = await CreateRunAsync(client, "Word Blank Url Check", "WordUpload");

        var res = await client.PostAsJsonAsync($"/api/migration/runs/{runId}/connect", new
        {
            sourceUrl = "",
            authMode = "Integrated"
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("message").GetString()));
    }

    /// <summary>In-process stand-in for BoldMigrate.Workers.Word.exe / BoldMigrate.Workers.Ppt.exe.</summary>
    private sealed class ApiFakeOfficeWorkerClient : IOfficeWorkerClient
    {
        public Task<OfficeWorkerExecutionResult> ConvertAsync(
            OfficeWorkerRequest request,
            SourceKind sourceKind,
            Func<OfficeWorkerEvent, Task>? onEvent = null,
            CancellationToken ct = default)
        {
            Directory.CreateDirectory(request.OutputRoot!);
            File.WriteAllText(Path.Combine(request.OutputRoot!, request.OutputFileName!), MinimalRdl);

            var exec = new OfficeWorkerExecutionResult
            {
                Result = new OfficeWorkerResultDto
                {
                    Outcome = "Converted",
                    Verdict = "CONVERTED 100%",
                    ConversionRate = 100,
                    MappingRate = 100,
                    Summary = "All constructs mapped.",
                    Outputs = [request.OutputFileName!]
                }
            };
            exec.Findings.Add(new OfficeWorkerFindingDto
            {
                Path = "/Slide 1",
                Construct = "Slide",
                Status = "Mapped",
                Detail = "Mapped to a report page."
            });
            return Task.FromResult(exec);
        }
    }
}
