using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// Converting below "full" evidence is only honest if the reports that were not proved can be proved
/// afterwards, and if the default selection does not quietly trust the first pass. Every report whose
/// first pass left a question open has to be in it, and so does a sample of the clean ones — without the
/// control, "clean in pass A" is an assertion rather than a measurement.
/// </summary>
public class CrystalProofSelectionTests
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

    private static async Task<Guid> CreateRunAsync(HttpClient client)
    {
        var res = await client.SendAsync(Post("/api/migration/runs", new
        {
            name = "Crystal proving test",
            sourceUrl = "http://ssrs.local/ReportServer"
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SeedReportAsync(
        IMigrationStore store,
        Guid runId,
        string name,
        Action<ReportRecord> shape)
    {
        var id = Guid.NewGuid();
        await store.AddCatalogItemsAsync(
        [
            new CatalogItem { Id = id, RunId = runId, Name = name, SourcePath = "/" + name, ItemType = ItemType.Report }
        ]);

        var record = new ReportRecord
        {
            CatalogItemId = id,
            ConversionOutcome = "Converted",
            ConversionRate = 100,
            ExpressionRate = 100,
            DesignRate = 100
        };
        shape(record);
        await store.AddReportRecordAsync(record);
        return id;
    }

    [Fact]
    public async Task TheDefaultSelectionNamesEveryReportThatLeftAQuestionOpen()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        Guid unmapped, noEquivalent, expressions, design, clean;
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            unmapped = await SeedReportAsync(store, runId, "Unmapped", r => r.FidelityUnmapped = 2);
            noEquivalent = await SeedReportAsync(store, runId, "NoEquivalent", r => r.FidelityNoEquivalent = 1);
            expressions = await SeedReportAsync(store, runId, "Expressions", r => r.ExpressionRate = 94.6);
            design = await SeedReportAsync(store, runId, "Design", r => r.DesignRate = 81.2);
            clean = await SeedReportAsync(store, runId, "Clean", _ => { });
        }

        var res = await client.GetAsync($"/api/migration/runs/{runId}/crystal/proof-selection");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal(5, root.GetProperty("convertedCount").GetInt32());
        Assert.Equal(4, root.GetProperty("flaggedCount").GetInt32());

        var ids = root.GetProperty("reportIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        Assert.Contains(unmapped, ids);
        Assert.Contains(noEquivalent, ids);
        Assert.Contains(expressions, ids);
        Assert.Contains(design, ids);

        // The lone clean report is the whole clean population, so the 5% control rounds up to it.
        Assert.Equal(1, root.GetProperty("controlCount").GetInt32());
        Assert.Contains(clean, ids);

        // Each row says why it is there, so the operator is not asked to trust an opaque list.
        foreach (var report in root.GetProperty("reports").EnumerateArray())
        {
            Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("reason").GetString()));
        }
        var control = root.GetProperty("reports").EnumerateArray()
            .Single(r => r.GetProperty("control").GetBoolean());
        Assert.Equal(clean, control.GetProperty("reportId").GetGuid());
    }

    [Fact]
    public async Task TheSelectionIsStableSoReloadingDoesNotReshuffleIt()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            for (int i = 0; i < 40; i++)
            {
                await SeedReportAsync(store, runId, "Clean" + i, _ => { });
            }
        }

        async Task<List<Guid>> SelectionAsync()
        {
            var res = await client.GetAsync($"/api/migration/runs/{runId}/crystal/proof-selection");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("reportIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        }

        var first = await SelectionAsync();
        var second = await SelectionAsync();

        Assert.Equal(2, first.Count);   // 5% of 40
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task AReportThatNeverConvertedIsNotOfferedForProving()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            await SeedReportAsync(store, runId, "NotConverted", r =>
            {
                r.ConversionOutcome = null;
                r.ConversionRate = null;
                r.ExpressionRate = null;
                r.DesignRate = null;
                r.FidelityUnmapped = 9;
            });
        }

        var res = await client.GetAsync($"/api/migration/runs/{runId}/crystal/proof-selection");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("convertedCount").GetInt32());
        Assert.Empty(doc.RootElement.GetProperty("reportIds").EnumerateArray());
    }

    [Fact]
    public async Task AnUnknownRunIsNotFound()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.GetAsync($"/api/migration/runs/{Guid.NewGuid()}/crystal/proof-selection");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
