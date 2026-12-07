using System.IO.Compression;
using System.Text;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldMigrate.Engine.Tests.Conversion;

/// <summary>
/// Covers Office (Word / PowerPoint) intake and conversion: worker discovery, upload rejection
/// paths, and the ledger / bucket / state outcomes the Step 2 UI reads.
/// </summary>
public class OfficeConversionServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "BoldMigrate_OfficeTests_" + Guid.NewGuid().ToString("N"));

    public OfficeConversionServiceTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
        GC.SuppressFinalize(this);
    }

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

    private static byte[] WordDoc() => BuildOoxml("word");
    private static byte[] PptDeck() => BuildOoxml("ppt");

    private ServiceProvider BuildServiceProvider(IOfficeWorkerClient workerClient, MigrationSettings? settings = null)
    {
        var dbPath = Path.Combine(_tempRoot, "office_" + Guid.NewGuid().ToString("N") + ".db");
        var stagingRoot = Path.Combine(_tempRoot, "staging_" + Guid.NewGuid().ToString("N"));
        var vaultDir = Path.Combine(_tempRoot, "vault_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultDir);

        var cfg = settings ?? new MigrationSettings
        {
            StagingRootPath = stagingRoot,
            AllowedLocalFolderRoots = [_tempRoot],
            ConversionMaxParallel = 2
        };

        var services = new ServiceCollection();
        services.AddSingleton(cfg);
        services.AddDbContext<MigrationDbContext>(opts => opts.UseSqlite($"Data Source={dbPath}"));
        services.AddScoped<IMigrationStore, MigrationStoreRepository>();
        services.AddSingleton<IStagingStore>(new FileSystemStagingStore(stagingRoot));
        services.AddSingleton<ICredentialStore>(new InMemoryCredentialStore(vaultDir));
        services.AddSingleton(_ => new CompatibilityRulesLoader(null, cfg));
        services.AddScoped<TransformEngine>();
        services.AddScoped(sp => new MigrationLogger(
            NullLogger<MigrationLogger>.Instance,
            sp.GetRequiredService<IMigrationStore>(),
            sp.GetRequiredService<IServiceScopeFactory>()));
        services.AddSingleton(new OfficeWorkerLocator());
        services.AddSingleton(workerClient);
        services.AddSingleton<ILogger<OfficeConversionService>>(NullLogger<OfficeConversionService>.Instance);
        services.AddScoped<IOfficeConversionService, OfficeConversionService>();

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MigrationDbContext>();
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");
        return sp;
    }

    private static async Task<MigrationRun> SeedRunAsync(ServiceProvider sp, SourceKind kind)
    {
        var run = new MigrationRun
        {
            Id = Guid.NewGuid(),
            Name = "Migration Run",
            SourceKind = kind,
            Status = RunStatus.Draft
        };
        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMigrationStore>().CreateRunAsync(run);
        return run;
    }

    [Fact]
    public void OfficeWorkerLocator_ResolvesExplicitDirectoryAndPerKindExecutable()
    {
        var dir = Path.Combine(_tempRoot, "office_workers");
        Directory.CreateDirectory(dir);

        var wordPath = Path.Combine(dir, OfficeWorkerLocator.WordExecutableName);
        var pptPath = Path.Combine(dir, OfficeWorkerLocator.PptExecutableName);
        File.WriteAllText(wordPath, "stub");
        File.WriteAllText(pptPath, "stub");

        var paths = new OfficeWorkerLocator(dir).Locate();

        Assert.NotNull(paths);
        Assert.Equal("ExplicitOverride", paths!.DiscoverySource);
        Assert.True(paths.HasAnyWorker);
        Assert.Equal(wordPath, paths.WordExePath);
        Assert.Equal(pptPath, paths.PptExePath);

        Assert.Equal(wordPath, OfficeWorkerLocator.ResolveExecutable(paths, SourceKind.WordUpload));
        Assert.Equal(pptPath, OfficeWorkerLocator.ResolveExecutable(paths, SourceKind.PowerPointUpload));
        Assert.Null(OfficeWorkerLocator.ResolveExecutable(paths, SourceKind.CrystalUpload));
        Assert.Null(OfficeWorkerLocator.ResolveExecutable(null, SourceKind.WordUpload));
    }

    [Fact]
    public void OfficeWorkerLocator_ResolvesSplitSubdirs_ExtensionlessHosts_AndDllFallback()
    {
        var splitRoot = Path.Combine(_tempRoot, "office_split");
        var wordDir = Path.Combine(splitRoot, "word");
        var pptDir = Path.Combine(splitRoot, "ppt");
        Directory.CreateDirectory(wordDir);
        Directory.CreateDirectory(pptDir);

        // Word as extensionless Linux apphost + managed DLL; Ppt as managed DLL only (UseAppHost=false)
        var wordHost = Path.Combine(wordDir, "BoldMigrate.Workers.Word");
        var wordDll = Path.Combine(wordDir, "BoldMigrate.Workers.Word.dll");
        var pptDll = Path.Combine(pptDir, "BoldMigrate.Workers.Ppt.dll");
        File.WriteAllText(wordHost, "elf-stub");
        File.WriteAllText(wordDll, "dll-stub");
        File.WriteAllText(pptDll, "dll-stub");

        var paths = new OfficeWorkerLocator(splitRoot).Locate();

        Assert.NotNull(paths);
        Assert.Equal("ExplicitOverride", paths!.DiscoverySource);
        Assert.Equal(wordHost, paths.WordExePath);
        Assert.Equal(pptDll, paths.PptExePath);

        // An empty explicit override must stay isolated and never fall through to repo binaries.
        var emptyDir = Path.Combine(_tempRoot, "office_empty");
        Directory.CreateDirectory(emptyDir);
        Assert.Null(new OfficeWorkerLocator(emptyDir).Locate());
    }

    [Fact]
    public async Task OfficeWorker_StripsLeadingUtf8Bom_And_SupportsManagedDllFallback()
    {
        var paths = new OfficeWorkerLocator().Locate();
        Assert.NotNull(paths);
        Assert.NotNull(paths!.WordExePath);
        Assert.NotNull(paths.PptExePath);

        // 1. Send a probe payload prefixed with a literal UTF-8 BOM (0xEF 0xBB 0xBF) to the Word worker.
        var psi = new System.Diagnostics.ProcessStartInfo(paths.WordExePath!, "--worker")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(paths.WordExePath)!
        };

        using (var proc = System.Diagnostics.Process.Start(psi)!)
        {
            byte[] bom = [0xEF, 0xBB, 0xBF];
            byte[] json = Encoding.UTF8.GetBytes("""{"command":"probe"}""");
            await proc.StandardInput.BaseStream.WriteAsync(bom);
            await proc.StandardInput.BaseStream.WriteAsync(json);
            await proc.StandardInput.BaseStream.FlushAsync();
            proc.StandardInput.Close();

            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            Assert.Equal(0, proc.ExitCode);
            Assert.Contains("ACCEPTED", stdout, StringComparison.Ordinal);
            Assert.True(string.IsNullOrWhiteSpace(stderr), $"Unexpected worker stderr: {stderr}");
        }

        // 2. Verify OfficeWorkerClient can invoke the .dll via dotnet fallback when no apphost is present.
        var dllDir = Path.Combine(_tempRoot, "ppt_dll_only");
        var sourcePptDir = Path.GetDirectoryName(paths.PptExePath!)!;
        Directory.CreateDirectory(dllDir);
        foreach (var file in Directory.GetFiles(sourcePptDir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals(OfficeWorkerLocator.PptExecutableName, StringComparison.OrdinalIgnoreCase)
                || name.Equals("BoldMigrate.Workers.Ppt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            File.Copy(file, Path.Combine(dllDir, name), overwrite: true);
        }

        var client = new OfficeWorkerClient(new OfficeWorkerLocator(dllDir), NullLogger<OfficeWorkerClient>.Instance);
        var probeRes = await client.ConvertAsync(new OfficeWorkerRequest { Command = "probe" }, SourceKind.PowerPointUpload);
        Assert.Equal("ACCEPTED", probeRes.Result.Verdict);
    }

    [Fact]
    public void OfficeConversionService_StaticsDescribeEachOfficeSourceKind()
    {
        Assert.True(OfficeConversionService.IsOfficeSourceKind(SourceKind.WordUpload));
        Assert.True(OfficeConversionService.IsOfficeSourceKind(SourceKind.PowerPointUpload));
        Assert.False(OfficeConversionService.IsOfficeSourceKind(SourceKind.CrystalUpload));

        Assert.Contains(".docx", OfficeConversionService.AllowedExtensions(SourceKind.WordUpload));
        Assert.Contains(".pptx", OfficeConversionService.AllowedExtensions(SourceKind.PowerPointUpload));
        Assert.DoesNotContain(".pptx", OfficeConversionService.AllowedExtensions(SourceKind.WordUpload));
        Assert.Empty(OfficeConversionService.AllowedExtensions(SourceKind.SsrsRest));

        Assert.Equal(SourceItemFormat.Docx, OfficeConversionService.FormatFor(SourceKind.WordUpload));
        Assert.Equal(SourceItemFormat.Pptx, OfficeConversionService.FormatFor(SourceKind.PowerPointUpload));
        Assert.NotEqual(
            OfficeConversionService.SourceServerLabelFor(SourceKind.WordUpload),
            OfficeConversionService.SourceServerLabelFor(SourceKind.PowerPointUpload));
    }

    [Fact]
    public async Task StageUploadedFilesAsync_RejectsTraversalWrongExtensionAndNonOfficeBytes()
    {
        using var sp = BuildServiceProvider(new FakeOfficeWorkerClient((_, _) =>
            throw new InvalidOperationException("Worker must not run during staging")));
        var run = await SeedRunAsync(sp, SourceKind.WordUpload);

        List<(string, byte[])> uploads =
        [
            ("Good.docx", WordDoc()),
            ("..\\..\\escape.docx", WordDoc()),           // path traversal
            ("Deck.pptx", PptDeck()),                     // wrong extension for a Word run
            ("Renamed.docx", PptDeck()),                  // PowerPoint bytes with a .docx name
            ("NotOffice.docx", Encoding.UTF8.GetBytes("plain text pretending to be a document"))
        ];

        OfficeUploadStageResult result;
        using (var scope = sp.CreateScope())
        {
            result = await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .StageUploadedFilesAsync(run.Id, SourceKind.WordUpload, uploads);
        }

        Assert.Equal(1, result.UploadedCount);
        Assert.Equal(4, result.RejectedFiles.Count);
        Assert.Contains(result.RejectedFiles, f => f.FileName.Contains("escape", StringComparison.Ordinal));
        Assert.Contains(result.RejectedFiles, f => f.FileName == "Deck.pptx");
        // Mismatched bytes are caught by the OFC-001 sniffer, not by the extension check.
        Assert.Contains(result.RejectedFiles, f => f.FileName == "Renamed.docx"
            && f.Reason == ErrorCatalogue.FormatMessage(ErrorCatalogue.Ofc001,
                new Dictionary<string, string> { ["fileName"] = "Renamed.docx" }));
        Assert.Contains(result.RejectedFiles, f => f.FileName == "NotOffice.docx");

        using (var verify = sp.CreateScope())
        {
            var store = verify.ServiceProvider.GetRequiredService<IMigrationStore>();
            var items = (await store.GetCatalogItemsAsync(run.Id, ItemType.Report)).ToList();
            Assert.Single(items);
            Assert.Equal("Good", items[0].Name);
            Assert.Equal(SourceItemFormat.Docx, items[0].SourceFormat);

            // Staging only ever reaches the run's own __sources subtree.
            var staging = sp.GetRequiredService<IStagingStore>();
            var runRoot = Path.GetFullPath(staging.GetRunStagingPath(run.Id));
            Assert.StartsWith(runRoot, Path.GetFullPath(items[0].StagedFilePath!), StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(_tempRoot, "escape.docx")));

            var updated = await store.GetRunAsync(run.Id);
            Assert.Equal("Word Document Migration", updated!.Name);
            Assert.Equal(SourceKind.WordUpload, updated.SourceKind);
            Assert.Equal(RunStatus.Discovered, updated.Status);
        }
    }

    [Fact]
    public async Task StageUploadedFilesAsync_RejectsOversizeDocument()
    {
        using var sp = BuildServiceProvider(new FakeOfficeWorkerClient((_, _) => throw new InvalidOperationException()));
        var run = await SeedRunAsync(sp, SourceKind.PowerPointUpload);

        var oversize = new byte[OfficeConversionService.MaxFileBytes + 1];
        PptDeck().CopyTo(oversize, 0);

        OfficeUploadStageResult result;
        using (var scope = sp.CreateScope())
        {
            result = await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .StageUploadedFilesAsync(run.Id, SourceKind.PowerPointUpload, [("Huge.pptx", oversize)]);
        }

        Assert.Equal(0, result.UploadedCount);
        Assert.Single(result.RejectedFiles);
        Assert.Contains("limit", result.RejectedFiles[0].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StageUploadedFilesAsync_RejectsNonOfficeSourceKind()
    {
        using var sp = BuildServiceProvider(new FakeOfficeWorkerClient((_, _) => throw new InvalidOperationException()));
        var run = await SeedRunAsync(sp, SourceKind.CrystalUpload);

        using var scope = sp.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<IOfficeConversionService>();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            svc.StageUploadedFilesAsync(run.Id, SourceKind.CrystalUpload, [("A.rpt", WordDoc())]));
    }

    [Fact]
    public async Task ConvertOfficeRunAsync_CleanConversion_StagesRdlAndMarksAnalysed()
    {
        var worker = new FakeOfficeWorkerClient((req, _) =>
        {
            File.WriteAllText(Path.Combine(req.OutputRoot!, req.OutputFileName!), MinimalRdl);
            return new OfficeWorkerExecutionResult
            {
                Result = new OfficeWorkerResultDto
                {
                    Outcome = "Converted",
                    Verdict = "CONVERTED 100%",
                    ConversionRate = 100,
                    MappingRate = 100,
                    Summary = "2 constructs mapped.",
                    Outputs = [req.OutputFileName!]
                }
            };
        },
        findings:
        [
            new OfficeWorkerFindingDto { Path = "/Section 1", Construct = "Section", Status = "Mapped", Detail = "Mapped to a report body." },
            new OfficeWorkerFindingDto { Path = "/Section 1/Table 1", Construct = "Table", Status = "Mapped", Detail = "Mapped to a Tablix." }
        ]);

        using var sp = BuildServiceProvider(worker);
        var run = await SeedRunAsync(sp, SourceKind.WordUpload);

        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .StageUploadedFilesAsync(run.Id, SourceKind.WordUpload, [("Quarterly.docx", WordDoc())]);
        }
        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .ConvertOfficeRunAsync(run.Id);
        }

        using var verify = sp.CreateScope();
        var store = verify.ServiceProvider.GetRequiredService<IMigrationStore>();

        var item = Assert.Single(await store.GetCatalogItemsAsync(run.Id, ItemType.Report));
        var record = await store.GetReportRecordAsync(item.Id);
        Assert.NotNull(record);
        Assert.Equal(ReportState.Analysed, record!.State);
        Assert.Equal(ReportBucket.Clean, record.Bucket);
        Assert.Equal("CONVERTED 100%", record.ConversionVerdict);
        Assert.Equal(2, record.FidelityMapped);
        Assert.Equal(0, record.FidelityNoEquivalent);

        var ledger = (await store.GetFidelityFindingsByRunAsync(run.Id)).ToList();
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, f => Assert.Equal(MapStatus.Mapped, f.Status));

        // The converted RDL is staged under the run so Step 2/3 can read and publish it.
        Assert.False(string.IsNullOrWhiteSpace(item.StagedFilePath));
        Assert.True(File.Exists(item.StagedFilePath!));

        var finished = await store.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Analysed, finished!.Status);
        Assert.Equal(2, finished.CurrentStep);
    }

    [Fact]
    public async Task ConvertOfficeRunAsync_NoEquivalentFindings_MarkNeedsReview()
    {
        var worker = new FakeOfficeWorkerClient((req, _) =>
        {
            File.WriteAllText(Path.Combine(req.OutputRoot!, req.OutputFileName!), MinimalRdl);
            return new OfficeWorkerExecutionResult
            {
                Result = new OfficeWorkerResultDto
                {
                    Outcome = "Converted",
                    Verdict = "NEEDS REVIEW",
                    ConversionRate = 50,
                    MappingRate = 50,
                    Summary = "1 construct has no RDL equivalent.",
                    Outputs = [req.OutputFileName!]
                }
            };
        },
        findings:
        [
            new OfficeWorkerFindingDto { Path = "/Slide 1", Construct = "Slide", Status = "Mapped" },
            new OfficeWorkerFindingDto { Path = "/Slide 1/Transition", Construct = "Animation / Transition", Status = "NoEquivalent" }
        ]);

        using var sp = BuildServiceProvider(worker);
        var run = await SeedRunAsync(sp, SourceKind.PowerPointUpload);

        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .StageUploadedFilesAsync(run.Id, SourceKind.PowerPointUpload, [("Sales.pptx", PptDeck())]);
        }
        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .ConvertOfficeRunAsync(run.Id);
        }

        using var verify = sp.CreateScope();
        var store = verify.ServiceProvider.GetRequiredService<IMigrationStore>();
        var item = Assert.Single(await store.GetCatalogItemsAsync(run.Id, ItemType.Report));
        var record = await store.GetReportRecordAsync(item.Id);

        Assert.Equal(ReportBucket.NeedsReview, record!.Bucket);
        Assert.Equal(ReportState.Analysed, record.State);
        Assert.Equal(1, record.FidelityNoEquivalent);
        Assert.False(string.IsNullOrWhiteSpace(record.BlockReasonCode));
    }

    [Fact]
    public async Task ConvertOfficeRunAsync_WorkerProducesNoRdl_BlocksReport()
    {
        var worker = new FakeOfficeWorkerClient((_, _) => new OfficeWorkerExecutionResult
        {
            Result = new OfficeWorkerResultDto
            {
                Outcome = "Failed",
                Verdict = "FAILED",
                ConversionRate = 0,
                MappingRate = 0,
                Summary = "Worker produced no output.",
                BlockReasonCode = "OFC-002",
                Outputs = []
            }
        });

        using var sp = BuildServiceProvider(worker);
        var run = await SeedRunAsync(sp, SourceKind.WordUpload);

        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .StageUploadedFilesAsync(run.Id, SourceKind.WordUpload, [("Broken.docx", WordDoc())]);
        }
        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOfficeConversionService>()
                .ConvertOfficeRunAsync(run.Id);
        }

        using var verify = sp.CreateScope();
        var store = verify.ServiceProvider.GetRequiredService<IMigrationStore>();
        var item = Assert.Single(await store.GetCatalogItemsAsync(run.Id, ItemType.Report));
        var record = await store.GetReportRecordAsync(item.Id);

        Assert.Equal(ReportBucket.Blocked, record!.Bucket);
        Assert.Equal(ReportState.Blocked, record.State);
        Assert.Equal("OFC-002", record.BlockReasonCode);
    }

    [Fact]
    public async Task ConvertOfficeRunAsync_OnACrystalRun_IsRefused()
    {
        using var sp = BuildServiceProvider(new FakeOfficeWorkerClient((_, _) => throw new InvalidOperationException()));
        var run = await SeedRunAsync(sp, SourceKind.CrystalUpload);

        using var scope = sp.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<IOfficeConversionService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ConvertOfficeRunAsync(run.Id));
    }

    /// <summary>In-process stand-in for the out-of-process Word / PowerPoint worker executables.</summary>
    private sealed class FakeOfficeWorkerClient : IOfficeWorkerClient
    {
        private readonly Func<OfficeWorkerRequest, SourceKind, OfficeWorkerExecutionResult> _handler;
        private readonly List<OfficeWorkerFindingDto> _findings;

        public FakeOfficeWorkerClient(
            Func<OfficeWorkerRequest, SourceKind, OfficeWorkerExecutionResult> handler,
            IEnumerable<OfficeWorkerFindingDto>? findings = null)
        {
            _handler = handler;
            _findings = findings?.ToList() ?? [];
        }

        public Task<OfficeWorkerExecutionResult> ConvertAsync(
            OfficeWorkerRequest request,
            SourceKind sourceKind,
            Func<OfficeWorkerEvent, Task>? onEvent = null,
            CancellationToken ct = default)
        {
            var result = _handler(request, sourceKind);
            result.Findings.AddRange(_findings);
            return Task.FromResult(result);
        }
    }
}
