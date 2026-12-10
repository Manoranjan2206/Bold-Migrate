using System.Security.Cryptography;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Core.StateMachine;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Workers.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

public sealed record OfficeRejectedUpload(string FileName, string Reason);

public sealed record OfficeUploadStageResult(
    Guid RunId,
    SourceKind SourceKind,
    int UploadedCount,
    List<OfficeRejectedUpload> RejectedFiles);

public interface IOfficeConversionService
{
    /// <summary>
    /// Stages uploaded Word or PowerPoint documents for a run and registers one catalog item per document.
    /// </summary>
    Task<OfficeUploadStageResult> StageUploadedFilesAsync(
        Guid runId,
        SourceKind sourceKind,
        IReadOnlyList<(string RawFileName, byte[] Content)> files,
        CancellationToken ct = default);

    /// <summary>
    /// Converts every staged Office document in the run to RDL 2016 through the isolated in-process converter plugins.
    /// </summary>
    Task ConvertOfficeRunAsync(
        Guid runId,
        IReadOnlyCollection<Guid>? reportIds = null,
        CancellationToken ct = default);
}

/// <summary>
/// Drives Word and PowerPoint document intake and conversion, mirroring
/// <see cref="CrystalConversionService"/> so Office sources reach Step 2 with the same
/// catalog items, fidelity ledger, buckets, and report states as every other source kind.
/// </summary>
public class OfficeConversionService : IOfficeConversionService
{
    /// <summary>Per-document upload ceiling. Office documents embed media, so this is larger than the .rpt limit.</summary>
    public const long MaxFileBytes = 100L * 1024 * 1024;

    private static readonly string[] WordExtensions = [".docx", ".doc", ".docm", ".rtf"];
    private static readonly string[] PptExtensions = [".pptx", ".ppt", ".pptm"];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IStagingStore _staging;
    private readonly IOfficeWorkerClient _workerClient;
    private readonly MigrationSettings _settings;
    private readonly ILogger<OfficeConversionService> _sysLogger;

    public OfficeConversionService(
        IServiceScopeFactory scopeFactory,
        IStagingStore staging,
        IOfficeWorkerClient workerClient,
        MigrationSettings settings,
        ILogger<OfficeConversionService> sysLogger)
    {
        _scopeFactory = scopeFactory;
        _staging = staging;
        _workerClient = workerClient;
        _settings = settings;
        _sysLogger = sysLogger;
    }

    /// <summary>True when the source kind is a Word or PowerPoint upload.</summary>
    public static bool IsOfficeSourceKind(SourceKind kind) =>
        kind is SourceKind.WordUpload or SourceKind.PowerPointUpload;

    /// <summary>File extensions accepted for the given Office source kind.</summary>
    public static string[] AllowedExtensions(SourceKind kind) => kind switch
    {
        SourceKind.WordUpload => WordExtensions,
        SourceKind.PowerPointUpload => PptExtensions,
        _ => []
    };

    public static SourceItemFormat FormatFor(SourceKind kind) => kind switch
    {
        SourceKind.WordUpload => SourceItemFormat.Docx,
        SourceKind.PowerPointUpload => SourceItemFormat.Pptx,
        _ => SourceItemFormat.Unknown
    };

    public static string DisplayNameFor(SourceKind kind) => kind switch
    {
        SourceKind.WordUpload => "Word Document Migration",
        SourceKind.PowerPointUpload => "PowerPoint Migration",
        _ => "Office Document Migration"
    };

    public static string SourceVersionFor(SourceKind kind) => kind switch
    {
        SourceKind.WordUpload => "Microsoft Word (.docx upload)",
        SourceKind.PowerPointUpload => "Microsoft PowerPoint (.pptx upload)",
        _ => "Microsoft Office upload"
    };

    public static string SourceServerLabelFor(SourceKind kind) => kind switch
    {
        SourceKind.WordUpload => "uploaded-word-documents",
        SourceKind.PowerPointUpload => "uploaded-powerpoint-decks",
        _ => "uploaded-office-documents"
    };

    public async Task<OfficeUploadStageResult> StageUploadedFilesAsync(
        Guid runId,
        SourceKind sourceKind,
        IReadOnlyList<(string RawFileName, byte[] Content)> files,
        CancellationToken ct = default)
    {
        if (!IsOfficeSourceKind(sourceKind))
        {
            throw new ArgumentException($"'{sourceKind}' is not an Office upload source kind.", nameof(sourceKind));
        }

        var allowed = AllowedExtensions(sourceKind);

        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

        var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");

        var runStageRoot = _staging.GetRunStagingPath(runId);
        var sourceStageRoot = Path.Combine(runStageRoot, "__sources");
        Directory.CreateDirectory(sourceStageRoot);

        var existing = await store.GetCatalogItemsAsync(runId, null, ct);
        var knownReports = new HashSet<string>(
            existing.Where(e => e.ItemType == ItemType.Report).Select(e => e.SourcePath),
            StringComparer.OrdinalIgnoreCase);

        var itemsToAdd = new List<CatalogItem>();
        var recordsToAdd = new List<ReportRecord>();
        var rejected = new List<OfficeRejectedUpload>();
        var uploadedCount = 0;

        foreach (var (rawName, content) in files)
        {
            ct.ThrowIfCancellationRequested();

            if (!UploadPathValidator.TryResolve(rawName, sourceStageRoot, allowed, out var resolvedPath, out var pathError))
            {
                rejected.Add(new OfficeRejectedUpload(rawName ?? string.Empty, pathError ?? "Invalid upload path."));
                continue;
            }

            if (content.Length > MaxFileBytes)
            {
                rejected.Add(new OfficeRejectedUpload(rawName, $"File exceeds the {MaxFileBytes / (1024 * 1024)} MB per-document upload limit."));
                continue;
            }

            if (!OfficeDocumentValidator.LooksLikeOfficeDocument(content, Path.GetExtension(resolvedPath)))
            {
                rejected.Add(new OfficeRejectedUpload(rawName, ErrorCatalogue.FormatMessage(ErrorCatalogue.Ofc001,
                    new Dictionary<string, string> { ["fileName"] = Path.GetFileName(rawName) })));
                continue;
            }

            var relFromSources = Path.GetRelativePath(sourceStageRoot, resolvedPath).Replace('\\', '/').TrimStart('/');
            var stagedSourcePath = await _staging.StageFileAsync(runId, "__sources/" + relFromSources, content, ct);

            var relDir = Path.GetDirectoryName(relFromSources)?.Replace('\\', '/').Trim('/') ?? string.Empty;
            var reportName = Path.GetFileNameWithoutExtension(resolvedPath);
            var parentPath = string.IsNullOrEmpty(relDir) ? "/" : "/" + relDir;
            var catalogPath = parentPath == "/" ? "/" + reportName : $"{parentPath}/{reportName}";
            var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

            if (knownReports.Contains(catalogPath))
            {
                var existingItem = existing.FirstOrDefault(e =>
                    e.ItemType == ItemType.Report && string.Equals(e.SourcePath, catalogPath, StringComparison.OrdinalIgnoreCase));
                if (existingItem != null)
                {
                    existingItem.SizeBytes = content.Length;
                    existingItem.SourceContentHash = hash;
                    existingItem.Hash = hash;
                    existingItem.StagedFilePath = stagedSourcePath;
                    existingItem.SourceFormat = FormatFor(sourceKind);
                    existingItem.ModifiedUtc = DateTime.UtcNow;
                    await store.UpdateCatalogItemAsync(existingItem, ct);
                }
                uploadedCount++;
                continue;
            }

            knownReports.Add(catalogPath);
            var cid = Guid.NewGuid();
            itemsToAdd.Add(new CatalogItem
            {
                Id = cid,
                RunId = runId,
                ItemType = ItemType.Report,
                SourcePath = catalogPath,
                SourceItemId = "/" + relFromSources,
                Name = reportName,
                ParentPath = parentPath,
                SizeBytes = content.Length,
                ModifiedUtc = DateTime.UtcNow,
                SourceFormat = FormatFor(sourceKind),
                SourceContentHash = hash,
                Hash = hash,
                StagedFilePath = stagedSourcePath
            });

            recordsToAdd.Add(new ReportRecord
            {
                CatalogItemId = cid,
                State = ReportState.Discovered,
                Bucket = ReportBucket.Clean,
                IdempotencyKey = UploadLayer.ComputeIdempotencyKey(runId, ItemType.Report, catalogPath)
            });
            uploadedCount++;
        }

        if (itemsToAdd.Count > 0)
        {
            await store.AddCatalogItemsAsync(itemsToAdd, ct);
        }
        foreach (var rec in recordsToAdd)
        {
            await store.AddReportRecordAsync(rec, ct);
        }

        if (uploadedCount > 0)
        {
            if (string.IsNullOrWhiteSpace(run.Name)
                || run.Name.Contains("SSRS", StringComparison.OrdinalIgnoreCase)
                || string.Equals(run.Name, "Migration Run", StringComparison.OrdinalIgnoreCase))
            {
                run.Name = DisplayNameFor(sourceKind);
            }
            run.SourceKind = sourceKind;
            run.SourceServerUrl = SourceServerLabelFor(sourceKind);
            run.SourceVersion = SourceVersionFor(sourceKind);
            if (run.Status == RunStatus.Draft)
            {
                run.Status = RunStatus.Discovered;
            }
            run.ConversionPhaseSummary = $"Staged {uploadedCount} uploaded document(s).";
            await store.UpdateRunAsync(run, ct);

            logger.Log(LogLevel.Information, EventCodes.DiscComplete, runId,
                $"Uploaded and validated {uploadedCount} {SourceVersionFor(sourceKind)} file(s).", step: 1);
        }

        return new OfficeUploadStageResult(runId, sourceKind, uploadedCount, rejected);
    }

    public async Task ConvertOfficeRunAsync(
        Guid runId,
        IReadOnlyCollection<Guid>? reportIds = null,
        CancellationToken ct = default)
    {
        List<CatalogItem> candidates;
        SourceKind sourceKind;

        using (var initScope = _scopeFactory.CreateScope())
        {
            var store = initScope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = initScope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");

            sourceKind = run.SourceKind;
            if (!IsOfficeSourceKind(sourceKind))
            {
                throw new InvalidOperationException($"Run {runId} is a '{sourceKind}' run, not an Office document run.");
            }

            var expectedFormat = FormatFor(sourceKind);
            var allReports = (await store.GetCatalogItemsAsync(runId, ItemType.Report, ct))
                .Where(r => r.SourceFormat == expectedFormat)
                .ToList();

            var filterSet = reportIds is { Count: > 0 } ? reportIds.ToHashSet() : null;
            if (filterSet != null)
            {
                allReports = allReports.Where(r => filterSet.Contains(r.Id)).ToList();
            }

            var records = (await store.GetReportRecordsAsync(runId, ct: ct)).ToDictionary(r => r.CatalogItemId);

            candidates = new List<CatalogItem>(allReports.Count);
            foreach (var doc in allReports)
            {
                if (!records.TryGetValue(doc.Id, out var rec)) continue;
                if (rec.State == ReportState.Excluded && filterSet == null) continue;
                candidates.Add(doc);
            }

            run.Status = RunStatus.Converting;
            run.CurrentStep = 1;
            run.ConversionPhaseSummary = $"Converting 0/{candidates.Count} document(s)...";
            await store.UpdateRunAsync(run, ct);

            logger.Log(LogLevel.Information, EventCodes.ConvStart, runId,
                $"Starting {SourceVersionFor(sourceKind)} conversion for {candidates.Count} document(s).", step: 1);
        }

        var configuredParallel = _settings.ConversionMaxParallel > 0
            ? Math.Clamp(_settings.ConversionMaxParallel, 1, 16)
            : Math.Clamp(Math.Max(2, Environment.ProcessorCount / 2), 1, 8);
        var maxParallel = candidates.Count <= 1 ? 1 : Math.Max(1, Math.Min(configuredParallel, candidates.Count));
        var completed = 0;

        await Parallel.ForEachAsync(
            candidates,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (reportItem, token) =>
            {
                await ConvertSingleDocumentAsync(runId, sourceKind, reportItem, token);
                var countNow = Interlocked.Increment(ref completed);

                using var progScope = _scopeFactory.CreateScope();
                var progStore = progScope.ServiceProvider.GetRequiredService<IMigrationStore>();
                var runRow = await progStore.GetRunAsync(runId, token);
                if (runRow != null)
                {
                    runRow.ConversionPhaseSummary = $"Converting {countNow}/{candidates.Count} document(s)...";
                    await progStore.UpdateRunAsync(runRow, token);
                }
            });

        using (var doneScope = _scopeFactory.CreateScope())
        {
            var store = doneScope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = doneScope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var run = await store.GetRunAsync(runId, ct);
            if (run != null)
            {
                run.Status = RunStatus.Analysed;
                run.CurrentStep = 2;
                run.ConversionPhaseSummary = $"Conversion & assessment complete ({completed}/{candidates.Count}).";
                await store.UpdateRunAsync(run, ct);
            }
            logger.Log(LogLevel.Information, EventCodes.ConvDone, runId,
                $"Office conversion finished for {completed}/{candidates.Count} document(s).", step: 2);
        }
    }

    private async Task ConvertSingleDocumentAsync(
        Guid runId,
        SourceKind sourceKind,
        CatalogItem reportItem,
        CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
        var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

        var record = await store.GetReportRecordAsync(reportItem.Id, ct);
        if (record == null) return;

        if (record.State == ReportState.Blocked)
        {
            ReportStateMachine.Transition(record, ReportState.Analysed);
        }
        else if (record.State is not (ReportState.Discovered or ReportState.Analysed or ReportState.Converting))
        {
            ReportStateMachine.TryTransition(record, ReportState.Analysed);
        }

        if (record.State != ReportState.Converting)
        {
            ReportStateMachine.Transition(record, ReportState.Converting);
        }
        await store.UpdateReportRecordAsync(record, ct);

        var runStaging = _staging.GetRunStagingPath(runId);
        var inputPath = ResolveStagedSourcePath(runId, reportItem);

        if (string.IsNullOrEmpty(inputPath) || !File.Exists(inputPath))
        {
            await MarkBlockedAsync(store, record, ErrorCatalogue.Ofc001,
                "Source document missing from the run staging folder.", ct);
            return;
        }

        var outputRoot = Path.Combine(runStaging, "office-out", reportItem.Id.ToString("N"));
        TryCleanDirectory(outputRoot);
        Directory.CreateDirectory(outputRoot);

        var workerReq = new OfficeWorkerRequest
        {
            Protocol = 1,
            Command = "convert",
            RunId = runId,
            CatalogItemId = reportItem.Id,
            CorrelationId = Guid.NewGuid(),
            InputPath = inputPath,
            OutputRoot = outputRoot,
            OutputFileName = BuildOutputFileName(reportItem.Name),
            TimeoutSeconds = _settings.ConversionTimeoutSeconds
        };

        var exec = await _workerClient.ConvertAsync(workerReq, sourceKind, onEvent: async ev =>
        {
            if (ev.Type == "phase" && !string.IsNullOrWhiteSpace(ev.Phase))
            {
                var r = await store.GetRunAsync(runId, ct);
                if (r != null)
                {
                    r.ConversionPhaseSummary = $"{reportItem.Name}: {ev.Phase}"
                        + (string.IsNullOrWhiteSpace(ev.Detail) ? string.Empty : $" — {ev.Detail}");
                    await store.UpdateRunAsync(r, ct);
                }
            }
        }, ct);

        if (exec.TimedOut)
        {
            logger.Log(LogLevel.Error, EventCodes.ConvTimeout, runId,
                $"Conversion timed out for '{reportItem.Name}'.", itemPath: reportItem.SourcePath);
        }

        await store.DeleteFidelityFindingsByReportAsync(reportItem.Id, ct);
        var findings = exec.Findings.Select(f => new FidelityFinding
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            CatalogItemId = reportItem.Id,
            Path = f.Path ?? string.Empty,
            Construct = f.Construct ?? string.Empty,
            Status = ParseMapStatus(f.Status),
            Detail = f.Detail,
            ArticleUrl = f.ArticleUrl,
            SourceExcerpt = f.SourceExcerpt
        }).ToList();

        if (findings.Count > 0)
        {
            await store.AddFidelityFindingsAsync(findings, ct);
            logger.Log(LogLevel.Information, EventCodes.FidRecorded, runId,
                $"Recorded {findings.Count} fidelity ledger finding(s) for '{reportItem.Name}'.",
                itemPath: reportItem.SourcePath);
        }

        record.FidelityMapped = findings.Count(f => f.Status == MapStatus.Mapped);
        record.FidelityApproximated = findings.Count(f => f.Status == MapStatus.Approximated);
        record.FidelityNoEquivalent = findings.Count(f => f.Status == MapStatus.NoEquivalent);
        record.FidelityUnmapped = findings.Count(f => f.Status == MapStatus.Unmapped);
        record.FidelityNotApplicable = findings.Count(f => f.Status == MapStatus.NotApplicable);
        record.ConversionOutcome = exec.Result.Outcome;
        record.ConversionVerdict = exec.Result.Verdict;
        record.ConversionRate = exec.Result.ConversionRate;
        record.MappingRate = exec.Result.MappingRate;
        record.ConversionSummary = Redactor.RedactSecrets(exec.Result.Summary);
        record.BlockReasonCode = exec.Result.BlockReasonCode;

        var rdlPath = ResolvePrimaryOutput(outputRoot, exec.Result.Outputs);
        TransformResult? primaryTransform = null;

        // If the isolated Office plugin exported page 1 as a document-faithful PNG, copy it to
        // screenshots/{reportId}-source.png so Step 2 Swipe/Side-by-Side/Ink Match work automatically.
        var previewPngPath = ResolveOptionalPreviewPng(outputRoot, exec.Result.Outputs);
        if (previewPngPath != null)
        {
            try
            {
                var ssDir = Path.Combine(runStaging, "screenshots");
                Directory.CreateDirectory(ssDir);
                await File.WriteAllBytesAsync(
                    Path.Combine(ssDir, $"{reportItem.Id}-source.png"),
                    await File.ReadAllBytesAsync(previewPngPath, ct),
                    ct);
            }
            catch (Exception ex)
            {
                _sysLogger.LogDebug(ex, "Could not copy Office source preview PNG for {ReportId}.", reportItem.Id);
            }
        }

        if (rdlPath != null)
        {
            var allItems = await store.GetCatalogItemsAsync(runId, null, ct);
            var dsMap = allItems.Where(i => i.ItemType == ItemType.DataSource)
                .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);
            var dsetMap = allItems.Where(i => i.ItemType == ItemType.DataSet)
                .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);

            var rdlBytes = await File.ReadAllBytesAsync(rdlPath, ct);
            await _staging.StageOriginalAsync(runId, reportItem.SourcePath, rdlBytes, ct);

            primaryTransform = transform.TransformAndClassify(reportItem.Id, rdlBytes, dsMap, dsetMap);
            var rewritten = primaryTransform.RewrittenBytes.Length > 0 ? primaryTransform.RewrittenBytes : rdlBytes;

            var stagedRdlPath = await _staging.StageFileAsync(runId, reportItem.SourcePath, rewritten, ct);
            var trackedItem = await store.GetCatalogItemAsync(reportItem.Id, ct) ?? reportItem;
            trackedItem.StagedFilePath = stagedRdlPath;
            trackedItem.ConvertedRelativePath = Path.GetFileName(rdlPath);
            trackedItem.Hash = Convert.ToHexString(SHA256.HashData(rewritten)).ToLowerInvariant();
            await store.UpdateCatalogItemAsync(trackedItem, ct);

            record.RdlSchemaVersion = primaryTransform.SchemaVersion;
            record.FeatureTags = primaryTransform.FeatureTags.Count > 0 ? string.Join(",", primaryTransform.FeatureTags) : null;
            record.ParameterCount = primaryTransform.ParameterCount > 0 ? primaryTransform.ParameterCount : record.ParameterCount;
            record.DataSourceRefs = primaryTransform.DataSourceNames.Count > 0 ? JsonSerializer.Serialize(primaryTransform.DataSourceNames) : null;
            record.DataSetRefs = primaryTransform.SharedDataSetReferences.Count > 0 ? JsonSerializer.Serialize(primaryTransform.SharedDataSetReferences) : null;

            foreach (var act in primaryTransform.Actions)
            {
                await store.AddTransformActionAsync(act, ct);
            }
        }

        var isBlockedOrFailed = rdlPath == null
            || string.Equals(exec.Result.Outcome, "Blocked", StringComparison.OrdinalIgnoreCase)
            || string.Equals(exec.Result.Outcome, "Failed", StringComparison.OrdinalIgnoreCase);

        if (isBlockedOrFailed)
        {
            record.Bucket = ReportBucket.Blocked;
            record.BlockReasonCode ??= ErrorCatalogue.Ofc002;
            ReportStateMachine.Transition(record, ReportState.Blocked);
            logger.Log(LogLevel.Warning, EventCodes.ConvFail, runId,
                $"Conversion blocked/failed for '{reportItem.Name}': {record.ConversionSummary}",
                itemPath: reportItem.SourcePath);
        }
        else if (record.FidelityNoEquivalent > 0
                 || record.FidelityUnmapped > 0
                 || string.Equals(exec.Result.Verdict, "NEEDS REVIEW", StringComparison.OrdinalIgnoreCase)
                 || primaryTransform?.Bucket == ReportBucket.NeedsReview)
        {
            record.Bucket = ReportBucket.NeedsReview;
            record.BlockReasonCode = primaryTransform?.BlockReasonCode
                ?? (record.FidelityUnmapped > 0 ? "OFC-UNMAPPED" : "OFC-NO-EQUIV");
            ReportStateMachine.Transition(record, ReportState.Analysed);
            logger.Log(LogLevel.Information, EventCodes.ConvGaps, runId,
                $"Converted '{reportItem.Name}' with fidelity gaps (NoEquiv={record.FidelityNoEquivalent}, Unmapped={record.FidelityUnmapped}).",
                itemPath: reportItem.SourcePath);
        }
        else if (record.FidelityApproximated > 0 || primaryTransform?.Bucket == ReportBucket.AutoFixed)
        {
            record.Bucket = ReportBucket.AutoFixed;
            ReportStateMachine.Transition(record, ReportState.Analysed);
            logger.Log(LogLevel.Information, EventCodes.ConvDone, runId,
                $"Converted '{reportItem.Name}' (AutoFixed, Approx={record.FidelityApproximated}).",
                itemPath: reportItem.SourcePath);
        }
        else
        {
            record.Bucket = ReportBucket.Clean;
            ReportStateMachine.Transition(record, ReportState.Analysed);
            logger.Log(LogLevel.Information, EventCodes.ConvPassthrough, runId,
                $"Converted '{reportItem.Name}' cleanly (100% fidelity).", itemPath: reportItem.SourcePath);
        }

        await store.UpdateReportRecordAsync(record, ct);
    }

    private static async Task MarkBlockedAsync(
        IMigrationStore store,
        ReportRecord record,
        string blockReasonCode,
        string summary,
        CancellationToken ct)
    {
        ReportStateMachine.Transition(record, ReportState.Blocked);
        record.Bucket = ReportBucket.Blocked;
        record.BlockReasonCode = blockReasonCode;
        record.ConversionOutcome = "Blocked";
        record.ConversionVerdict = "FAILED";
        record.ConversionSummary = summary;
        await store.UpdateReportRecordAsync(record, ct);
    }

    /// <summary>
    /// Resolves the staged source document path, refusing anything that escapes the run staging root.
    /// </summary>
    private string? ResolveStagedSourcePath(Guid runId, CatalogItem reportItem)
    {
        if (string.IsNullOrWhiteSpace(reportItem.StagedFilePath))
        {
            return null;
        }

        var runStaging = Path.GetFullPath(_staging.GetRunStagingPath(runId));
        var prefix = runStaging.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(reportItem.StagedFilePath);

        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>
    /// Resolves the generated RDL, refusing any worker-reported path that escapes the output root.
    /// </summary>
    private static string? ResolvePrimaryOutput(string outputRoot, IEnumerable<string>? outputs)
    {
        if (outputs == null) return null;

        var prefix = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var raw in outputs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (raw.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(raw)) continue;
            if (!raw.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)) continue;

            var full = Path.GetFullPath(Path.Combine(outputRoot, raw.Replace('/', Path.DirectorySeparatorChar)));
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    private static string? ResolveOptionalPreviewPng(string outputRoot, IEnumerable<string>? outputs)
    {
        if (outputs == null) return null;
        var prefix = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var raw in outputs)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(raw)) continue;
            if (!raw.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            var full = Path.GetFullPath(Path.Combine(outputRoot, raw.Replace('/', Path.DirectorySeparatorChar)));
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) return full;
        }
        return null;
    }

    internal static string BuildOutputFileName(string reportName)
    {
        var safe = new string((reportName ?? string.Empty)
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
            .ToArray())
            .Trim();

        if (string.IsNullOrWhiteSpace(safe) || safe.Contains("..", StringComparison.Ordinal))
        {
            safe = "converted";
        }

        return safe + ".rdl";
    }

    private static MapStatus ParseMapStatus(string? status) =>
        Enum.TryParse<MapStatus>(status, ignoreCase: true, out var parsed) ? parsed : MapStatus.Unmapped;

    private void TryCleanDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _sysLogger.LogDebug(ex, "Could not clean Office conversion directory {Path}.", path);
        }
    }
}
