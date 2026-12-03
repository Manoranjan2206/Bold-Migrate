using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.Data;
using BoldMigrate.Infrastructure.SourceAdapters;
using BoldMigrate.Workers.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenMcdf;
using Xunit;

namespace BoldMigrate.Engine.Tests;

public class CrystalInfrastructureTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "BoldMigrate_CrystalTests_" + Guid.NewGuid().ToString("N"));

    public CrystalInfrastructureTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }
        catch { }
    }

    private static byte[] CreateValidOleBytes()
    {
        using var root = RootStorage.CreateInMemory();
        using (var stream = root.CreateStream("ReportContent"))
        {
            var payload = Encoding.UTF8.GetBytes("SampleCrystalStream");
            stream.Write(payload, 0, payload.Length);
        }
        root.Flush();

        var ms = new MemoryStream();
        root.BaseStream.Position = 0;
        root.BaseStream.CopyTo(ms);
        return ms.ToArray();
    }

    [Fact]
    public void CrystalOleValidator_AcceptsGenuineOleCompoundFile_AcrossAllOverloads()
    {
        var oleBytes = CreateValidOleBytes();
        var olePath = Path.Combine(_tempRoot, "ValidReport.rpt");
        File.WriteAllBytes(olePath, oleBytes);

        Assert.True(CrystalOleValidator.IsValidOleCompoundFile(oleBytes));
        Assert.True(CrystalOleValidator.IsValidOleCompoundFile(olePath));

        using var ms = new MemoryStream(oleBytes);
        Assert.True(CrystalOleValidator.IsValidOleCompoundFile(ms));
        Assert.Equal(0, ms.Position);
    }

    [Fact]
    public void CrystalOleValidator_RejectsCorruptForgedHeaderAndPlainText_WithoutThrowing()
    {
        // Plain text
        var textBytes = Encoding.UTF8.GetBytes("<Report>Not an OLE file</Report>");
        var textPath = Path.Combine(_tempRoot, "FakeXml.rpt");
        File.WriteAllBytes(textPath, textBytes);

        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(textBytes));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(textPath));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile((string?)null));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile((byte[]?)null));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile((Stream?)null));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(Path.Combine(_tempRoot, "Missing.rpt")));

        // Valid 8-byte CFB signature followed by garbage zeros (forged header)
        var forged = new byte[1024];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(forged, 0);
        var forgedPath = Path.Combine(_tempRoot, "ForgedHeader.rpt");
        File.WriteAllBytes(forgedPath, forged);

        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(forged));
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(forgedPath));
        using var forgedMs = new MemoryStream(forged);
        Assert.False(CrystalOleValidator.IsValidOleCompoundFile(forgedMs));
    }

    [Fact]
    public void InMemoryCredentialStore_PersistsAndClearsCrystalCredentialsInEncryptedVault()
    {
        var vaultDir = Path.Combine(_tempRoot, "vault");

        using (var store1 = new InMemoryCredentialStore(vaultDir))
        {
            store1.SetMode(CredentialMode.DpapiLocal);
            store1.SetSourceCredential("ssrs", new NetworkCredential("alice", "SsrsPass!"));
            store1.SetDestinationToken("dest-jwt-123");
            store1.SetCrystalCredentials(new CrystalCredentialSet
            {
                LicenseKey = "BOLD-LIC-SECRET-KEY",
                IsOfflineKey = true,
                DatabaseLogonsJson = """{"SalesDb":{"user":"sa","password":"DbPassword123!"}}""",
                AnthropicApiKey = "sk-ant-api03-supersecret"
            });
        }

        var vaultPath = Path.Combine(vaultDir, "credentials.vault");
        Assert.True(File.Exists(vaultPath));
        var rawVaultText = Encoding.UTF8.GetString(File.ReadAllBytes(vaultPath));
        Assert.DoesNotContain("BOLD-LIC-SECRET-KEY", rawVaultText);
        Assert.DoesNotContain("DbPassword123!", rawVaultText);
        Assert.DoesNotContain("sk-ant-api03-supersecret", rawVaultText);

        using (var store2 = new InMemoryCredentialStore(vaultDir))
        {
            Assert.Equal(CredentialMode.DpapiLocal, store2.ActiveMode);
            var crystal = store2.GetCrystalCredentials();
            Assert.NotNull(crystal);
            Assert.Equal("BOLD-LIC-SECRET-KEY", crystal.LicenseKey);
            Assert.True(crystal.IsOfflineKey);
            Assert.Contains("DbPassword123!", crystal.DatabaseLogonsJson);
            Assert.Equal("sk-ant-api03-supersecret", crystal.AnthropicApiKey);

            // Clearing only Crystal credentials preserves SSRS/destination credentials
            store2.ClearCrystalCredentials();
            Assert.Null(store2.GetCrystalCredentials());
            Assert.Equal("dest-jwt-123", store2.GetDestinationToken());
        }

        using (var store3 = new InMemoryCredentialStore(vaultDir))
        {
            Assert.Null(store3.GetCrystalCredentials());
            Assert.Equal("dest-jwt-123", store3.GetDestinationToken());

            store3.SetCrystalCredentials(new CrystalCredentialSet { LicenseKey = "TEMP-KEY" });
            store3.ClearAll();
            Assert.Null(store3.GetCrystalCredentials());
            Assert.Null(store3.GetDestinationToken());
            Assert.False(File.Exists(vaultPath));
        }
    }

    [Fact]
    public async Task CrystalFolderSourceAdapter_ScansRecursively_ValidatesOle_AndMapsHierarchy()
    {
        var sourceDir = Path.Combine(_tempRoot, "CrystalSource");
        var financeDir = Path.Combine(sourceDir, "Finance", "Q1");
        Directory.CreateDirectory(financeDir);

        var validBytes = CreateValidOleBytes();
        var expectedHash = Convert.ToHexString(SHA256.HashData(validBytes)).ToLowerInvariant();
        await File.WriteAllBytesAsync(Path.Combine(sourceDir, "Top.rpt"), validBytes);
        await File.WriteAllBytesAsync(Path.Combine(financeDir, "Invoice.rpt"), validBytes);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "Finance", "Corrupt.rpt"), "not an ole file");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "Readme.txt"), "ignored");

        Assert.Throws<InvalidOperationException>(() => new CrystalFolderSourceAdapter(Path.Combine(sourceDir, "..", "CrystalSource")));
        Assert.Throws<UnauthorizedAccessException>(() => new CrystalFolderSourceAdapter(@"\\fileserver\share\crystal"));

        var adapter = new CrystalFolderSourceAdapter(sourceDir, recursive: true, allowedRoots: [_tempRoot]);
        Assert.Equal(SourceCapabilities.CanListFolders | SourceCapabilities.CanReportModifiedUtc, adapter.Capabilities);

        var probe = await adapter.ProbeAsync(sourceDir, null);
        Assert.True(probe.Success);

        var folders = await adapter.ListFoldersAsync();
        Assert.Contains("/Finance", folders);
        Assert.Contains("/Finance/Q1", folders);

        var items = await adapter.ListItemsAsync();
        var top = Assert.Single(items, i => i.Path == "/Top");
        Assert.Equal(ItemType.Report, top.ItemType);
        Assert.Equal("/", top.ParentPath);
        Assert.Equal("Top", top.Name);
        Assert.Equal(SourceItemFormat.Rpt, top.SourceFormat);
        Assert.Equal(expectedHash, top.SourceContentHash);
        Assert.Null(top.ErrorCode);

        var invoice = Assert.Single(items, i => i.Path == "/Finance/Q1/Invoice");
        Assert.Equal(ItemType.Report, invoice.ItemType);
        Assert.Equal("/Finance/Q1", invoice.ParentPath);
        Assert.Equal(expectedHash, invoice.SourceContentHash);

        var corrupt = Assert.Single(items, i => i.Path == "/Finance/Corrupt");
        Assert.Equal(ItemType.Unsupported, corrupt.ItemType);
        Assert.Equal("/Finance", corrupt.ParentPath);
        Assert.Equal(ErrorCatalogue.Src010, corrupt.ErrorCode);

        var loadedBytes = await adapter.GetDefinitionAsync(invoice.Id);
        Assert.Equal(validBytes, loadedBytes);

        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.GetDefinitionAsync("../escape.rpt"));
        Assert.Empty(await adapter.GetDataSourcesForItemAsync(invoice.Id));
        Assert.Empty(await adapter.GetParametersAsync(invoice.Id));
        Assert.Empty(await adapter.GetPoliciesAsync(invoice.Id));
        Assert.Empty(await adapter.ListSubscriptionsAsync(invoice.Path));
        await Assert.ThrowsAsync<NotSupportedException>(() => adapter.RenderAsync(invoice.Id, "PDF", new Dictionary<string, string>()));
    }

    [Fact]
    public async Task MigrationStoreRepository_PersistsFidelityFindingsAndConversionArtifacts()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<MigrationDbContext>()
            .UseSqlite(conn)
            .Options;

        await using var db = new MigrationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var store = new MigrationStoreRepository(db);
        var run = new MigrationRun
        {
            Id = Guid.NewGuid(),
            Name = "CrystalRun",
            SourceKind = SourceKind.CrystalFolder,
            SourceFolderPath = _tempRoot,
            Status = RunStatus.Converting,
            ConversionPhaseSummary = "1/1 converting"
        };
        await store.CreateRunAsync(run);

        var item = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = run.Id,
            ItemType = ItemType.Report,
            Name = "Invoice",
            SourcePath = "/Finance/Invoice",
            ParentPath = "/Finance",
            SourceFormat = SourceItemFormat.Rpt,
            SourceContentHash = "abc123",
            ConvertedRelativePath = "Finance/Invoice.rdl"
        };
        await store.AddCatalogItemsAsync([item]);

        var record = new ReportRecord
        {
            CatalogItemId = item.Id,
            State = ReportState.Converting,
            ConversionOutcome = "ConvertedWithGaps",
            ConversionVerdict = "ACCEPTED",
            ConversionRate = 96.5,
            MappingRate = 98.0,
            ExpressionRate = 96.5,
            DesignRate = 99.0,
            PreviewRate = 97.5,
            ConversionSummary = "1 approximated formula",
            FidelityMapped = 40,
            FidelityApproximated = 1,
            FidelityNoEquivalent = 1,
            FidelityUnmapped = 0,
            FidelityNotApplicable = 2
        };
        await store.AddReportRecordAsync(record);

        await store.AddFidelityFindingsAsync(
        [
            new FidelityFinding
            {
                RunId = run.Id,
                CatalogItemId = item.Id,
                Path = "Report/Details/Field1/SuppressIfDuplicated",
                Construct = "SuppressIfDuplicated",
                Status = MapStatus.NoEquivalent,
                Detail = "RDL has no per-field duplicate suppression.",
                ArticleUrl = "https://help.boldreports.com/crystal-migration/suppress-if-duplicated",
                SourceExcerpt = "SuppressIfDuplicated = true"
            }
        ]);

        await store.AddConversionArtifactsAsync(
        [
            new ConversionArtifact
            {
                RunId = run.Id,
                CatalogItemId = item.Id,
                Kind = "ExtractionXml",
                RelativePath = "work/Invoice.report.xml",
                SizeBytes = 2048
            }
        ]);

        var loadedRun = await store.GetRunAsync(run.Id);
        Assert.NotNull(loadedRun);
        Assert.Equal(SourceKind.CrystalFolder, loadedRun.SourceKind);
        Assert.Equal(_tempRoot, loadedRun.SourceFolderPath);

        var loadedRecord = await store.GetReportRecordAsync(item.Id);
        Assert.NotNull(loadedRecord);
        Assert.Equal("ACCEPTED", loadedRecord.ConversionVerdict);
        Assert.Equal(96.5, loadedRecord.ConversionRate);
        Assert.Equal(40, loadedRecord.FidelityMapped);

        var byRunFindings = await store.GetFidelityFindingsByRunAsync(run.Id);
        Assert.Single(byRunFindings);
        Assert.Equal(MapStatus.NoEquivalent, byRunFindings[0].Status);

        var byReportArtifacts = await store.GetConversionArtifactsByReportAsync(item.Id);
        Assert.Single(byReportArtifacts);
        Assert.Equal("ExtractionXml", byReportArtifacts[0].Kind);

        await store.DeleteFidelityFindingsByReportAsync(item.Id);
        await store.DeleteConversionArtifactsByReportAsync(item.Id);
        Assert.Empty(await store.GetFidelityFindingsByReportAsync(item.Id));
        Assert.Empty(await store.GetConversionArtifactsByReportAsync(item.Id));
    }

    [Fact]
    public void WorkerProtocolDtos_SerializeAndDeserializeCleanlyUnderCamelCase()
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var req = new CrystalWorkerRequest
        {
            Command = "convert",
            RunId = Guid.NewGuid(),
            CatalogItemId = Guid.NewGuid(),
            CorrelationId = Guid.NewGuid(),
            InputPath = @"C:\src\Invoice.rpt",
            WorkRoot = @"C:\work\item1",
            OutputRoot = @"C:\staging",
            RelativePath = "Finance/Invoice.rpt",
            TimeoutSeconds = 600,
            Options = new CrystalWorkerOptions
            {
                DataFolders = [@"C:\data"]
            }
        };

        var reqJson = JsonSerializer.Serialize(req, opts);
        Assert.Contains("\"protocol\":1", reqJson);
        Assert.Contains("\"command\":\"convert\"", reqJson);
        Assert.Contains("\"designerMode\":\"auto\"", reqJson);

        var roundTripReq = JsonSerializer.Deserialize<CrystalWorkerRequest>(reqJson, opts);
        Assert.NotNull(roundTripReq);
        Assert.Equal(req.RunId, roundTripReq.RunId);
        Assert.Single(roundTripReq.Options.DataFolders);

        var evt = new CrystalWorkerEvent
        {
            Type = "result",
            Result = new CrystalWorkerResultDto
            {
                Outcome = "ConvertedWithGaps",
                Verdict = "ACCEPTED",
                ConversionRate = 96.5,
                Outputs = ["Invoice.rdl"],
                Reasons = ["1 unmapped property"],
                DurationMs = 1234
            }
        };
        var evtJson = JsonSerializer.Serialize(evt, opts);
        var roundTripEvt = JsonSerializer.Deserialize<CrystalWorkerEvent>(evtJson, opts);
        Assert.NotNull(roundTripEvt?.Result);
        Assert.Equal("ACCEPTED", roundTripEvt.Result.Verdict);
    }
}
