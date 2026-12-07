using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.Data;
using BoldMigrate.Infrastructure.Staging;
using BoldMigrate.Workers.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenMcdf;
using Xunit;

namespace BoldMigrate.Engine.Tests.Conversion;

public class CrystalConversionServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "BoldMigrate_ConvTests_" + Guid.NewGuid().ToString("N"));

    public CrystalConversionServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    private static byte[] CreateValidOleBytes(string streamPayload = "SampleCrystalReportContent")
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

    private ServiceProvider BuildServiceProvider(
        ICrystalWorkerClient workerClient,
        ICrystalPreflightService? preflight = null,
        MigrationSettings? settings = null,
        string? dbPathOverride = null,
        int commandTimeoutSeconds = 30)
    {
        var dbPath = dbPathOverride ?? Path.Combine(_tempRoot, "conv_" + Guid.NewGuid().ToString("N") + ".db");
        var stagingRoot = Path.Combine(_tempRoot, "staging_" + Guid.NewGuid().ToString("N"));
        var vaultDir = Path.Combine(_tempRoot, "vault_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultDir);

        var cfg = settings ?? new MigrationSettings
        {
            StagingRootPath = stagingRoot,
            AllowedLocalFolderRoots = [_tempRoot],
            ConversionMaxParallel = 2,
            ConversionDesignerMode = "local",
            ConversionMarkerStyle = "none",
            ConversionKeepEvidence = true
        };

        var services = new ServiceCollection();
        services.AddSingleton(cfg);
        services.AddDbContext<MigrationDbContext>(opts => opts.UseSqlite($"Data Source={dbPath};Default Timeout={commandTimeoutSeconds}"));
        services.AddScoped<IMigrationStore, MigrationStoreRepository>();
        services.AddSingleton<IStagingStore>(new FileSystemStagingStore(stagingRoot));
        services.AddSingleton<ICredentialStore>(new InMemoryCredentialStore(vaultDir));
        services.AddSingleton<CompatibilityRulesLoader>(_ => new CompatibilityRulesLoader(null, cfg));
        services.AddScoped<TransformEngine>();
        services.AddScoped<MigrationLogger>(sp => new MigrationLogger(
            NullLogger<MigrationLogger>.Instance,
            sp.GetRequiredService<IMigrationStore>(),
            sp.GetRequiredService<IServiceScopeFactory>()));
        services.AddSingleton(new CrystalWorkerLocator());
        services.AddSingleton(workerClient);
        services.AddSingleton(preflight ?? new StubPreflightService());
        services.AddSingleton<ILogger<CrystalConversionService>>(NullLogger<CrystalConversionService>.Instance);
        services.AddScoped<ICrystalConversionService, CrystalConversionService>();
        services.AddSingleton<CrystalExportService>();

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MigrationDbContext>();
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");
        return sp;
    }

    [Fact]
    public void CrystalWorkerLocator_ResolvesExplicitDirectoryAndBitnessPreference()
    {
        var dir = Path.Combine(_tempRoot, "workers");
        Directory.CreateDirectory(dir);

        var x64Path = Path.Combine(dir, CrystalWorkerLocator.X64ExecutableName);
        var x86Path = Path.Combine(dir, CrystalWorkerLocator.X86ExecutableName);
        File.WriteAllText(x64Path, "stub");
        File.WriteAllText(x86Path, "stub");

        var locator = new CrystalWorkerLocator(dir);
        var paths = locator.Locate();

        Assert.NotNull(paths);
        Assert.Equal("ExplicitOverride", paths!.DiscoverySource);
        Assert.Equal(x64Path, paths.X64ExePath);
        Assert.Equal(x86Path, paths.X86ExePath);
        Assert.Equal(x86Path, CrystalWorkerLocator.ResolveExecutable(paths, "x86"));
        Assert.Equal(x64Path, CrystalWorkerLocator.ResolveExecutable(paths, "x64"));
        Assert.Null(CrystalWorkerLocator.ResolveExecutable(null, "x64"));

        // Empty explicit override stays isolated rather than leaking into repo binaries.
        var emptyDir = Path.Combine(_tempRoot, "empty_explicit");
        Directory.CreateDirectory(emptyDir);
        Assert.Null(new CrystalWorkerLocator(emptyDir).Locate());
    }

    [Fact]
    public async Task CrystalPreflightService_ValidatesFolderTraversalAndExistence()
    {
        var vaultDir = Path.Combine(_tempRoot, "pf_vault");
        Directory.CreateDirectory(vaultDir);
        var validDir = Path.Combine(_tempRoot, "valid_reports");
        Directory.CreateDirectory(validDir);

        var service = new CrystalPreflightService(
            new CrystalWorkerLocator(Path.Combine(_tempRoot, "empty_workers")),
            new InMemoryCredentialStore(vaultDir),
            new MigrationSettings { AllowedLocalFolderRoots = [_tempRoot] },
            NullLogger<CrystalPreflightService>.Instance);

        var traversal = await service.RunPreflightAsync(
            SourceKind.CrystalFolder,
            Path.Combine(_tempRoot, "..", "escape"));
        Assert.Contains(traversal.Probes, p => p.Id == "folder" && p.Status == "Fail");

        var missing = await service.RunPreflightAsync(
            SourceKind.CrystalFolder,
            Path.Combine(_tempRoot, "does_not_exist"));
        Assert.Contains(missing.Probes, p => p.Id == "folder" && p.Status == "Fail");

        var okFolder = await service.RunPreflightAsync(SourceKind.CrystalFolder, validDir);
        Assert.Contains(okFolder.Probes, p => p.Id == "folder" && p.Status == "Pass");
        Assert.Equal(OperatingSystem.IsWindows(), okFolder.IsWindows);
    }

    [Fact]
    public async Task DiscoverFolderAsync_StagesValidRpts_AndBlocksCorruptOleFiles()
    {
        var sourceDir = Path.Combine(_tempRoot, "rpt_source");
        var subDir = Path.Combine(sourceDir, "Finance");
        Directory.CreateDirectory(subDir);

        await File.WriteAllBytesAsync(Path.Combine(sourceDir, "Orders.rpt"), CreateValidOleBytes("Orders"));
        await File.WriteAllBytesAsync(Path.Combine(subDir, "Detail.rpt"), CreateValidOleBytes("Detail"));
        await File.WriteAllTextAsync(Path.Combine(subDir, "Corrupt.rpt"), "not-an-ole-file");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "Readme.txt"), "ignored");

        using var sp = BuildServiceProvider(new FakeCrystalWorkerClient((_, _) =>
            throw new InvalidOperationException("Worker should not run during discovery")));

        var run = new MigrationRun
        {
            Id = Guid.NewGuid(),
            Name = "Crystal Folder Discovery",
            SourceKind = SourceKind.CrystalFolder,
            SourceFolderPath = sourceDir,
            Status = RunStatus.Draft
        };
        using (var seedScope = sp.CreateScope())
        {
            await seedScope.ServiceProvider.GetRequiredService<IMigrationStore>().CreateRunAsync(run);
        }

        var staging = sp.GetRequiredService<IStagingStore>();
        CrystalDiscoveryResult disc;
        using (var actScope = sp.CreateScope())
        {
            disc = await actScope.ServiceProvider.GetRequiredService<ICrystalConversionService>()
                .DiscoverFolderAsync(run.Id, sourceDir, recursive: true);
        }

        Assert.Equal(3, disc.DiscoveredCount);
        Assert.Equal(2, disc.ValidRptCount);
        Assert.Single(disc.InvalidFiles);
        Assert.Contains("Corrupt.rpt", disc.InvalidFiles[0], StringComparison.OrdinalIgnoreCase);

        using var verifyScope = sp.CreateScope();
        var store = verifyScope.ServiceProvider.GetRequiredService<IMigrationStore>();

        var updatedRun = await store.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Discovered, updatedRun!.Status);

        var items = await store.GetCatalogItemsAsync(run.Id, ItemType.Report);
        Assert.Equal(3, items.Count);

        var orders = Assert.Single(items, i => i.Name == "Orders");
        Assert.Equal(SourceItemFormat.Rpt, orders.SourceFormat);
        Assert.NotNull(orders.StagedFilePath);
        Assert.True(File.Exists(orders.StagedFilePath));
        Assert.Contains("__sources", orders.StagedFilePath, StringComparison.OrdinalIgnoreCase);

        var corruptItem = Assert.Single(items, i => i.Name == "Corrupt");
        var corruptRec = await store.GetReportRecordAsync(corruptItem.Id);
        Assert.NotNull(corruptRec);
        Assert.Equal(ReportState.Blocked, corruptRec!.State);
        Assert.Equal(ReportBucket.Blocked, corruptRec.Bucket);
        Assert.Equal(ErrorCatalogue.Src010, corruptRec.BlockReasonCode);
        Assert.Contains("Corrupt.rpt", corruptRec.ConversionSummary, StringComparison.OrdinalIgnoreCase);

        // Verify raw staging folder path containment
        var runStageRoot = staging.GetRunStagingPath(run.Id);
        Assert.StartsWith(Path.GetFullPath(runStageRoot), Path.GetFullPath(orders.StagedFilePath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StageUploadedFilesAsync_EnforcesExtensionTraversalAndOleChecks()
    {
        using var sp = BuildServiceProvider(new FakeCrystalWorkerClient((_, _) =>
            throw new InvalidOperationException("Worker should not run during upload staging")));
        using var scope = sp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var conv = scope.ServiceProvider.GetRequiredService<ICrystalConversionService>();

        var run = new MigrationRun
        {
            Id = Guid.NewGuid(),
            Name = "Crystal Upload",
            SourceKind = SourceKind.CrystalUpload,
            Status = RunStatus.Draft
        };
        await store.CreateRunAsync(run);

        var result = await conv.StageUploadedFilesAsync(run.Id,
        [
            ("../escape.rpt", CreateValidOleBytes("Escape")),
            ("payload.exe", CreateValidOleBytes("Exe")),
            ("fake.rpt", Encoding.UTF8.GetBytes("<Report>Fake</Report>")),
            ("Sales/Summary.rpt", CreateValidOleBytes("Summary"))
        ]);

        Assert.Equal(1, result.UploadedCount);
        Assert.Equal(3, result.RejectedFiles.Count);

        var items = await store.GetCatalogItemsAsync(run.Id, ItemType.Report);
        var uploaded = Assert.Single(items);
        Assert.Equal("/Sales/Summary", uploaded.SourcePath);
        Assert.Equal(SourceItemFormat.Rpt, uploaded.SourceFormat);
        Assert.True(File.Exists(uploaded.StagedFilePath));
    }

    [Fact]
    public async Task ConvertCrystalRunAsync_PersistsFindingsArtifactsSubreportsAndRedactedExports()
    {
        var fakeWorker = new FakeCrystalWorkerClient(async (req, emit) =>
        {
            Directory.CreateDirectory(req.OutputRoot);
            Directory.CreateDirectory(Path.Combine(req.OutputRoot, "needs-review"));
            Directory.CreateDirectory(Path.Combine(req.WorkRoot, "evidence"));

            var baseName = Path.GetFileNameWithoutExtension(req.RelativePath);
            if (string.Equals(baseName, "CleanReport", StringComparison.OrdinalIgnoreCase))
            {
                var cleanRdl = """
                    <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                      <Body><Height>2in</Height></Body>
                      <Width>6in</Width>
                    </Report>
                    """;
                var cleanOut = Path.Combine(req.OutputRoot, "CleanReport.rdl");
                await File.WriteAllTextAsync(cleanOut, cleanRdl);

                await emit(new CrystalWorkerEvent
                {
                    Type = "finding",
                    Finding = new CrystalWorkerFindingDto
                    {
                        Path = "Body/TextBox1",
                        Construct = "TextObject",
                        Status = "Mapped",
                        Detail = "Mapped clean text box"
                    }
                });

                return new CrystalWorkerResultDto
                {
                    Outcome = "Converted",
                    Verdict = "CONVERTED 100%",
                    ConversionRate = 100.0,
                    MappingRate = 100.0,
                    ExpressionRate = 100.0,
                    DesignRate = 100.0,
                    PreviewRate = 100.0,
                    Summary = "Clean 100% conversion",
                    Outputs = ["CleanReport.rdl"]
                };
            }

            if (string.Equals(baseName, "FailedReport", StringComparison.OrdinalIgnoreCase))
            {
                return new CrystalWorkerResultDto
                {
                    Outcome = "Failed",
                    Verdict = "FAILED",
                    Summary = "Connection failure with Password=TopSecretValue!;anthropicApiKey=sk-ant-leak",
                    BlockReasonCode = ErrorCatalogue.Cry004
                };
            }

            // Default: Invoice with subreport + fidelity gaps + PNG/CSV artifacts + unsafe traversal artifact attempt
            var invoiceRdl = """
                <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <ReportParameters>
                    <ReportParameter Name="CustomerId"><DataType>Integer</DataType></ReportParameter>
                  </ReportParameters>
                  <Body>
                    <ReportItems>
                      <Subreport Name="LineItemsSub">
                        <ReportName>C:\temp\out\LineItems.rdl</ReportName>
                      </Subreport>
                    </ReportItems>
                    <Height>3in</Height>
                  </Body>
                  <Width>7in</Width>
                </Report>
                """;
            var subRdl = """
                <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
                  <Body><Height>1in</Height></Body>
                  <Width>5in</Width>
                </Report>
                """;

            await File.WriteAllTextAsync(Path.Combine(req.OutputRoot, "needs-review", "Invoice.rdl"), invoiceRdl);
            await File.WriteAllTextAsync(Path.Combine(req.OutputRoot, "needs-review", "LineItems.rdl"), subRdl);

            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            await File.WriteAllBytesAsync(Path.Combine(req.WorkRoot, "evidence", "design.png"), pngBytes);
            await File.WriteAllBytesAsync(Path.Combine(req.WorkRoot, "evidence", "preview.png"), pngBytes);
            await File.WriteAllTextAsync(Path.Combine(req.WorkRoot, "evidence", "design_checks.csv"),
                "Check,Result,Detail\nLayoutFit,Pass,Aligned within 1px\n");
            await File.WriteAllTextAsync(Path.Combine(req.WorkRoot, "evidence", "expressions.csv"),
                "Formula,TargetExpression,Status\n{@Total},=Sum(Fields!Amount.Value),Translated\n");

            await emit(new CrystalWorkerEvent { Type = "phase", Phase = "Extracting", Detail = "Reading Invoice.rpt" });
            await emit(new CrystalWorkerEvent
            {
                Type = "finding",
                Finding = new CrystalWorkerFindingDto
                {
                    Path = "Sections/Details",
                    Construct = "FieldObject",
                    Status = "Mapped",
                    Detail = "Mapped field object",
                    ArticleUrl = "https://help.boldreports.com/rdl"
                }
            });
            await emit(new CrystalWorkerEvent
            {
                Type = "finding",
                Finding = new CrystalWorkerFindingDto
                {
                    Path = "Formulas/CustGreeting",
                    Construct = "WhilePrintingRecords",
                    Status = "NoEquivalent",
                    Detail = "Crystal Password=InlineSecretValue; token needs manual review",
                    ArticleUrl = "https://help.boldreports.com/crystal-formulas",
                    SourceExcerpt = "WhilePrintingRecords; 'Secret'"
                }
            });
            await emit(new CrystalWorkerEvent
            {
                Type = "finding",
                Finding = new CrystalWorkerFindingDto
                {
                    Path = "Sections/Header",
                    Construct = "SpecialVarPageNumber",
                    Status = "Approximated",
                    Detail = "Approximated via Globals!PageNumber"
                }
            });

            foreach (var art in new[]
            {
                new CrystalWorkerArtifactDto { Kind = "CrystalDesignPng", RelativePath = "evidence/design.png", SizeBytes = pngBytes.Length },
                new CrystalWorkerArtifactDto { Kind = "CrystalPreviewPng", RelativePath = "evidence/preview.png", SizeBytes = pngBytes.Length },
                new CrystalWorkerArtifactDto { Kind = "DesignChecksCsv", RelativePath = "evidence/design_checks.csv", SizeBytes = 50 },
                new CrystalWorkerArtifactDto { Kind = "ExpressionsCsv", RelativePath = "evidence/expressions.csv", SizeBytes = 70 },
                // Traversal attempt MUST be ignored cleanly
                new CrystalWorkerArtifactDto { Kind = "TraversalAttempt", RelativePath = "../outside.txt", SizeBytes = 10 }
            })
            {
                await emit(new CrystalWorkerEvent { Type = "artifact", Artifact = art });
            }

            return new CrystalWorkerResultDto
            {
                Outcome = "ConvertedWithGaps",
                Verdict = "NEEDS REVIEW",
                ConversionRate = 84.5,
                MappingRate = 90.0,
                ExpressionRate = 75.0,
                DesignRate = 88.0,
                PreviewRate = 85.0,
                Summary = "Converted with 1 gap; Password=SummarySecret!",
                Outputs = ["needs-review/Invoice.rdl", "needs-review/LineItems.rdl"]
            };
        });

        using var sp = BuildServiceProvider(fakeWorker);
        var staging = sp.GetRequiredService<IStagingStore>();
        var exporter = sp.GetRequiredService<CrystalExportService>();

        var run = new MigrationRun
        {
            Id = Guid.NewGuid(),
            Name = "Crystal Convert E2E",
            SourceKind = SourceKind.CrystalUpload,
            Status = RunStatus.Draft
        };
        using (var seedScope = sp.CreateScope())
        {
            var seedStore = seedScope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var seedConv = seedScope.ServiceProvider.GetRequiredService<ICrystalConversionService>();
            await seedStore.CreateRunAsync(run);

            var staged = await seedConv.StageUploadedFilesAsync(run.Id,
            [
                ("Billing/Invoice.rpt", CreateValidOleBytes("Invoice")),
                ("CleanReport.rpt", CreateValidOleBytes("Clean")),
                ("FailedReport.rpt", CreateValidOleBytes("Failed"))
            ]);
            Assert.Equal(3, staged.UploadedCount);

            await seedConv.ConvertCrystalRunAsync(run.Id);
        }

        using var scope = sp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var conv = scope.ServiceProvider.GetRequiredService<ICrystalConversionService>();

        var finishedRun = await store.GetRunAsync(run.Id);
        Assert.NotNull(finishedRun);
        Assert.Equal(RunStatus.Analysed, finishedRun!.Status);
        Assert.Equal(2, finishedRun.CurrentStep);

        var items = await store.GetCatalogItemsAsync(run.Id, ItemType.Report);
        // 3 primary RPTs + 1 extracted LineItems subreport RDL
        Assert.Equal(4, items.Count);

        var invoiceItem = Assert.Single(items, i => i.Name == "Invoice");
        var invoiceRec = await store.GetReportRecordAsync(invoiceItem.Id);
        Assert.NotNull(invoiceRec);
        Assert.Equal(ReportState.Analysed, invoiceRec!.State);
        Assert.Equal(ReportBucket.NeedsReview, invoiceRec.Bucket);
        Assert.Equal("NEEDS REVIEW", invoiceRec.ConversionVerdict);
        Assert.Equal(84.5, invoiceRec.ConversionRate);
        Assert.Equal(1, invoiceRec.FidelityMapped);
        Assert.Equal(1, invoiceRec.FidelityApproximated);
        Assert.Equal(1, invoiceRec.FidelityNoEquivalent);
        Assert.Equal(1, invoiceRec.ParameterCount);
        Assert.DoesNotContain("SummarySecret!", invoiceRec.ConversionSummary, StringComparison.Ordinal);

        // The local Subreport path is rewritten to the parent's catalog folder and kept rooted by
        // TransformEngine TR-PATH-SUB. The leading slash matters: it must match the SourcePath the
        // extracted subreport is uploaded under (asserted just below), or Bold Reports resolves the
        // reference against the catalog root and the subreport renders empty.
        var stagedXml = XDocument.Load(invoiceItem.StagedFilePath!);
        var subReportName = stagedXml.Descendants().First(e => e.Name.LocalName == "ReportName").Value;
        Assert.Equal("/Billing/LineItems", subReportName);

        // Verify extracted Subreport CatalogItem & ReportRecord
        var subItem = Assert.Single(items, i => i.Name == "LineItems");
        Assert.Equal(SourceItemFormat.Rdl, subItem.SourceFormat);
        Assert.Equal("/Billing/LineItems", subItem.SourcePath);
        Assert.True(File.Exists(subItem.StagedFilePath));
        var subRec = await store.GetReportRecordAsync(subItem.Id);
        Assert.Equal(ReportState.Analysed, subRec!.State);
        Assert.Equal("SUBREPORT", subRec.ConversionVerdict);

        // Clean report outcome
        var cleanItem = Assert.Single(items, i => i.Name == "CleanReport");
        var cleanRec = await store.GetReportRecordAsync(cleanItem.Id);
        Assert.Equal(ReportState.Analysed, cleanRec!.State);
        Assert.Equal(ReportBucket.Clean, cleanRec.Bucket);

        // Failed report outcome & secret redaction
        var failedItem = Assert.Single(items, i => i.Name == "FailedReport");
        var failedRec = await store.GetReportRecordAsync(failedItem.Id);
        Assert.Equal(ReportState.Blocked, failedRec!.State);
        Assert.Equal(ReportBucket.Blocked, failedRec.Bucket);
        Assert.Equal(ErrorCatalogue.Cry004, failedRec.BlockReasonCode);
        Assert.DoesNotContain("TopSecretValue!", failedRec.ConversionSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-ant-leak", failedRec.ConversionSummary, StringComparison.Ordinal);

        // Verify ConversionArtifacts filtered traversal entry
        var invoiceArtifacts = await store.GetConversionArtifactsByReportAsync(invoiceItem.Id);
        Assert.Equal(4, invoiceArtifacts.Count);
        Assert.DoesNotContain(invoiceArtifacts, a => a.Kind == "TraversalAttempt");

        // Verify Exports + Redaction + converted-rdl.zip
        var fidCsv = await exporter.ExportAsync(store, staging, run.Id, "fidelity.csv");
        Assert.NotNull(fidCsv);
        var fidText = Encoding.UTF8.GetString(fidCsv!.Bytes);
        Assert.Contains("WhilePrintingRecords", fidText);
        Assert.DoesNotContain("InlineSecretValue", fidText);

        var sumCsv = await exporter.ExportAsync(store, staging, run.Id, "summary.csv");
        Assert.NotNull(sumCsv);
        Assert.DoesNotContain("TopSecretValue!", Encoding.UTF8.GetString(sumCsv!.Bytes));

        var sumHtml = await exporter.ExportAsync(store, staging, run.Id, "summary.html");
        Assert.NotNull(sumHtml);
        var htmlText = Encoding.UTF8.GetString(sumHtml!.Bytes);
        Assert.Contains("Crystal Convert E2E", htmlText);
        Assert.DoesNotContain("SummarySecret!", htmlText);

        var invCsv = await exporter.ExportAsync(store, staging, run.Id, "inventory.csv");
        Assert.NotNull(invCsv);
        Assert.Contains("/Billing/Invoice", Encoding.UTF8.GetString(invCsv!.Bytes));

        var itemsJson = await exporter.ExportAsync(store, staging, run.Id, "item-results.json");
        Assert.NotNull(itemsJson);
        Assert.DoesNotContain("SummarySecret!", Encoding.UTF8.GetString(itemsJson!.Bytes));
        using (var doc = JsonDocument.Parse(itemsJson.Bytes))
        {
            Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
            Assert.True(doc.RootElement.GetArrayLength() >= 4);
        }

        var zipPayload = await exporter.ExportAsync(store, staging, run.Id, "converted-rdl.zip");
        Assert.NotNull(zipPayload);
        using (var ms = new MemoryStream(zipPayload!.Bytes))
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
        {
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("Invoice.rdl", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("CleanReport.rdl", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("LineItems.rdl", StringComparison.OrdinalIgnoreCase));
        }

        Assert.Null(await exporter.ExportAsync(store, staging, run.Id, "../evil.zip"));

        // ReclassifyRunAsync preserves NeedsReview fidelity bucket and re-runs RDL classifier
        var reclassified = await conv.ReclassifyRunAsync(run.Id);
        Assert.True(reclassified >= 3);
        using var reclassVerifyScope = sp.CreateScope();
        var afterReclass = await reclassVerifyScope.ServiceProvider.GetRequiredService<IMigrationStore>()
            .GetReportRecordAsync(invoiceItem.Id);
        Assert.Equal(ReportBucket.NeedsReview, afterReclass!.Bucket);
    }

    [Fact]
    public async Task ConvertCrystalRunAsync_DatabaseLockedDuringPhaseProgress_StillPersistsConversion()
    {
        var dbPath = Path.Combine(_tempRoot, "locked_" + Guid.NewGuid().ToString("N") + ".db");
        var rdl = "<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\">" +
                  "<ReportSections><ReportSection><Body><Height>1in</Height></Body><Width>1in</Width><Page /></ReportSection></ReportSections></Report>";

        var fakeWorker = new FakeCrystalWorkerClient(async (req, emit) =>
        {
            // Another writer holds the SQLite write lock while the worker reports progress.
            using (var locker = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                await locker.OpenAsync();
                using (var begin = locker.CreateCommand())
                {
                    begin.CommandText = "BEGIN IMMEDIATE;";
                    await begin.ExecuteNonQueryAsync();
                }
                await emit(new CrystalWorkerEvent { Type = "phase", Phase = "Extracting", Detail = "locked" });
                using var commit = locker.CreateCommand();
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync();
            }

            Directory.CreateDirectory(req.OutputRoot);
            await File.WriteAllTextAsync(Path.Combine(req.OutputRoot, "Locked.rdl"), rdl);
            return new CrystalWorkerResultDto
            {
                Outcome = "Converted",
                Verdict = "PASS",
                ConversionRate = 100,
                Summary = "ok",
                Outputs = ["Locked.rdl"]
            };
        });

        using var sp = BuildServiceProvider(fakeWorker, dbPathOverride: dbPath, commandTimeoutSeconds: 1);
        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "Locked", SourceKind = SourceKind.CrystalUpload, Status = RunStatus.Draft };
        using (var seedScope = sp.CreateScope())
        {
            await seedScope.ServiceProvider.GetRequiredService<IMigrationStore>().CreateRunAsync(run);
            var conv = seedScope.ServiceProvider.GetRequiredService<ICrystalConversionService>();
            await conv.StageUploadedFilesAsync(run.Id, [("Locked.rpt", CreateValidOleBytes("Locked"))]);
            await conv.ConvertCrystalRunAsync(run.Id);
        }

        using var scope = sp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        Assert.Equal(RunStatus.Analysed, (await store.GetRunAsync(run.Id))!.Status);
        var item = Assert.Single(await store.GetCatalogItemsAsync(run.Id, ItemType.Report));
        var rec = await store.GetReportRecordAsync(item.Id);
        Assert.Equal(ReportState.Analysed, rec!.State);
        Assert.Equal("Converted", rec.ConversionOutcome);
    }

    [Fact]
    public async Task CrystalWorkerClient_ReturnsCry003WhenWorkerMissing_AndPreservesVaultSecrets()
    {
        var vaultDir = Path.Combine(_tempRoot, "env_vault");
        Directory.CreateDirectory(vaultDir);
        using var credStore = new InMemoryCredentialStore(vaultDir);
        credStore.SetCrystalCredentials(new CrystalCredentialSet
        {
            LicenseKey = "BOLD-KEY-TEST",
            IsOfflineKey = true,
            DatabaseLogonsJson = "[{\"server\":\"sql\",\"password\":\"VaultPass!\"}]",
            AnthropicApiKey = "sk-ant-api03-testkey123456"
        });

        var stored = credStore.GetCrystalCredentials();
        Assert.NotNull(stored);
        Assert.Equal("BOLD-KEY-TEST", stored!.LicenseKey);
        Assert.True(stored.IsOfflineKey);

        var client = new CrystalWorkerClient(
            new MissingWorkerLocator(),
            credStore,
            NullLogger<CrystalWorkerClient>.Instance);

        var res = await client.ConvertAsync(new CrystalWorkerRequest
        {
            Command = "convert",
            InputPath = "missing.rpt",
            WorkRoot = _tempRoot,
            OutputRoot = _tempRoot
        });

        Assert.Equal("Blocked", res.Result.Outcome);
        Assert.Equal(ErrorCatalogue.Cry003, res.Result.BlockReasonCode);
    }

    private sealed class MissingWorkerLocator : CrystalWorkerLocator
    {
        public override CrystalWorkerPaths? Locate() => null;
    }

    private sealed class StubPreflightService : ICrystalPreflightService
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

    private sealed class FakeCrystalWorkerClient : ICrystalWorkerClient
    {
        private readonly Func<CrystalWorkerRequest, Func<CrystalWorkerEvent, Task>, Task<CrystalWorkerResultDto>> _handler;

        public FakeCrystalWorkerClient(
            Func<CrystalWorkerRequest, Func<CrystalWorkerEvent, Task>, Task<CrystalWorkerResultDto>> handler)
        {
            _handler = handler;
        }

        public async Task<CrystalWorkerExecutionResult> ConvertAsync(
            CrystalWorkerRequest request,
            string? preferredBitness = null,
            Func<CrystalWorkerEvent, Task>? onEvent = null,
            CancellationToken ct = default)
        {
            var findings = new List<CrystalWorkerFindingDto>();
            var artifacts = new List<CrystalWorkerArtifactDto>();
            var logs = new List<string>();

            async Task EmitAsync(CrystalWorkerEvent ev)
            {
                if (ev.Finding != null) findings.Add(ev.Finding);
                if (ev.Artifact != null) artifacts.Add(ev.Artifact);
                if (!string.IsNullOrEmpty(ev.Message)) logs.Add(ev.Message);
                if (onEvent != null) await onEvent(ev);
            }

            var result = await _handler(request, EmitAsync);
            var exec = new CrystalWorkerExecutionResult { Result = result };
            exec.Findings.AddRange(findings);
            exec.Artifacts.AddRange(artifacts);
            exec.Logs.AddRange(logs);
            return exec;
        }
    }
}
