using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The credential story had a hole exactly the size of the Crystal estate: the Discovered Data
/// Sources drawer listed standalone .rsds files only, so a connection written inside a report
/// definition could not be seen, let alone given an account, and travelled to Bold Reports pointing
/// at the source environment's server.
/// </summary>
public class EmbeddedDataSourceEndpointTests
{
    private const string Csrf = "test-csrf-token-value";
    private const string Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

    private static HttpRequestMessage Send(HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body != null) req.Content = JsonContent.Create(body);
        req.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        req.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        req.Headers.Add("Origin", "http://localhost");
        return req;
    }

    private static async Task<Guid> CreateRunAsync(HttpClient client)
    {
        var res = await client.SendAsync(Send(HttpMethod.Post, "/api/migration/runs", new
        {
            name = "Embedded data source test",
            sourceUrl = "http://ssrs.local/ReportServer"
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Stages one report whose RDL carries an inline connection, as a conversion would.</summary>
    private static async Task<(Guid ReportId, string Path)> SeedReportAsync(
        IMigrationStore store, Guid runId, string name, string connect, string directory)
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(directory, name + ".rdl");
        await File.WriteAllTextAsync(path,
            $"<Report xmlns=\"{Ns}\"><DataSources>" +
            $"<DataSource Name=\"CrystalDb\"><ConnectionProperties><DataProvider>SQL</DataProvider>" +
            $"<ConnectString>{connect}</ConnectString></ConnectionProperties></DataSource>" +
            "</DataSources></Report>", Encoding.UTF8);

        await store.AddCatalogItemsAsync(
        [
            new CatalogItem
            {
                Id = id,
                RunId = runId,
                Name = name,
                SourcePath = "/" + name,
                ItemType = ItemType.Report,
                StagedFilePath = path
            }
        ]);
        return (id, path);
    }

    [Fact]
    public async Task EmbeddedConnectionsAreListedWithTheirPasswordRemoved()
    {
        var directory = Directory.CreateTempSubdirectory("bm-embedded-list").FullName;
        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new() { HandleCookies = false });
            var runId = await CreateRunAsync(client);

            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
                await SeedReportAsync(store, runId, "Workflow",
                    "Data Source=sql-prod01;Initial Catalog=Sales;User ID=app;Password=hunter2", directory);
            }

            var res = await client.GetAsync($"/api/migration/runs/{runId}/embedded-datasources");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            var payload = await res.Content.ReadAsStringAsync();
            Assert.DoesNotContain("hunter2", payload);

            using var doc = JsonDocument.Parse(payload);
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            var row = doc.RootElement.GetProperty("items")[0];
            Assert.Equal("CrystalDb", row.GetProperty("dataSourceName").GetString());
            Assert.Equal("sql-prod01", row.GetProperty("server").GetString());
            Assert.Equal("Sales", row.GetProperty("database").GetString());
            Assert.False(row.GetProperty("hasCredentials").GetBoolean());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AnAccountSavedForAnEmbeddedConnectionGoesToTheVaultAndIsReportedBack()
    {
        var directory = Directory.CreateTempSubdirectory("bm-embedded-cred").FullName;
        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new() { HandleCookies = false });
            var runId = await CreateRunAsync(client);

            Guid reportId;
            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
                (reportId, _) = await SeedReportAsync(store, runId, "Workflow",
                    "Data Source=sql-prod01;Initial Catalog=Sales", directory);
            }

            var save = await client.SendAsync(Send(HttpMethod.Put,
                $"/api/migration/runs/{runId}/reports/{reportId}/embedded-datasources/credentials",
                new { dataSourceName = "CrystalDb", userName = "app", password = "hunter2", credentialRetrieval = "Store" }));
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);

            // The vault is the only place the password lives: never SQLite, never settings.json.
            var stored = factory.Services.GetRequiredService<ICredentialStore>()
                .GetDataSourceCredential(EmbeddedDataSourceScanner.CredentialKey(reportId, "CrystalDb"));
            Assert.NotNull(stored);
            Assert.Equal("app", stored!.UserName);
            Assert.Equal("hunter2", stored.Password);

            var listed = await client.GetAsync($"/api/migration/runs/{runId}/embedded-datasources");
            using var doc = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
            var row = doc.RootElement.GetProperty("items")[0];
            Assert.True(row.GetProperty("hasCredentials").GetBoolean());
            Assert.Equal("Store", row.GetProperty("credentialRetrieval").GetString());
            Assert.Equal("app", row.GetProperty("userName").GetString());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ADryRunShowsWhatWouldChangeAndLeavesTheStagedReportAlone()
    {
        var directory = Directory.CreateTempSubdirectory("bm-embedded-dry").FullName;
        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new() { HandleCookies = false });
            var runId = await CreateRunAsync(client);

            string path;
            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
                (_, path) = await SeedReportAsync(store, runId, "Workflow",
                    "Data Source=sql-prod01;Initial Catalog=Sales", directory);
            }

            var before = await File.ReadAllTextAsync(path);

            var res = await client.SendAsync(Send(HttpMethod.Post,
                $"/api/migration/runs/{runId}/embedded-datasources/remap",
                new { findServer = "sql-prod01", replaceServer = "sql-uat01", dryRun = true }));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("updatedCount").GetInt32());
            var change = doc.RootElement.GetProperty("items")[0].GetProperty("changes")[0];
            Assert.Contains("sql-uat01", change.GetProperty("after").GetString());

            Assert.Equal(before, await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ApplyingTheRemapRewritesTheStagedDefinition()
    {
        var directory = Directory.CreateTempSubdirectory("bm-embedded-apply").FullName;
        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new() { HandleCookies = false });
            var runId = await CreateRunAsync(client);

            string path;
            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
                (_, path) = await SeedReportAsync(store, runId, "Workflow",
                    "Data Source=sql-prod01;Initial Catalog=Sales", directory);
            }

            var res = await client.SendAsync(Send(HttpMethod.Post,
                $"/api/migration/runs/{runId}/embedded-datasources/remap",
                new { findServer = "sql-prod01", replaceServer = "sql-uat01", dryRun = false }));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            var after = await File.ReadAllTextAsync(path);
            Assert.Contains("sql-uat01", after);
            Assert.DoesNotContain("sql-prod01", after);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SampleDataCanBeDownloadedAsJsonAndAsCsv()
    {
        var directory = Directory.CreateTempSubdirectory("bm-sample-export").FullName;
        try
        {
            using var factory = new BoldMigrateApiFactory();
            using var client = factory.CreateClient(new() { HandleCookies = false });
            var runId = await CreateRunAsync(client);

            Guid reportId;
            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
                reportId = await SeedReportWithDataSetAsync(store, runId, "Workflow", directory);
            }

            var json = await client.GetAsync(
                $"/api/migration/runs/{runId}/reports/{reportId}/sample-data.json?rows=3");
            Assert.Equal(HttpStatusCode.OK, json.StatusCode);

            using var doc = JsonDocument.Parse(await json.Content.ReadAsStringAsync());
            var rows = doc.RootElement.GetProperty("Customers");
            Assert.Equal(3, rows.GetArrayLength());
            // Name-aware, so a report laid out for names is actually tested against names.
            Assert.Equal("James Smith", rows[0].GetProperty("CustomerName").GetString());

            var csv = await client.GetAsync(
                $"/api/migration/runs/{runId}/reports/{reportId}/sample-data.csv?rows=2");
            Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
            var text = await csv.Content.ReadAsStringAsync();
            Assert.Contains("# dataset: Customers", text);
            Assert.Contains("CustomerName", text);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AnUnknownSampleDataFormatIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        var res = await client.GetAsync(
            $"/api/migration/runs/{runId}/reports/{Guid.NewGuid()}/sample-data.xlsx");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    /// <summary>Stages a report with one dataset, as the sample-data generator expects to find it.</summary>
    private static async Task<Guid> SeedReportWithDataSetAsync(
        IMigrationStore store, Guid runId, string name, string directory)
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(directory, name + ".rdl");
        await File.WriteAllTextAsync(path,
            $"<Report xmlns=\"{Ns}\"><DataSources>" +
            "<DataSource Name=\"Db\"><ConnectionProperties><DataProvider>SQL</DataProvider>" +
            "<ConnectString>Server=sql01;Database=Sales</ConnectString></ConnectionProperties></DataSource>" +
            "</DataSources><DataSets><DataSet Name=\"Customers\">" +
            "<Query><DataSourceName>Db</DataSourceName><CommandText>SELECT 1</CommandText></Query>" +
            "<Fields>" +
            "<Field Name=\"CustomerName\"><DataField>CustomerName</DataField></Field>" +
            "<Field Name=\"Amount\"><DataField>Amount</DataField></Field>" +
            "</Fields></DataSet></DataSets></Report>", Encoding.UTF8);

        await store.AddCatalogItemsAsync(
        [
            new CatalogItem
            {
                Id = id,
                RunId = runId,
                Name = name,
                SourcePath = "/" + name,
                ParentPath = "/",
                ItemType = ItemType.Report,
                StagedFilePath = path
            }
        ]);
        return id;
    }

    [Fact]
    public async Task ACrossSiteRemapWithoutTheCsrfHeaderIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        // These endpoints rewrite staged report definitions and store database passwords, so they
        // have to sit behind the same guard as every other mutating call.
        using var crossSite = new HttpRequestMessage(
            HttpMethod.Post, $"/api/migration/runs/{runId}/embedded-datasources/remap")
        {
            Content = JsonContent.Create(new { findServer = "a", replaceServer = "b", dryRun = true })
        };
        crossSite.Headers.Add("Origin", "https://evil.example");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);
    }

    [Fact]
    public async Task ACrossSiteCredentialSaveWithoutTheCsrfHeaderIsRefused()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });
        var runId = await CreateRunAsync(client);

        using var crossSite = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/migration/runs/{runId}/reports/{Guid.NewGuid()}/embedded-datasources/credentials")
        {
            Content = JsonContent.Create(new { dataSourceName = "CrystalDb", userName = "app", password = "x" })
        };
        crossSite.Headers.Add("Origin", "https://evil.example");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);
    }
}
