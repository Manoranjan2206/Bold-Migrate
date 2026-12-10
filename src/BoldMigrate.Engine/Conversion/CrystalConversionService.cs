using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Core.StateMachine;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.SourceAdapters;
using BoldMigrate.Workers.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

public sealed record CrystalConvertOverrides(
    IReadOnlyCollection<Guid>? ReportIds = null,
    string? DesignerMode = null,
    bool? KeepEvidence = null,
    bool? AiEnabled = null,
    IReadOnlyList<string>? DataFolders = null,
    string? MarkerStyle = null,
    bool? RepairExpressions = null,
    /// <summary>"full", "essential" or "none". Pass "full" for the proving pass over a report
    /// that was converted cheaply.</summary>
    string? Evidence = null);

public sealed record CrystalDiscoveryResult(
    Guid RunId,
    int DiscoveredCount,
    int ValidRptCount,
    List<string> InvalidFiles);

public sealed record CrystalRejectedUpload(string FileName, string Reason);

public sealed record CrystalUploadStageResult(
    Guid RunId,
    int UploadedCount,
    List<CrystalRejectedUpload> RejectedFiles);

public interface ICrystalConversionService
{
    Task<CrystalDiscoveryResult> DiscoverFolderAsync(
        Guid runId,
        string folderPath,
        bool recursive = true,
        IReadOnlyList<string>? dataFolders = null,
        CancellationToken ct = default);

    Task<CrystalUploadStageResult> StageUploadedFilesAsync(
        Guid runId,
        IReadOnlyList<(string RawFileName, byte[] Content)> files,
        CancellationToken ct = default);

    Task ConvertCrystalRunAsync(
        Guid runId,
        IReadOnlyCollection<Guid>? reportIds = null,
        CrystalConvertOverrides? overrides = null,
        CancellationToken ct = default);

    Task<int> ReclassifyRunAsync(Guid runId, CancellationToken ct = default);
}

public class CrystalConversionService : ICrystalConversionService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IStagingStore _staging;
    private readonly ICrystalWorkerClient _workerClient;
    private readonly ICrystalPreflightService _preflight;
    private readonly MigrationSettings _settings;
    private readonly ILogger<CrystalConversionService> _sysLogger;

    public CrystalConversionService(
        IServiceScopeFactory scopeFactory,
        IStagingStore staging,
        ICrystalWorkerClient workerClient,
        ICrystalPreflightService preflight,
        MigrationSettings settings,
        ILogger<CrystalConversionService> sysLogger)
    {
        _scopeFactory = scopeFactory;
        _staging = staging;
        _workerClient = workerClient;
        _preflight = preflight;
        _settings = settings;
        _sysLogger = sysLogger;
    }

    public async Task<CrystalDiscoveryResult> DiscoverFolderAsync(
        Guid runId,
        string folderPath,
        bool recursive = true,
        IReadOnlyList<string>? dataFolders = null,
        CancellationToken ct = default)
    {
        var validatedFolder = LocalFolderGuard.ValidateFolderPath(folderPath, nameof(folderPath), _settings.AllowedLocalFolderRoots);
        if (!Directory.Exists(validatedFolder))
        {
            throw new DirectoryNotFoundException($"Source Crystal folder '{validatedFolder}' does not exist.");
        }

        if (dataFolders != null)
        {
            foreach (var df in dataFolders.Where(d => !string.IsNullOrWhiteSpace(d)))
            {
                LocalFolderGuard.ValidateFolderPath(df, nameof(dataFolders), _settings.AllowedLocalFolderRoots);
            }
        }

        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

        var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
        if (string.IsNullOrWhiteSpace(run.Name)
            || run.Name.Contains("SSRS", StringComparison.OrdinalIgnoreCase)
            || string.Equals(run.Name, "Migration Run", StringComparison.OrdinalIgnoreCase))
        {
            run.Name = "Crystal Reports Migration";
        }
        run.SourceKind = SourceKind.CrystalFolder;
        run.SourceFolderPath = validatedFolder;
        run.SourceServerUrl = validatedFolder;
        run.SourceVersion = "SAP Crystal Reports (.rpt folder)";
        run.Status = RunStatus.Connected;
        run.CurrentStep = 1;
        await store.UpdateRunAsync(run, ct);

        logger.Log(LogLevel.Information, EventCodes.DiscStart, runId,
            $"Discovering Crystal .rpt files in '{validatedFolder}' (recursive={recursive}).", step: 1);

        var adapter = new CrystalFolderSourceAdapter(validatedFolder, recursive, _settings.AllowedLocalFolderRoots);
        var sourceItems = await adapter.ListItemsAsync(ct);

        var existing = await store.GetCatalogItemsAsync(runId, null, ct);
        var known = new HashSet<string>(
            existing.Select(e => $"{(int)e.ItemType}|{e.SourcePath}"),
            StringComparer.OrdinalIgnoreCase);

        var itemsToAdd = new List<CatalogItem>();
        var recordsToAdd = new List<ReportRecord>();
        var invalidFiles = new List<string>();
        var validRptCount = 0;

        foreach (var src in sourceItems)
        {
            ct.ThrowIfCancellationRequested();

            if (src.ItemType == ItemType.Folder)
            {
                if (!known.Add($"{(int)ItemType.Folder}|{src.Path}")) continue;
                itemsToAdd.Add(new CatalogItem
                {
                    Id = Guid.NewGuid(),
                    RunId = runId,
                    ItemType = ItemType.Folder,
                    SourcePath = src.Path,
                    SourceItemId = src.Id,
                    Name = src.Name,
                    ParentPath = src.ParentPath ?? "/",
                    SizeBytes = 0,
                    ModifiedUtc = src.ModifiedUtc,
                    SourceFormat = SourceItemFormat.Unknown
                });
                continue;
            }

            if (!known.Add($"{(int)ItemType.Report}|{src.Path}")) continue;

            var cid = Guid.NewGuid();
            var isValidOle = src.ItemType == ItemType.Report && string.IsNullOrEmpty(src.ErrorCode);
            string? stagedSourcePath = null;

            if (isValidOle)
            {
                var bytes = await adapter.GetDefinitionAsync(src.Id, ct);
                var relSource = BuildStagedSourceRelativePath(src.Path);
                stagedSourcePath = await _staging.StageFileAsync(runId, relSource, bytes, ct);
                validRptCount++;
            }
            else
            {
                invalidFiles.Add(src.Id.TrimStart('/'));
            }

            var catalogItem = new CatalogItem
            {
                Id = cid,
                RunId = runId,
                ItemType = ItemType.Report,
                SourcePath = src.Path,
                SourceItemId = src.Id,
                Name = src.Name,
                ParentPath = src.ParentPath ?? "/",
                SizeBytes = src.SizeBytes,
                ModifiedUtc = src.ModifiedUtc,
                SourceFormat = SourceItemFormat.Rpt,
                SourceContentHash = src.SourceContentHash,
                Hash = src.SourceContentHash,
                StagedFilePath = stagedSourcePath
            };
            itemsToAdd.Add(catalogItem);

            var record = isValidOle
                ? new ReportRecord
                {
                    CatalogItemId = cid,
                    State = ReportState.Discovered,
                    Bucket = ReportBucket.Clean,
                    IdempotencyKey = UploadLayer.ComputeIdempotencyKey(runId, ItemType.Report, src.Path)
                }
                : new ReportRecord
                {
                    CatalogItemId = cid,
                    State = ReportState.Blocked,
                    Bucket = ReportBucket.Blocked,
                    BlockReasonCode = ErrorCatalogue.Src010,
                    ConversionOutcome = "Blocked",
                    ConversionVerdict = "FAILED",
                    ConversionSummary = ErrorCatalogue.FormatMessage(ErrorCatalogue.Src010,
                        new Dictionary<string, string> { ["fileName"] = Path.GetFileName(src.Id) }),
                    IdempotencyKey = UploadLayer.ComputeIdempotencyKey(runId, ItemType.Report, src.Path)
                };

            recordsToAdd.Add(record);
        }

        if (itemsToAdd.Count > 0)
        {
            await store.AddCatalogItemsAsync(itemsToAdd, ct);
        }

        foreach (var rec in recordsToAdd)
        {
            await store.AddReportRecordAsync(rec, ct);
        }

        run.Status = RunStatus.Discovered;
        run.ConversionPhaseSummary = $"Discovered {validRptCount} valid .rpt report(s)" +
            (invalidFiles.Count > 0 ? $" ({invalidFiles.Count} invalid skipped with SRC-010)" : ".");
        await store.UpdateRunAsync(run, ct);

        logger.Log(LogLevel.Information, EventCodes.DiscComplete, runId,
            $"Crystal folder discovery complete: {validRptCount} valid .rpt, {invalidFiles.Count} invalid.", step: 1);

        return new CrystalDiscoveryResult(runId, validRptCount + invalidFiles.Count, validRptCount, invalidFiles);
    }

    public async Task<CrystalUploadStageResult> StageUploadedFilesAsync(
        Guid runId,
        IReadOnlyList<(string RawFileName, byte[] Content)> files,
        CancellationToken ct = default)
    {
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
        var rejected = new List<CrystalRejectedUpload>();
        var uploadedCount = 0;

        foreach (var (rawName, content) in files)
        {
            ct.ThrowIfCancellationRequested();

            if (!UploadPathValidator.TryResolve(rawName, sourceStageRoot, [".rpt"], out var resolvedPath, out var pathError))
            {
                rejected.Add(new CrystalRejectedUpload(rawName ?? string.Empty, pathError ?? "Invalid upload path."));
                continue;
            }

            if (content.Length > 50L * 1024 * 1024)
            {
                rejected.Add(new CrystalRejectedUpload(rawName, "File exceeds the 50 MB per-.rpt upload limit."));
                continue;
            }

            if (!CrystalOleValidator.IsValidOleCompoundFile(content))
            {
                rejected.Add(new CrystalRejectedUpload(rawName, ErrorCatalogue.FormatMessage(ErrorCatalogue.Src010,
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
                SourceFormat = SourceItemFormat.Rpt,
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
                run.Name = "Crystal Reports Migration";
            }
            run.SourceKind = SourceKind.CrystalUpload;
            run.SourceServerUrl = "uploaded-crystal-reports";
            run.SourceVersion = "SAP Crystal Reports (.rpt upload)";
            if (run.Status == RunStatus.Draft)
            {
                run.Status = RunStatus.Discovered;
            }
            run.ConversionPhaseSummary = $"Staged {uploadedCount} uploaded .rpt report(s).";
            await store.UpdateRunAsync(run, ct);
            logger.Log(LogLevel.Information, EventCodes.DiscComplete, runId,
                $"Uploaded and validated {uploadedCount} Crystal .rpt file(s).", step: 1);
        }

        return new CrystalUploadStageResult(runId, uploadedCount, rejected);
    }

    public async Task ConvertCrystalRunAsync(
        Guid runId,
        IReadOnlyCollection<Guid>? reportIds = null,
        CrystalConvertOverrides? overrides = null,
        CancellationToken ct = default)
    {
        List<CatalogItem> candidates;
        string? detectedBitness = null;
        var evidence = MigrationSettings.NormalizeEvidence(overrides?.Evidence ?? _settings.ConversionEvidence);
        var parallelism = ResolveParallelism(_settings, evidence);

        using (var initScope = _scopeFactory.CreateScope())
        {
            var store = initScope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = initScope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");

            var allReports = (await store.GetCatalogItemsAsync(runId, ItemType.Report, ct))
                .Where(r => r.SourceFormat == SourceItemFormat.Rpt)
                .ToList();

            var filterSet = reportIds is { Count: > 0 } ? reportIds.ToHashSet() : overrides?.ReportIds?.ToHashSet();
            if (filterSet is { Count: > 0 })
            {
                allReports = allReports.Where(r => filterSet.Contains(r.Id)).ToList();
            }

            var records = (await store.GetReportRecordsAsync(runId, ct: ct))
                .ToDictionary(r => r.CatalogItemId);

            candidates = new List<CatalogItem>(allReports.Count);
            foreach (var rpt in allReports)
            {
                if (!records.TryGetValue(rpt.Id, out var rec)) continue;
                if (rec.State == ReportState.Excluded && filterSet == null) continue;
                if (string.Equals(rec.BlockReasonCode, ErrorCatalogue.Src010, StringComparison.OrdinalIgnoreCase)) continue;
                candidates.Add(rpt);
            }

            run.Status = RunStatus.Converting;
            run.CurrentStep = 1;
            run.ConversionPhaseSummary = $"Converting 0/{candidates.Count} Crystal report(s)...";
            await store.UpdateRunAsync(run, ct);

            logger.Log(LogLevel.Information, EventCodes.ConvStart, runId,
                $"Starting Crystal .rpt conversion for {candidates.Count} report(s).", step: 1);

            var effectiveParallel = candidates.Count <= 1 ? 1 : Math.Min(parallelism.Value, candidates.Count);
            if (candidates.Count <= 1)
            {
                logger.Log(LogLevel.Information, EventCodes.ConvStart, runId,
                    $"Converting {candidates.Count} report sequentially.", step: 1);
            }
            else
            {
                // Said out loud: the old hard ceiling of 4 held a 64 GB box to a laptop's throughput
                // and nothing in the log explained why it would go no faster.
                logger.Log(LogLevel.Information, EventCodes.ConvStart, runId,
                    $"Converting up to {effectiveParallel} of {candidates.Count} report(s) at once ({parallelism.Reason}).", step: 1);
            }

            var preflight = await _preflight.RunPreflightAsync(run.SourceKind, null, _settings.AllowedLocalFolderRoots, ct);
            detectedBitness = preflight.CrystalRuntimeBitness;
        }

        var mergedDataFolders = MergeDataFolders(_settings.ConversionDataFolders, overrides?.DataFolders);
        var maxParallel = candidates.Count <= 1 ? 1 : Math.Max(1, Math.Min(parallelism.Value, candidates.Count));
        var completed = 0;

        await Parallel.ForEachAsync(
            candidates,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (reportItem, token) =>
            {
                await ConvertSingleReportAsync(runId, reportItem, overrides, mergedDataFolders, detectedBitness, token);
                var countNow = Interlocked.Increment(ref completed);
                await TryUpdatePhaseSummaryAsync(runId, $"Converting {countNow}/{candidates.Count} Crystal report(s)...", token);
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
                $"Crystal conversion finished for {completed}/{candidates.Count} report(s).", step: 2);
        }
    }

    private async Task ConvertSingleReportAsync(
        Guid runId,
        CatalogItem reportItem,
        CrystalConvertOverrides? overrides,
        List<string> dataFolders,
        string? detectedBitness,
        CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
        var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

        var record = await store.GetReportRecordAsync(reportItem.Id, ct);
        if (record == null) return;

        // Enforce ReportStateMachine transitions cleanly (Analysed/Blocked/Discovered -> Converting)
        if (record.State == ReportState.Blocked)
        {
            ReportStateMachine.Transition(record, ReportState.Analysed);
        }
        else if (record.State != ReportState.Discovered && record.State != ReportState.Analysed && record.State != ReportState.Converting)
        {
            ReportStateMachine.TryTransition(record, ReportState.Analysed);
        }

        if (record.State != ReportState.Converting)
        {
            ReportStateMachine.Transition(record, ReportState.Converting);
        }
        await store.UpdateReportRecordAsync(record, ct);

        var runStaging = _staging.GetRunStagingPath(runId);
        var inputRptPath = ResolveStagedSourceRptPath(runId, reportItem);

        if (string.IsNullOrEmpty(inputRptPath) || !File.Exists(inputRptPath) || !CrystalOleValidator.IsValidOleCompoundFile(inputRptPath))
        {
            ReportStateMachine.Transition(record, ReportState.Blocked);
            record.Bucket = ReportBucket.Blocked;
            record.BlockReasonCode = ErrorCatalogue.Src010;
            record.ConversionOutcome = "Blocked";
            record.ConversionVerdict = "FAILED";
            record.ConversionSummary = "Source .rpt file missing or failed OLE compound validation.";
            await store.UpdateReportRecordAsync(record, ct);
            return;
        }

        var workRoot = Path.Combine(runStaging, "work", reportItem.Id.ToString("N"));
        var outputRoot = Path.Combine(runStaging, "crystal-out", reportItem.Id.ToString("N"));
        TryCleanDirectory(workRoot);
        TryCleanDirectory(outputRoot);
        Directory.CreateDirectory(workRoot);
        Directory.CreateDirectory(outputRoot);

        var aiProvider = MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider);
        var credStore = scope.ServiceProvider.GetService<ICredentialStore>();
        var aiCred = credStore?.GetAiProviderCredentials(aiProvider);
        var aiModel = string.IsNullOrWhiteSpace(_settings.AiVisualModel) && aiProvider == AiModels.Anthropic && !string.IsNullOrWhiteSpace(_settings.ConversionAiModel)
            ? _settings.ConversionAiModel
            : AiModels.ResolveModel(aiProvider, _settings.AiVisualModel);
        var aiEndpoint = aiCred?.Endpoint ?? _settings.AiVisualEndpoint;
        var aiDeployment = aiCred?.Deployment ?? _settings.AiVisualDeployment;

        var relPath = (reportItem.SourcePath.TrimStart('/') + ".rpt").Replace('/', Path.DirectorySeparatorChar);
        var workerReq = new CrystalWorkerRequest
        {
            Protocol = 1,
            Command = "convert",
            RunId = runId,
            CatalogItemId = reportItem.Id,
            CorrelationId = Guid.NewGuid(),
            InputPath = inputRptPath,
            WorkRoot = workRoot,
            OutputRoot = outputRoot,
            RelativePath = relPath,
            TimeoutSeconds = _settings.ConversionTimeoutSeconds,
            Options = new CrystalWorkerOptions
            {
                KeepEvidence = overrides?.KeepEvidence ?? _settings.ConversionKeepEvidence,
                DesignerMode = MigrationSettings.NormalizeDesignerMode(overrides?.DesignerMode ?? _settings.ConversionDesignerMode),
                Evidence = MigrationSettings.NormalizeEvidence(overrides?.Evidence ?? _settings.ConversionEvidence),
                DesignerSeconds = _settings.ConversionDesignerSeconds,
                ComparePreview = _settings.ConversionComparePreview,
                PreviewPages = _settings.ConversionPreviewPages,
                DesignImageMatch = (double)_settings.ConversionDesignImageMatch,
                PreviewMatch = (double)_settings.ConversionPreviewMatch,
                PreviewRadius = _settings.ConversionPreviewRadius,
                AcceptRate = _settings.ConversionAcceptRate,
                DesignTarget = _settings.ConversionDesignTarget,
                ExpressionLoops = _settings.ConversionExpressionLoops,
                ExpressionBisectBudget = _settings.ConversionExpressionBisectBudget,
                MarkerStyle = MigrationSettings.NormalizeMarkerStyle(overrides?.MarkerStyle ?? _settings.ConversionMarkerStyle),
                RepairExpressions = overrides?.RepairExpressions ?? _settings.ConversionRepairExpressions,
                DataFolders = dataFolders,
                AiEnabled = overrides?.AiEnabled ?? _settings.ConversionAiEnabled,
                AiProvider = aiProvider,
                AiModel = aiModel,
                AiEndpoint = aiEndpoint,
                AiDeployment = aiDeployment,
                AiAttempts = _settings.ConversionAiAttempts,
                AiStall = _settings.ConversionAiStall,
                AiBudgetSeconds = _settings.ConversionAiBudgetSeconds,
                // Respect Conversion.AiImages unless screenshot privacy mode forbids sending renders.
                AiImages = _settings.ConversionAiImages && !_settings.AiPrivacyMaskScreenshots
            }
        };

        var exec = await _workerClient.ConvertAsync(workerReq, detectedBitness, onEvent: async ev =>
        {
            if (ev.Type == "phase" && !string.IsNullOrWhiteSpace(ev.Phase))
            {
                await TryUpdatePhaseSummaryAsync(runId,
                    $"{reportItem.Name}: {ev.Phase}" + (string.IsNullOrWhiteSpace(ev.Detail) ? "" : $" — {ev.Detail}"), ct);
            }
        }, ct);

        if (exec.TimedOut)
        {
            logger.Log(LogLevel.Error, EventCodes.ConvTimeout, runId,
                $"Conversion timed out for '{reportItem.Name}'.", itemPath: reportItem.SourcePath);
        }

        // Persist FidelityFindings cleanly
        await store.DeleteFidelityFindingsByReportAsync(reportItem.Id, ct);
        var findings = exec.Findings.Select(f => new FidelityFinding
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            CatalogItemId = reportItem.Id,
            Path = f.Path,
            Construct = f.Construct,
            Status = ParseMapStatus(f.Status),
            Detail = f.Detail,
            ArticleUrl = f.ArticleUrl,
            SourceExcerpt = f.SourceExcerpt
        }).ToList();

        if (findings.Count > 0)
        {
            await store.AddFidelityFindingsAsync(findings, ct);
            logger.Log(LogLevel.Information, EventCodes.FidRecorded, runId,
                $"Recorded {findings.Count} fidelity ledger finding(s) for '{reportItem.Name}'.", itemPath: reportItem.SourcePath);
        }

        // Persist ConversionArtifacts with strict runStaging containment
        await store.DeleteConversionArtifactsByReportAsync(reportItem.Id, ct);
        var artifacts = new List<ConversionArtifact>();
        var workPrefix = Path.GetFullPath(workRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var art in exec.Artifacts)
        {
            if (string.IsNullOrWhiteSpace(art.RelativePath)) continue;
            if (art.RelativePath.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(art.RelativePath)) continue;

            var candidate = Path.GetFullPath(Path.Combine(workRoot, art.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(workPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
            {
                continue;
            }

            var relToRunStaging = Path.GetRelativePath(runStaging, candidate).Replace('\\', '/');
            artifacts.Add(new ConversionArtifact
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                CatalogItemId = reportItem.Id,
                Kind = art.Kind,
                RelativePath = relToRunStaging,
                SizeBytes = new FileInfo(candidate).Length,
                CreatedUtc = DateTime.UtcNow
            });
        }

        if (artifacts.Count > 0)
        {
            await store.AddConversionArtifactsAsync(artifacts, ct);
        }

        // Map conversion outcome + fidelity metrics onto ReportRecord
        var mappedCount = findings.Count(f => f.Status == MapStatus.Mapped);
        var approxCount = findings.Count(f => f.Status == MapStatus.Approximated);
        var noEquivCount = findings.Count(f => f.Status == MapStatus.NoEquivalent);
        var unmappedCount = findings.Count(f => f.Status == MapStatus.Unmapped);
        var naCount = findings.Count(f => f.Status == MapStatus.NotApplicable);

        record.FidelityMapped = mappedCount;
        record.FidelityApproximated = approxCount;
        record.FidelityNoEquivalent = noEquivCount;
        record.FidelityUnmapped = unmappedCount;
        record.FidelityNotApplicable = naCount;
        record.ConversionOutcome = exec.Result.Outcome;
        record.ConversionVerdict = exec.Result.Verdict;
        record.ConversionRate = exec.Result.ConversionRate;
        record.MappingRate = exec.Result.MappingRate;
        record.ExpressionRate = exec.Result.ExpressionRate;
        record.DesignRate = exec.Result.DesignRate;
        record.PreviewRate = exec.Result.PreviewRate;
        record.ConversionSummary = Redactor.RedactSecrets(exec.Result.Summary);
        record.ConversionDurationMs = exec.Result.DurationMs > 0 ? exec.Result.DurationMs : null;
        record.BlockReasonCode = exec.Result.BlockReasonCode;

        // Collect valid generated .rdl outputs under outputRoot
        var outputPrefix = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var validRdlOutputs = new List<(string RelPath, string FullPath, string CleanedRelPath)>();
        foreach (var rawOut in exec.Result.Outputs ?? [])
        {
            if (string.IsNullOrWhiteSpace(rawOut)) continue;
            if (rawOut.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(rawOut)) continue;
            if (!rawOut.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)) continue;

            var full = Path.GetFullPath(Path.Combine(outputRoot, rawOut.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) continue;

            var normalizedRel = rawOut.Replace('\\', '/').TrimStart('/');
            var strippedRel = normalizedRel.StartsWith("needs-review/", StringComparison.OrdinalIgnoreCase)
                ? normalizedRel["needs-review/".Length..]
                : normalizedRel;

            validRdlOutputs.Add((normalizedRel, full, strippedRel));
        }

        TransformResult? primaryTransform = null;
        if (validRdlOutputs.Count > 0)
        {
            var primary = validRdlOutputs.FirstOrDefault(o =>
                string.Equals(Path.GetFileNameWithoutExtension(o.FullPath), reportItem.Name, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(primary.FullPath))
            {
                primary = validRdlOutputs[0];
            }

            var allItems = await store.GetCatalogItemsAsync(runId, null, ct);
            var dsMap = allItems.Where(i => i.ItemType == ItemType.DataSource)
                .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);
            var dsetMap = allItems.Where(i => i.ItemType == ItemType.DataSet)
                .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);

            var primaryBytes = await File.ReadAllBytesAsync(primary.FullPath, ct);
            primaryBytes = RewriteLocalSubreportPaths(primaryBytes, outputRoot, reportItem.ParentPath);

            await _staging.StageOriginalAsync(runId, reportItem.SourcePath, primaryBytes, ct);
            primaryTransform = transform.TransformAndClassify(reportItem.Id, primaryBytes, dsMap, dsetMap);
            var rewritten = primaryTransform.RewrittenBytes.Length > 0 ? primaryTransform.RewrittenBytes : primaryBytes;

            var stagedRdlPath = await _staging.StageFileAsync(runId, reportItem.SourcePath, rewritten, ct);
            var trackedReportItem = record.CatalogItem ?? await store.GetCatalogItemAsync(reportItem.Id, ct) ?? reportItem;
            trackedReportItem.StagedFilePath = stagedRdlPath;
            trackedReportItem.ConvertedRelativePath = primary.CleanedRelPath;
            trackedReportItem.Hash = Convert.ToHexString(SHA256.HashData(rewritten)).ToLowerInvariant();
            await store.UpdateCatalogItemAsync(trackedReportItem, ct);

            record.RdlSchemaVersion = primaryTransform.SchemaVersion;
            record.FeatureTags = primaryTransform.FeatureTags.Count > 0 ? string.Join(",", primaryTransform.FeatureTags) : null;
            record.ParameterCount = primaryTransform.ParameterCount > 0 ? primaryTransform.ParameterCount : record.ParameterCount;
            record.DataSourceRefs = primaryTransform.DataSourceNames.Count > 0 ? JsonSerializer.Serialize(primaryTransform.DataSourceNames) : null;
            record.DataSetRefs = primaryTransform.SharedDataSetReferences.Count > 0 ? JsonSerializer.Serialize(primaryTransform.SharedDataSetReferences) : null;
            foreach (var act in primaryTransform.Actions)
            {
                await store.AddTransformActionAsync(act, ct);
            }

            // Stage subreport RDLs so DependencyVerifier and UploadLayer upload subreports cleanly before parent reports
            var parentDir = string.IsNullOrWhiteSpace(reportItem.ParentPath) ? "/" : reportItem.ParentPath;
            foreach (var subOut in validRdlOutputs.Where(o => !string.Equals(o.FullPath, primary.FullPath, StringComparison.OrdinalIgnoreCase)))
            {
                await StageSubreportRdlAsync(runId, reportItem, parentDir, subOut.FullPath, subOut.CleanedRelPath, outputRoot, dsMap, dsetMap, store, transform, ct);
            }
        }

        // Apply exact ReportBucket & ReportState transition specification
        var isBlockedOrFailed = validRdlOutputs.Count == 0 ||
            string.Equals(exec.Result.Outcome, "Blocked", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(exec.Result.Outcome, "Failed", StringComparison.OrdinalIgnoreCase);

        if (isBlockedOrFailed)
        {
            record.Bucket = ReportBucket.Blocked;
            record.BlockReasonCode ??= ErrorCatalogue.Cry004;
            ReportStateMachine.Transition(record, ReportState.Blocked);
            logger.Log(LogLevel.Warning, EventCodes.ConvFail, runId,
                $"Conversion blocked/failed for '{reportItem.Name}': {record.ConversionSummary}", itemPath: reportItem.SourcePath);
        }
        else if (noEquivCount > 0 ||
                 unmappedCount > 0 ||
                 string.Equals(exec.Result.Verdict, "NEEDS REVIEW", StringComparison.OrdinalIgnoreCase) ||
                 primaryTransform?.Bucket == ReportBucket.NeedsReview)
        {
            record.Bucket = ReportBucket.NeedsReview;
            record.BlockReasonCode = primaryTransform?.BlockReasonCode ?? (unmappedCount > 0 ? "CR-UNMAPPED" : "CR-NO-EQUIV");
            ReportStateMachine.Transition(record, ReportState.Analysed);
            logger.Log(LogLevel.Information, EventCodes.ConvGaps, runId,
                $"Converted '{reportItem.Name}' with fidelity gaps (NoEquiv={noEquivCount}, Unmapped={unmappedCount}).", itemPath: reportItem.SourcePath);
        }
        else if (approxCount > 0 || primaryTransform?.Bucket == ReportBucket.AutoFixed)
        {
            record.Bucket = ReportBucket.AutoFixed;
            ReportStateMachine.Transition(record, ReportState.Analysed);
            logger.Log(LogLevel.Information, EventCodes.ConvDone, runId,
                $"Converted '{reportItem.Name}' (AutoFixed, Approx={approxCount}).", itemPath: reportItem.SourcePath);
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

    // Progress text is cosmetic: a busy SQLite writer must not fail the conversion. A separate
    // scope keeps a failed save from leaving a modified run entity in the conversion's context.
    private async Task TryUpdatePhaseSummaryAsync(Guid runId, string summary, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var run = await store.GetRunAsync(runId, ct);
            if (run == null) return;
            run.ConversionPhaseSummary = summary;
            await store.UpdateRunAsync(run, ct);
        }
        catch (DbUpdateException ex)
        {
            _sysLogger.LogWarning("Skipped conversion progress update for run {RunId}: {Message}",
                runId, Redactor.RedactSecrets(ex.InnerException?.Message ?? ex.Message));
        }
    }

    private async Task StageSubreportRdlAsync(
        Guid runId,
        CatalogItem parentReport,
        string parentDir,
        string subFullPath,
        string subRelPath,
        string outputRoot,
        IDictionary<string, string> dsMap,
        IDictionary<string, string> dsetMap,
        IMigrationStore store,
        TransformEngine transform,
        CancellationToken ct)
    {
        var subName = Path.GetFileNameWithoutExtension(subFullPath);
        var subSourcePath = parentDir == "/" ? "/" + subName : $"{parentDir.TrimEnd('/')}/{subName}";

        var subBytes = await File.ReadAllBytesAsync(subFullPath, ct);
        subBytes = RewriteLocalSubreportPaths(subBytes, outputRoot, parentDir);

        var existingSub = await store.GetCatalogItemByPathAsync(runId, subSourcePath, ct);
        var subId = existingSub?.Id ?? Guid.NewGuid();

        await _staging.StageOriginalAsync(runId, subSourcePath, subBytes, ct);
        var xfrm = transform.TransformAndClassify(subId, subBytes, dsMap, dsetMap);
        var rewritten = xfrm.RewrittenBytes.Length > 0 ? xfrm.RewrittenBytes : subBytes;
        var stagedSubPath = await _staging.StageFileAsync(runId, subSourcePath, rewritten, ct);
        var subHash = Convert.ToHexString(SHA256.HashData(rewritten)).ToLowerInvariant();

        if (existingSub == null)
        {
            var newItem = new CatalogItem
            {
                Id = subId,
                RunId = runId,
                ItemType = ItemType.Report,
                SourcePath = subSourcePath,
                SourceItemId = subSourcePath,
                Name = subName,
                ParentPath = parentDir,
                SizeBytes = rewritten.Length,
                ModifiedUtc = DateTime.UtcNow,
                SourceFormat = SourceItemFormat.Rdl,
                ConvertedRelativePath = subRelPath,
                StagedFilePath = stagedSubPath,
                Hash = subHash
            };
            await store.AddCatalogItemsAsync([newItem], ct);

            await store.AddReportRecordAsync(new ReportRecord
            {
                CatalogItemId = subId,
                State = ReportState.Analysed,
                Bucket = xfrm.Bucket,
                BlockReasonCode = xfrm.BlockReasonCode,
                RdlSchemaVersion = xfrm.SchemaVersion,
                FeatureTags = xfrm.FeatureTags.Count > 0 ? string.Join(",", xfrm.FeatureTags) : null,
                ParameterCount = xfrm.ParameterCount,
                DataSourceRefs = xfrm.DataSourceNames.Count > 0 ? JsonSerializer.Serialize(xfrm.DataSourceNames) : null,
                DataSetRefs = xfrm.SharedDataSetReferences.Count > 0 ? JsonSerializer.Serialize(xfrm.SharedDataSetReferences) : null,
                ConversionOutcome = "Converted",
                ConversionVerdict = "SUBREPORT",
                ConversionSummary = $"Subreport extracted from Crystal report '{parentReport.Name}'.",
                IdempotencyKey = UploadLayer.ComputeIdempotencyKey(runId, ItemType.Report, subSourcePath)
            }, ct);
        }
        else
        {
            existingSub.StagedFilePath = stagedSubPath;
            existingSub.ConvertedRelativePath = subRelPath;
            existingSub.Hash = subHash;
            existingSub.SizeBytes = rewritten.Length;
            await store.UpdateCatalogItemAsync(existingSub, ct);
        }
    }

    public async Task<int> ReclassifyRunAsync(Guid runId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
        var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

        var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
        var items = await store.GetCatalogItemsAsync(runId, null, ct);
        var dsMap = items.Where(i => i.ItemType == ItemType.DataSource)
            .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);
        var dsetMap = items.Where(i => i.ItemType == ItemType.DataSet)
            .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);

        var reports = items.Where(i => i.ItemType == ItemType.Report).ToList();
        var reclassified = 0;

        foreach (var rpt in reports)
        {
            var rec = await store.GetReportRecordAsync(rpt.Id, ct);
            if (rec == null) continue;
            if (string.Equals(rec.BlockReasonCode, ErrorCatalogue.Src010, StringComparison.OrdinalIgnoreCase)) continue;

            var rdlPath = _staging.ResolveOriginalPath(runId, rpt.SourcePath) ?? rpt.StagedFilePath;
            if (string.IsNullOrEmpty(rdlPath) || !File.Exists(rdlPath)) continue;
            if (rdlPath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) continue;

            var content = await _staging.ReadStagedFileAsync(rdlPath, ct);
            var xfrm = transform.TransformAndClassify(rpt.Id, content, dsMap, dsetMap);
            if (!xfrm.Success) continue;

            if (rec.State == ReportState.Blocked)
            {
                ReportStateMachine.Transition(rec, ReportState.Analysed);
            }
            else if (rec.State != ReportState.Analysed)
            {
                ReportStateMachine.TryTransition(rec, ReportState.Analysed);
            }

            if (rec.FidelityNoEquivalent > 0 || rec.FidelityUnmapped > 0 || xfrm.Bucket == ReportBucket.NeedsReview)
            {
                rec.Bucket = ReportBucket.NeedsReview;
            }
            else if (rec.FidelityApproximated > 0 || xfrm.Bucket == ReportBucket.AutoFixed)
            {
                rec.Bucket = ReportBucket.AutoFixed;
            }
            else
            {
                rec.Bucket = ReportBucket.Clean;
            }

            rec.RdlSchemaVersion = xfrm.SchemaVersion;
            rec.FeatureTags = xfrm.FeatureTags.Count > 0 ? string.Join(",", xfrm.FeatureTags) : rec.FeatureTags;
            rec.ParameterCount = xfrm.ParameterCount > 0 ? xfrm.ParameterCount : rec.ParameterCount;
            rec.DataSourceRefs = xfrm.DataSourceNames.Count > 0 ? JsonSerializer.Serialize(xfrm.DataSourceNames) : rec.DataSourceRefs;
            rec.DataSetRefs = xfrm.SharedDataSetReferences.Count > 0 ? JsonSerializer.Serialize(xfrm.SharedDataSetReferences) : rec.DataSetRefs;

            await store.UpdateReportRecordAsync(rec, ct);
            reclassified++;
        }

        if (reclassified > 0 && run.Status is RunStatus.Converting or RunStatus.Discovered)
        {
            run.Status = RunStatus.Analysed;
            run.CurrentStep = 2;
            await store.UpdateRunAsync(run, ct);
        }

        logger.Log(LogLevel.Information, EventCodes.XfrmComplete, runId,
            $"Reclassified {reclassified} converted report(s).", step: 2);
        return reclassified;
    }

    private string? ResolveStagedSourceRptPath(Guid runId, CatalogItem reportItem)
    {
        var runStaging = _staging.GetRunStagingPath(runId);
        var relSource = BuildStagedSourceRelativePath(reportItem.SourcePath);
        var candidate = Path.GetFullPath(Path.Combine(runStaging, relSource.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Path.GetFullPath(runStaging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
        {
            return candidate;
        }

        if (!string.IsNullOrWhiteSpace(reportItem.StagedFilePath) &&
            reportItem.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(reportItem.StagedFilePath))
        {
            return reportItem.StagedFilePath;
        }

        return null;
    }

    private static string BuildStagedSourceRelativePath(string catalogSourcePath)
    {
        var trimmed = (catalogSourcePath ?? string.Empty).Replace('\\', '/').Trim('/');
        if (!trimmed.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
        {
            trimmed += ".rpt";
        }
        return "__sources/" + trimmed;
    }

    /// <summary>How many reports to convert at once, and the reason, so the log can say it.</summary>
    public readonly record struct ParallelismDecision(int Value, string Reason);

    /// <summary>
    /// The ceiling on concurrent conversions is memory, not CPU. A full-evidence conversion holds a
    /// net48 worker, a headless browser and up to two renderers at once; a leaner evidence tier holds
    /// no browser at all and can run roughly twice as wide. The old hard <c>Clamp(…, 1, 4)</c> meant a
    /// 64 GB machine converted no faster than a laptop and never said so.
    ///
    /// An explicit <c>Conversion.MaxParallel</c> is the operator's decision and is used as given.
    /// </summary>
    public static ParallelismDecision ResolveParallelism(MigrationSettings settings, string evidence)
    {
        const int HardCeiling = 16;

        if (settings.ConversionMaxParallel > 0)
        {
            var chosen = Math.Clamp(settings.ConversionMaxParallel, 1, HardCeiling);
            return new ParallelismDecision(chosen, $"Conversion.MaxParallel is set to {chosen}");
        }

        var cpuCap = Math.Max(2, Environment.ProcessorCount / 2);
        var evidenceCap = string.Equals(evidence, "full", StringComparison.OrdinalIgnoreCase) ? 8 : 16;

        // TotalAvailableMemoryBytes is the memory this process may use — the machine's physical
        // memory, or the container's limit when there is one. It is not free memory, so the budget
        // per report is deliberately generous.
        long availableMb;
        try
        {
            availableMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
        }
        catch (Exception)
        {
            availableMb = 0;
        }

        var budget = Math.Max(256, settings.ConversionPerReportBudgetMb);
        var memoryCap = availableMb > 0 ? (int)Math.Max(1, availableMb / budget) : cpuCap;

        var value = Math.Clamp(Math.Min(Math.Min(cpuCap, memoryCap), evidenceCap), 1, HardCeiling);

        var reason = value == memoryCap && memoryCap <= cpuCap && memoryCap <= evidenceCap
            ? $"capped by memory: {availableMb} MB available at {budget} MB per report"
            : value == cpuCap && cpuCap <= evidenceCap
                ? $"capped by CPU: {Environment.ProcessorCount} processor(s)"
                : $"capped by the {evidence} evidence tier";

        return new ParallelismDecision(value, reason);
    }

    private List<string> MergeDataFolders(string? configuredCsv, IReadOnlyList<string>? requestFolders)
    {
        var combined = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddFolder(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            if (LocalFolderGuard.TryValidateFolderPath(raw, _settings.AllowedLocalFolderRoots, out var full, out _))
            {
                if (seen.Add(full)) combined.Add(full);
            }
        }

        if (!string.IsNullOrWhiteSpace(configuredCsv))
        {
            foreach (var part in configuredCsv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                TryAddFolder(part);
            }
        }

        if (requestFolders != null)
        {
            foreach (var folder in requestFolders)
            {
                TryAddFolder(folder);
            }
        }

        return combined;
    }

    private static byte[] RewriteLocalSubreportPaths(byte[] rdlBytes, string outputRoot, string? parentDir)
    {
        try
        {
            using var ms = new MemoryStream(rdlBytes);
            using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            var changed = false;

            var prefix = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedParent = string.IsNullOrWhiteSpace(parentDir) ? "/" : parentDir;

            // Drillthrough targets carry the same local worker path as Subreport/ReportName and must be
            // rewritten into catalog paths too; left alone they keep an absolute Windows path that no
            // destination server can resolve.
            foreach (var sub in doc.Descendants().Where(e => e.Name.LocalName is "Subreport" or "Drillthrough"))
            {
                var reportNameElem = sub.Elements().FirstOrDefault(e => e.Name.LocalName == "ReportName");
                if (reportNameElem == null || string.IsNullOrWhiteSpace(reportNameElem.Value)) continue;

                var val = reportNameElem.Value.Trim();
                if (Path.IsPathRooted(val) || val.Contains('\\') || val.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileNameWithoutExtension(val);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        reportNameElem.Value = normalizedParent == "/" ? "/" + name : $"{normalizedParent.TrimEnd('/')}/{name}";
                        changed = true;
                    }
                }
            }

            if (!changed) return rdlBytes;

            using var outMs = new MemoryStream();
            doc.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return rdlBytes;
        }
    }

    private static MapStatus ParseMapStatus(string? status) =>
        Enum.TryParse<MapStatus>(status, ignoreCase: true, out var parsed) ? parsed : MapStatus.Unmapped;

    private static void TryCleanDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
