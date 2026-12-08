using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Dto;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Core.StateMachine;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Metrics;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Engine.Validation;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.SourceAdapters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Orchestrator;

public class MigrationOrchestrator : BackgroundService, IMigrationOrchestrator
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IStagingStore _staging;
    private readonly ICredentialStore _credStore;
    private readonly ILogger<MigrationOrchestrator> _sysLogger;
    private readonly MigrationSettings _settings;

    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _runExecutionLocks = new();
    private readonly ConcurrentDictionary<Guid, bool> _pausedRuns = new();
    public DateTime LastHeartbeatUtc { get; private set; } = DateTime.UtcNow;

    public MigrationOrchestrator(
        IServiceScopeFactory scopeFactory,
        IStagingStore staging,
        ICredentialStore credStore,
        ILogger<MigrationOrchestrator> sysLogger,
        MigrationSettings? settings = null)
    {
        _scopeFactory = scopeFactory;
        _staging = staging;
        _credStore = credStore;
        _sysLogger = sysLogger;
        _settings = settings ?? new MigrationSettings();
    }

    private SemaphoreSlim GetExecutionLock(Guid runId) =>
        _runExecutionLocks.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _sysLogger.LogInformation("MigrationOrchestrator background service started.");

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var active = await store.GetActiveRunAsync(stoppingToken);

            // Re-hydrate the destination origin so the CSP keeps allowing the embedded Bold
            // Reports widgets after a restart, before the operator reconnects.
            if (active != null && !string.IsNullOrWhiteSpace(active.DestinationServerUrl))
            {
                _settings.DestinationServerUrl = active.DestinationServerUrl;
            }

            if (active != null && active.Status is RunStatus.Uploading or RunStatus.Validating or RunStatus.Converting)
            {
                if (active.Status == RunStatus.Converting)
                {
                    active.Status = RunStatus.Discovered;
                    active.ConversionPhaseSummary = "Recovered interrupted conversion after restart.";
                    await store.UpdateRunAsync(active, stoppingToken);

                    var strandedConverting = await store.GetReportRecordsAsync(active.Id, ReportState.Converting, ct: stoppingToken);
                    foreach (var record in strandedConverting)
                    {
                        ReportStateMachine.Transition(record, ReportState.Discovered);
                        await store.UpdateReportRecordAsync(record, stoppingToken);
                    }
                }
                else
                {
                    active.Status = active.Status == RunStatus.Uploading ? RunStatus.Validated : RunStatus.Analysed;
                    await store.UpdateRunAsync(active, stoppingToken);
                    logger.Log(LogLevel.Warning, EventCodes.RunResume, active.Id,
                        "Recovered active run from an unexpected shutdown and reset its transient stage state.");

                    var stranded = await store.GetReportRecordsAsync(active.Id, ReportState.Uploading, ct: stoppingToken);
                    foreach (var record in stranded)
                    {
                        ReportStateMachine.Transition(record, ReportState.UploadFailed);
                        await store.UpdateReportRecordAsync(record, stoppingToken);
                    }

                    if (stranded.Count > 0)
                    {
                        logger.Log(LogLevel.Warning, EventCodes.RunResume, active.Id,
                            $"Reset {stranded.Count} report(s) stranded in Uploading to UploadFailed so they can be retried.");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _sysLogger.LogWarning(ex, "Could not inspect active runs during startup recovery.");
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                LastHeartbeatUtc = DateTime.UtcNow;
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown
        }
    }

    public Task<MigrationRun> CreateOrGetActiveRunAsync(string name, string sourceUrl, CancellationToken ct = default) =>
        CreateOrGetActiveRunAsync(name, sourceUrl, SourceKind.SsrsRest, ct);

    public async Task<MigrationRun> CreateOrGetActiveRunAsync(string name, string sourceUrl, SourceKind sourceKind, CancellationToken ct = default)
    {
        await _runLock.WaitAsync(ct);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

            var active = await store.GetActiveRunAsync(ct);
            if (active != null)
            {
                return active;
            }

            var runId = Guid.NewGuid();
            var isCrystal = sourceKind.IsCrystal();
            var run = new MigrationRun
            {
                Id = runId,
                Name = name,
                Status = RunStatus.Draft,
                CurrentStep = 1,
                SourceKind = sourceKind,
                SourceServerUrl = sourceUrl,
                SourceVersion = isCrystal
                    ? "SAP Crystal Reports (.rpt)"
                    : sourceKind.IsOffice()
                        ? OfficeConversionService.SourceVersionFor(sourceKind)
                        : sourceKind == SourceKind.LocalRdlFolder
                            ? "Local .RDL Folder"
                            : "SSRS 2022",
                SourceApi = SourceApi.RestV2,
                CredentialMode = _credStore.ActiveMode,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                CreatedBy = "Administrator",
                StagingPath = _staging.GetRunStagingPath(runId)
            };

            await store.CreateRunAsync(run, ct);
            MigrationMetrics.RunsTotal.Add(1, new KeyValuePair<string, object?>("event", "start"));
            logger.Log(LogLevel.Information, "RUN-START", run.Id, $"Created migration run '{name}'.", step: 1);
            return run;
        }
        finally
        {
            _runLock.Release();
        }
    }

    public async Task<MigrationRun?> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        return await store.GetRunAsync(runId, ct);
    }

    public async Task<MigrationRun?> GetActiveRunAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        return await store.GetActiveRunAsync(ct);
    }

    public void PauseRun(Guid runId)
    {
        _pausedRuns[runId] = true;
        using var scope = _scopeFactory.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
        logger.Log(LogLevel.Information, "UPLD-PAUSE", runId, "Upload paused by user.");
    }

    public void ResumeRun(Guid runId)
    {
        _pausedRuns[runId] = false;
        using var scope = _scopeFactory.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
        logger.Log(LogLevel.Information, "UPLD-RESUME", runId, "Upload resumed by user.");
    }

    public async Task StartFetchAsync(Guid runId, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            if (run.SourceKind == SourceKind.CrystalFolder && !string.IsNullOrWhiteSpace(run.SourceFolderPath))
            {
                var crystalService = scope.ServiceProvider.GetRequiredService<ICrystalConversionService>();
                await crystalService.DiscoverFolderAsync(runId, run.SourceFolderPath, ct: ct);
                return;
            }
            if (run.SourceKind == SourceKind.LocalRdlFolder && !string.IsNullOrWhiteSpace(run.SourceFolderPath))
            {
                var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();
                await DiscoverLocalFolderCoreAsync(
                    store,
                    logger,
                    transform,
                    run,
                    new LocalFolderDiscoverRequest { ReportFolder = run.SourceFolderPath },
                    ct);
                return;
            }

            run.Status = RunStatus.Connected;
            run.CurrentStep = 2;
            await store.UpdateRunAsync(run, ct);

            logger.Log(LogLevel.Information, "DISC-START", runId, "Starting catalogue discovery from SSRS.", step: 2);

            var cred = _credStore.GetSourceCredential(runId.ToString());
            var adapter = SourceAdapterFactory.Create(run.SourceServerUrl, run.SourceApi, cred);
            using var adapterScope = adapter as IDisposable;
            var sourceItems = await adapter.ListItemsAsync(ct);

            var existing = await store.GetCatalogItemsAsync(runId, null, ct);
            var known = new HashSet<string>(
                existing.Select(e => $"{(int)e.ItemType}|{e.SourcePath}"), StringComparer.OrdinalIgnoreCase);

            var toAdd = sourceItems
                .Where(s => known.Add($"{(int)s.ItemType}|{s.Path}"))
                .ToList();

            var catalogBag = new ConcurrentBag<CatalogItem>();
            var recordBag = new ConcurrentBag<ReportRecord>();
            var permBag = new ConcurrentBag<PermissionMapping>();
            var subBag = new ConcurrentBag<SubscriptionRecord>();
            // Per-item discovery failures that must not be mistaken for "this item has none".
            var discoveryWarnings = new ConcurrentBag<(string Path, string Kind, string Error)>();
            var maxParallel = Math.Clamp(_settings.ExtractionMaxParallel, 1, 16);

            await Parallel.ForEachAsync(toAdd, new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct }, async (s, token) =>
            {
                var cid = Guid.NewGuid();
                var item = new CatalogItem
                {
                    Id = cid,
                    RunId = runId,
                    ItemType = s.ItemType,
                    SourcePath = s.Path,
                    SourceItemId = s.Id,
                    Name = s.Name,
                    ParentPath = s.ParentPath ?? "/",
                    SizeBytes = s.SizeBytes,
                    ModifiedUtc = s.ModifiedUtc
                };

                if (s.ItemType is ItemType.Report or ItemType.DataSet or ItemType.DataSource)
                {
                    try
                    {
                        var defBytes = await adapter.GetDefinitionAsync(s.Id, token);
                        if (defBytes.Length > 0)
                        {
                            if (s.ItemType == ItemType.Report)
                            {
                                await _staging.StageOriginalAsync(runId, s.Path, defBytes, token);
                            }
                            var stagedPath = await _staging.StageFileAsync(runId, s.Path, defBytes, token);
                            item.StagedFilePath = stagedPath;
                            item.Hash = Convert.ToHexString(SHA256.HashData(defBytes)).ToLowerInvariant();
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.Log(LogLevel.Warning, EventCodes.DiscSkip, runId,
                            $"Could not download definition for '{s.Path}': {ex.Message}", itemPath: s.Path);
                    }
                }

                catalogBag.Add(item);

                if (s.ItemType == ItemType.Report)
                {
                    var paramCount = 0;
                    try
                    {
                        var paramsList = await adapter.GetParametersAsync(s.Id, token);
                        paramCount = paramsList.Count;
                    }
                    catch (Exception ex)
                    {
                        // Silently recording 0 parameters hid 403s and timeouts, and a report with
                        // prompt parameters then looked like one that had none.
                        discoveryWarnings.Add((s.Path, "parameters", ex.Message));
                    }

                    recordBag.Add(new ReportRecord
                    {
                        CatalogItemId = cid,
                        State = ReportState.Discovered,
                        Bucket = ReportBucket.Clean,
                        ParameterCount = paramCount,
                        IdempotencyKey = UploadLayer.ComputeIdempotencyKey(runId, ItemType.Report, s.Path)
                    });

                    try
                    {
                        var policies = await adapter.GetPoliciesAsync(s.Id, token);
                        foreach (var pol in policies)
                        {
                            permBag.Add(new PermissionMapping
                            {
                                Id = Guid.NewGuid(),
                                RunId = runId,
                                SourcePath = s.Path,
                                Principal = pol.Principal,
                                SourceRole = string.Join(", ", pol.Roles),
                                DestinationRole = string.Join(", ", pol.Roles),
                                MappingStatus = "Discovered"
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        // "No permissions on this item" and "could not read permissions" are
                        // different facts; collapsing them misrepresents the estate's security.
                        discoveryWarnings.Add((s.Path, "permissions", ex.Message));
                    }

                    try
                    {
                        var subs = await adapter.ListSubscriptionsAsync(s.Path, token);
                        foreach (var sub in subs)
                        {
                            subBag.Add(new SubscriptionRecord
                            {
                                Id = Guid.NewGuid(),
                                RunId = runId,
                                ReportPath = s.Path,
                                SubscriptionType = "Standard",
                                DeliveryMethod = sub.DeliveryMethod,
                                Schedule = sub.Schedule,
                                RecipientCount = 0,
                                MigrationPlan = "Review"
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        // An unreadable subscription list must not look like an empty one: the
                        // operator would migrate believing no schedules needed recreating.
                        discoveryWarnings.Add((s.Path, "subscriptions", ex.Message));
                    }
                }
            });

            var catalogItems = catalogBag.ToList();
            await store.AddCatalogItemsAsync(catalogItems, ct);
            foreach (var record in recordBag)
            {
                await store.AddReportRecordAsync(record, ct);
            }
            if (!permBag.IsEmpty) await store.AddPermissionMappingsAsync(permBag, ct);
            if (!subBag.IsEmpty) await store.AddSubscriptionRecordsAsync(subBag, ct);

            run.Status = RunStatus.Discovered;
            await store.UpdateRunAsync(run, ct);

            logger.Log(
                LogLevel.Information,
                "DISC-COMPLETE",
                runId,
                $"Discovery complete. Discovered {catalogItems.Count} items ({catalogItems.Count(i => i.ItemType == ItemType.Report)} reports).",
                step: 2);

            // Surface what could NOT be read. These used to be swallowed, so a 403 or a timeout
            // was indistinguishable from "this report genuinely has no parameters/permissions/
            // subscriptions" — the wrong failure mode for a migration tool.
            if (!discoveryWarnings.IsEmpty)
            {
                foreach (var group in discoveryWarnings.GroupBy(w => w.Kind))
                {
                    var affected = group.Select(w => w.Path).Distinct().ToList();
                    var sample = string.Join(", ", affected.Take(5));
                    var more = affected.Count > 5 ? $" (+{affected.Count - 5} more)" : string.Empty;

                    logger.Log(
                        LogLevel.Warning,
                        "DISC-PARTIAL",
                        runId,
                        $"Could not read {group.Key} for {affected.Count} item(s); they are recorded as empty and may be incomplete. " +
                        $"Affected: {sample}{more}. First error: {Redactor.RedactSecrets(group.First().Error)}",
                        step: 2);
                }
            }
        }
        finally
        {
            execLock.Release();
        }
    }

    public async Task<LocalFolderDiscoverResult> DiscoverLocalFolderAsync(
        Guid runId,
        LocalFolderDiscoverRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            throw new InvalidOperationException("Another discovery or processing task is currently running for this migration run.");
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            return await DiscoverLocalFolderCoreAsync(store, logger, transform, run, request, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    public async Task<LocalFolderDiscoverResult> UploadLocalFolderFilesAsync(
        Guid runId,
        IReadOnlyList<(string RelativePath, byte[] Content)> files,
        string? sourceLabel = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            throw new InvalidOperationException("Another discovery or processing task is currently running for this migration run.");
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            return await UploadLocalFolderFilesCoreAsync(store, logger, transform, run, files, sourceLabel, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    private async Task<LocalFolderDiscoverResult> UploadLocalFolderFilesCoreAsync(
        IMigrationStore store,
        MigrationLogger logger,
        TransformEngine transform,
        MigrationRun run,
        IReadOnlyList<(string RelativePath, byte[] Content)> files,
        string? sourceLabel,
        CancellationToken ct)
    {
        var label = string.IsNullOrWhiteSpace(sourceLabel) ? "Browser Selected Folder" : sourceLabel.Trim();
        await PrepareLocalFolderRunAsync(store, run, label, ct);

        logger.Log(
            LogLevel.Information,
            EventCodes.DiscStart,
            run.Id,
            $"Staging uploaded local RDL folder items ('{label}', {files.Count} file(s)).",
            step: 1);

        var existing = await store.GetCatalogItemsAsync(run.Id, null, ct);
        var known = new HashSet<string>(
            existing.Select(e => $"{(int)e.ItemType}|{e.SourcePath}"),
            StringComparer.OrdinalIgnoreCase);

        var itemsToAdd = new List<CatalogItem>();
        var recordsToAdd = new List<ReportRecord>();
        var invalidFiles = new List<string>();
        var dsCount = 0;
        var dsetCount = 0;
        var reportCount = 0;
        var folderCount = 0;
        var allowedExt = new[] { ".rdl", ".rsds", ".rds", ".rsd" };

        var sanitized = new List<(string SafeRelative, string Extension, byte[] Content)>();
        foreach (var (rawPath, content) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!UploadPathValidator.TryResolve(rawPath, "local-folder-upload", allowedExt, out _, out var pathErr))
            {
                invalidFiles.Add($"{rawPath}: {pathErr}");
                continue;
            }
            if (!TryValidateXmlBytes(content, out var xmlErr))
            {
                invalidFiles.Add($"{rawPath}: {xmlErr}");
                logger.Log(LogLevel.Warning, EventCodes.DiscSkip, run.Id, $"Skipped invalid uploaded XML '{rawPath}': {xmlErr}", itemPath: rawPath);
                continue;
            }

            var normalizedRel = rawPath.Replace('\\', '/').TrimStart('/');
            sanitized.Add((normalizedRel, Path.GetExtension(normalizedRel), content));
        }

        foreach (var entry in sanitized.Where(x => x.Extension.Equals(".rsds", StringComparison.OrdinalIgnoreCase) || x.Extension.Equals(".rds", StringComparison.OrdinalIgnoreCase)))
        {
            var (sourcePath, parentPath, name) = BuildCatalogCoordinatesFromRelative(entry.SafeRelative, string.Empty);
            if (!known.Add($"{(int)ItemType.DataSource}|{sourcePath}")) continue;
            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, entry.Content, ct);
            itemsToAdd.Add(BuildStagedItem(run.Id, ItemType.DataSource, "local-ds", sourcePath, parentPath, name, entry.Content, stagedPath, DateTime.UtcNow));
            dsCount++;
        }

        foreach (var entry in sanitized.Where(x => x.Extension.Equals(".rsd", StringComparison.OrdinalIgnoreCase)))
        {
            var (sourcePath, parentPath, name) = BuildCatalogCoordinatesFromRelative(entry.SafeRelative, string.Empty);
            if (!known.Add($"{(int)ItemType.DataSet}|{sourcePath}")) continue;
            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, entry.Content, ct);
            itemsToAdd.Add(BuildStagedItem(run.Id, ItemType.DataSet, "local-dset", sourcePath, parentPath, name, entry.Content, stagedPath, DateTime.UtcNow));
            dsetCount++;
        }

        foreach (var entry in sanitized.Where(x => x.Extension.Equals(".rdl", StringComparison.OrdinalIgnoreCase)))
        {
            var (sourcePath, parentPath, name) = BuildCatalogCoordinatesFromRelative(entry.SafeRelative, string.Empty);
            EnsureParentFolderCatalogItems(run.Id, parentPath, known, itemsToAdd, ref folderCount);
            if (!known.Add($"{(int)ItemType.Report}|{sourcePath}")) continue;

            await _staging.StageOriginalAsync(run.Id, sourcePath, entry.Content, ct);
            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, entry.Content, ct);
            var item = BuildStagedItem(run.Id, ItemType.Report, "local-rdl", sourcePath, parentPath, name, entry.Content, stagedPath, DateTime.UtcNow);
            itemsToAdd.Add(item);
            recordsToAdd.Add(new ReportRecord
            {
                CatalogItemId = item.Id,
                State = ReportState.Discovered,
                Bucket = ReportBucket.Clean,
                IdempotencyKey = UploadLayer.ComputeIdempotencyKey(run.Id, ItemType.Report, sourcePath)
            });
            reportCount++;
        }

        return await CommitLocalStagingAsync(
            store, logger, transform, run, existing, itemsToAdd, recordsToAdd, invalidFiles,
            label, null, null, dsCount, dsetCount, reportCount, folderCount, ct);
    }

    private static async Task PrepareLocalFolderRunAsync(IMigrationStore store, MigrationRun run, string sourceLabel, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(run.Name)
            || run.Name.Contains("SSRS", StringComparison.OrdinalIgnoreCase)
            || string.Equals(run.Name, "Migration Run", StringComparison.OrdinalIgnoreCase))
        {
            run.Name = "Local .RDL Folder";
        }
        run.SourceKind = SourceKind.LocalRdlFolder;
        run.SourceFolderPath = sourceLabel;
        run.SourceServerUrl = sourceLabel;
        run.SourceVersion = "Local .RDL Folder";
        run.Status = RunStatus.Connected;
        run.CurrentStep = 2;
        await store.UpdateRunAsync(run, ct);
    }

    private static CatalogItem BuildStagedItem(
        Guid runId,
        ItemType itemType,
        string idPrefix,
        string sourcePath,
        string parentPath,
        string name,
        byte[] bytes,
        string stagedPath,
        DateTime modifiedUtc) => new()
    {
        Id = Guid.NewGuid(),
        RunId = runId,
        ItemType = itemType,
        SourcePath = sourcePath,
        SourceItemId = $"{idPrefix}:{sourcePath}",
        Name = name,
        ParentPath = parentPath,
        SizeBytes = bytes.Length,
        ModifiedUtc = modifiedUtc,
        StagedFilePath = stagedPath,
        Hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    };

    private async Task<LocalFolderDiscoverResult> CommitLocalStagingAsync(
        IMigrationStore store,
        MigrationLogger logger,
        TransformEngine transform,
        MigrationRun run,
        IReadOnlyList<CatalogItem> existing,
        List<CatalogItem> itemsToAdd,
        List<ReportRecord> recordsToAdd,
        List<string> invalidFiles,
        string reportFolder,
        string? dsFolder,
        string? dsetFolder,
        int dsCount,
        int dsetCount,
        int reportCount,
        int folderCount,
        CancellationToken ct)
    {
        var totalStagedReports = existing.Count(i => i.ItemType == ItemType.Report) + reportCount;
        if (totalStagedReports == 0)
        {
            run.Status = RunStatus.Draft;
            run.CurrentStep = 1;
            await store.UpdateRunAsync(run, ct);

            var msg = invalidFiles.Count > 0
                ? $"No valid .rdl files were found in '{reportFolder}' ({invalidFiles.Count} file(s) failed validation)."
                : $"No .rdl files were found in '{reportFolder}'.";

            return new LocalFolderDiscoverResult
            {
                Success = false,
                RunId = run.Id,
                ReportFolder = reportFolder,
                DataSourceFolder = dsFolder,
                DataSetFolder = dsetFolder,
                InvalidFiles = invalidFiles,
                Message = msg
            };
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
        await store.UpdateRunAsync(run, ct);

        logger.Log(
            LogLevel.Information,
            "DISC-COMPLETE",
            run.Id,
            $"Local folder scan complete. Staged {reportCount} report(s), {dsCount} data source(s), {dsetCount} dataset(s).",
            step: 2);

        await RunCheckCoreAsync(store, logger, transform, run, ct);

        return new LocalFolderDiscoverResult
        {
            Success = true,
            RunId = run.Id,
            ReportFolder = reportFolder,
            DataSourceFolder = dsFolder,
            DataSetFolder = dsetFolder,
            DiscoveredReports = totalStagedReports,
            DiscoveredDataSources = existing.Count(i => i.ItemType == ItemType.DataSource) + dsCount,
            DiscoveredDataSets = existing.Count(i => i.ItemType == ItemType.DataSet) + dsetCount,
            DiscoveredFolders = existing.Count(i => i.ItemType == ItemType.Folder) + folderCount,
            InvalidFiles = invalidFiles,
            Message = $"Staged {totalStagedReports} report(s) from '{reportFolder}' and completed compatibility assessment."
        };
    }

    private async Task<LocalFolderDiscoverResult> DiscoverLocalFolderCoreAsync(
        IMigrationStore store,
        MigrationLogger logger,
        TransformEngine transform,
        MigrationRun run,
        LocalFolderDiscoverRequest request,
        CancellationToken ct)
    {
        var reportFolder = !string.IsNullOrWhiteSpace(request.ReportFolder)
            ? request.ReportFolder
            : request.FolderPath ?? string.Empty;

        var validatedReportFolder = LocalFolderGuard.ValidateFolderPath(
            reportFolder,
            nameof(request.ReportFolder),
            _settings.AllowedLocalFolderRoots);
        if (!Directory.Exists(validatedReportFolder))
        {
            throw new DirectoryNotFoundException($"Report folder '{validatedReportFolder}' does not exist.");
        }

        string? validatedDsFolder = null;
        if (!string.IsNullOrWhiteSpace(request.DataSourceFolder))
        {
            validatedDsFolder = LocalFolderGuard.ValidateFolderPath(
                request.DataSourceFolder,
                nameof(request.DataSourceFolder),
                _settings.AllowedLocalFolderRoots);
            if (!Directory.Exists(validatedDsFolder))
            {
                throw new DirectoryNotFoundException($"DataSource folder '{validatedDsFolder}' does not exist.");
            }
        }
        else
        {
            validatedDsFolder = FindAllowedSiblingFolder(validatedReportFolder, "Datasources", "DataSources");
        }

        string? validatedDsetFolder = null;
        if (!string.IsNullOrWhiteSpace(request.DataSetFolder))
        {
            validatedDsetFolder = LocalFolderGuard.ValidateFolderPath(
                request.DataSetFolder,
                nameof(request.DataSetFolder),
                _settings.AllowedLocalFolderRoots);
            if (!Directory.Exists(validatedDsetFolder))
            {
                throw new DirectoryNotFoundException($"DataSet folder '{validatedDsetFolder}' does not exist.");
            }
        }
        else
        {
            validatedDsetFolder = FindAllowedSiblingFolder(validatedReportFolder, "Datasets", "DataSets");
        }

        await PrepareLocalFolderRunAsync(store, run, validatedReportFolder, ct);

        logger.Log(
            LogLevel.Information,
            EventCodes.DiscStart,
            run.Id,
            $"Scanning local RDL folder '{validatedReportFolder}' (recursive={request.Recursive}).",
            step: 1);

        var searchOption = request.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var existing = await store.GetCatalogItemsAsync(run.Id, null, ct);
        var known = new HashSet<string>(
            existing.Select(e => $"{(int)e.ItemType}|{e.SourcePath}"),
            StringComparer.OrdinalIgnoreCase);

        var itemsToAdd = new List<CatalogItem>();
        var recordsToAdd = new List<ReportRecord>();
        var invalidFiles = new List<string>();
        var dsCount = 0;
        var dsetCount = 0;
        var reportCount = 0;
        var folderCount = 0;

        // 1. DataSources (*.rsds / *.rds) from dedicated/sibling folder and co-located inside reportFolder
        var dsCandidates = new List<(string Root, string FilePath, string Prefix)>();
        if (validatedDsFolder != null)
        {
            foreach (var f in EnumerateFilesByExtensions(validatedDsFolder, SearchOption.AllDirectories, ".rsds", ".rds"))
            {
                dsCandidates.Add((validatedDsFolder, f, "/DataSources"));
            }
        }
        foreach (var f in EnumerateFilesByExtensions(validatedReportFolder, searchOption, ".rsds", ".rds"))
        {
            dsCandidates.Add((validatedReportFolder, f, string.Empty));
        }

        foreach (var (root, filePath, prefix) in dsCandidates.DistinctBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReadValidatedXml(filePath, out var bytes, out var xmlError))
            {
                invalidFiles.Add($"{Path.GetFileName(filePath)}: {xmlError}");
                logger.Log(LogLevel.Warning, EventCodes.DiscSkip, run.Id, $"Skipped invalid data source '{filePath}': {xmlError}", itemPath: filePath);
                continue;
            }

            var (sourcePath, parentPath, name) = BuildCatalogCoordinates(root, filePath, prefix);
            if (!known.Add($"{(int)ItemType.DataSource}|{sourcePath}")) continue;

            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, bytes, ct);
            itemsToAdd.Add(new CatalogItem
            {
                Id = Guid.NewGuid(),
                RunId = run.Id,
                ItemType = ItemType.DataSource,
                SourcePath = sourcePath,
                SourceItemId = $"local-ds:{sourcePath}",
                Name = name,
                ParentPath = parentPath,
                SizeBytes = bytes.Length,
                ModifiedUtc = File.GetLastWriteTimeUtc(filePath),
                StagedFilePath = stagedPath,
                Hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            });
            dsCount++;
        }

        // 2. Shared DataSets (*.rsd) from dedicated/sibling folder and co-located inside reportFolder
        var dsetCandidates = new List<(string Root, string FilePath, string Prefix)>();
        if (validatedDsetFolder != null)
        {
            foreach (var f in EnumerateFilesByExtensions(validatedDsetFolder, SearchOption.AllDirectories, ".rsd"))
            {
                dsetCandidates.Add((validatedDsetFolder, f, "/DataSets"));
            }
        }
        foreach (var f in EnumerateFilesByExtensions(validatedReportFolder, searchOption, ".rsd"))
        {
            dsetCandidates.Add((validatedReportFolder, f, string.Empty));
        }

        foreach (var (root, filePath, prefix) in dsetCandidates.DistinctBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReadValidatedXml(filePath, out var bytes, out var xmlError))
            {
                invalidFiles.Add($"{Path.GetFileName(filePath)}: {xmlError}");
                logger.Log(LogLevel.Warning, EventCodes.DiscSkip, run.Id, $"Skipped invalid dataset '{filePath}': {xmlError}", itemPath: filePath);
                continue;
            }

            var (sourcePath, parentPath, name) = BuildCatalogCoordinates(root, filePath, prefix);
            if (!known.Add($"{(int)ItemType.DataSet}|{sourcePath}")) continue;

            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, bytes, ct);
            itemsToAdd.Add(new CatalogItem
            {
                Id = Guid.NewGuid(),
                RunId = run.Id,
                ItemType = ItemType.DataSet,
                SourcePath = sourcePath,
                SourceItemId = $"local-dset:{sourcePath}",
                Name = name,
                ParentPath = parentPath,
                SizeBytes = bytes.Length,
                ModifiedUtc = File.GetLastWriteTimeUtc(filePath),
                StagedFilePath = stagedPath,
                Hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            });
            dsetCount++;
        }

        // 3. Reports (*.rdl) + category subfolders
        var rdlFiles = EnumerateFilesByExtensions(validatedReportFolder, searchOption, ".rdl").ToList();
        foreach (var filePath in rdlFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReadValidatedXml(filePath, out var bytes, out var xmlError))
            {
                invalidFiles.Add($"{Path.GetFileName(filePath)}: {xmlError}");
                logger.Log(LogLevel.Warning, EventCodes.DiscSkip, run.Id, $"Skipped invalid RDL '{filePath}': {xmlError}", itemPath: filePath);
                continue;
            }

            var (sourcePath, parentPath, name) = BuildCatalogCoordinates(validatedReportFolder, filePath, string.Empty);
            EnsureParentFolderCatalogItems(run.Id, parentPath, known, itemsToAdd, ref folderCount);

            if (!known.Add($"{(int)ItemType.Report}|{sourcePath}")) continue;

            await _staging.StageOriginalAsync(run.Id, sourcePath, bytes, ct);
            var stagedPath = await _staging.StageFileAsync(run.Id, sourcePath, bytes, ct);
            var cid = Guid.NewGuid();
            itemsToAdd.Add(new CatalogItem
            {
                Id = cid,
                RunId = run.Id,
                ItemType = ItemType.Report,
                SourcePath = sourcePath,
                SourceItemId = $"local-rdl:{sourcePath}",
                Name = name,
                ParentPath = parentPath,
                SizeBytes = bytes.Length,
                ModifiedUtc = File.GetLastWriteTimeUtc(filePath),
                StagedFilePath = stagedPath,
                Hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            });
            recordsToAdd.Add(new ReportRecord
            {
                CatalogItemId = cid,
                State = ReportState.Discovered,
                Bucket = ReportBucket.Clean,
                IdempotencyKey = UploadLayer.ComputeIdempotencyKey(run.Id, ItemType.Report, sourcePath)
            });
            reportCount++;
        }

        return await CommitLocalStagingAsync(
            store, logger, transform, run, existing, itemsToAdd, recordsToAdd, invalidFiles,
            validatedReportFolder, validatedDsFolder, validatedDsetFolder, dsCount, dsetCount, reportCount, folderCount, ct);
    }

    private string? FindAllowedSiblingFolder(string reportFolder, params string[] names)
    {
        var parent = Directory.GetParent(reportFolder)?.FullName;
        if (string.IsNullOrEmpty(parent)) return null;

        foreach (var name in names)
        {
            var candidate = Path.Combine(parent, name);
            if (Directory.Exists(candidate)
                && LocalFolderGuard.TryValidateFolderPath(candidate, _settings.AllowedLocalFolderRoots, out var validated, out _))
            {
                return validated;
            }
        }
        return null;
    }

    private static IEnumerable<string> EnumerateFilesByExtensions(
        string rootFolder,
        SearchOption searchOption,
        params string[] extensions)
    {
        var extSet = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(rootFolder, "*", searchOption)
            .Where(f => extSet.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    private bool TryReadValidatedXml(string filePath, out byte[] bytes, out string error)
    {
        bytes = Array.Empty<byte>();
        error = string.Empty;
        try
        {
            var linkTarget = File.ResolveLinkTarget(filePath, returnFinalTarget: true);
            if (linkTarget != null)
            {
                LocalFolderGuard.ValidateFolderPath(linkTarget.FullName, "resolvedTarget", _settings.AllowedLocalFolderRoots);
            }

            bytes = File.ReadAllBytes(filePath);
            return TryValidateXmlBytes(bytes, out error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryValidateXmlBytes(byte[] bytes, out string error)
    {
        error = string.Empty;
        if (bytes.Length == 0)
        {
            error = "File is empty.";
            return false;
        }

        try
        {
            // Enforce XXE-prohibited XML parsing before staging into the run catalog.
            SafeXml.LoadBytes(bytes);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static (string SourcePath, string ParentPath, string Name) BuildCatalogCoordinates(
        string rootFolder,
        string filePath,
        string prefix)
    {
        var rel = Path.GetRelativePath(rootFolder, filePath).Replace('\\', '/');
        return BuildCatalogCoordinatesFromRelative(rel, prefix);
    }

    private static (string SourcePath, string ParentPath, string Name) BuildCatalogCoordinatesFromRelative(
        string rel,
        string prefix)
    {
        var normalizedRel = rel.Replace('\\', '/').TrimStart('/');
        var ext = Path.GetExtension(normalizedRel);
        var relNoExt = string.IsNullOrEmpty(ext) ? normalizedRel : normalizedRel[..^ext.Length];
        var combined = string.IsNullOrEmpty(prefix)
            ? "/" + relNoExt.TrimStart('/')
            : prefix.TrimEnd('/') + "/" + relNoExt.TrimStart('/');

        var lastSlash = combined.LastIndexOf('/');
        var parentPath = lastSlash <= 0 ? "/" : combined[..lastSlash];
        var name = combined[(lastSlash + 1)..];
        return (combined, parentPath, name);
    }

    private static void EnsureParentFolderCatalogItems(
        Guid runId,
        string parentPath,
        HashSet<string> known,
        List<CatalogItem> itemsToAdd,
        ref int folderCount)
    {
        if (string.IsNullOrWhiteSpace(parentPath) || parentPath == "/") return;

        var segments = parentPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        foreach (var seg in segments)
        {
            var parent = string.IsNullOrEmpty(current) ? "/" : current;
            current = string.IsNullOrEmpty(current) ? $"/{seg}" : $"{current}/{seg}";
            if (!known.Add($"{(int)ItemType.Folder}|{current}")) continue;

            itemsToAdd.Add(new CatalogItem
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                ItemType = ItemType.Folder,
                SourcePath = current,
                SourceItemId = $"local-dir:{current}",
                Name = seg,
                ParentPath = parent,
                SizeBytes = 0,
                ModifiedUtc = DateTime.UtcNow
            });
            folderCount++;
        }
    }

    public async Task StartCheckAsync(Guid runId, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var transform = scope.ServiceProvider.GetRequiredService<TransformEngine>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            await RunCheckCoreAsync(store, logger, transform, run, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    private async Task RunCheckCoreAsync(
        IMigrationStore store,
        MigrationLogger logger,
        TransformEngine transform,
        MigrationRun run,
        CancellationToken ct)
    {
        var runId = run.Id;
        run.CurrentStep = 3;
        await store.UpdateRunAsync(run, ct);

        logger.Log(LogLevel.Information, "XFRM-START", runId, "Starting transformation and compatibility check.", step: 3);

        var allItems = await store.GetCatalogItemsAsync(runId, null, ct);
        var dsMap = allItems
            .Where(i => i.ItemType == ItemType.DataSource)
            .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);
        var dsetMap = allItems
            .Where(i => i.ItemType == ItemType.DataSet)
            .ToDictionary(i => i.SourcePath, i => i.Name, StringComparer.OrdinalIgnoreCase);

        var reports = allItems.Where(i => i.ItemType == ItemType.Report).ToList();

        foreach (var report in reports)
        {
            var record = await store.GetReportRecordAsync(report.Id, ct);
            if (record == null) continue;

            // Read unmodified original if available, so re-running check is idempotent
            var origPath = _staging.ResolveOriginalPath(runId, report.SourcePath);
            var readPath = origPath ?? report.StagedFilePath;
            if (string.IsNullOrEmpty(readPath) || !File.Exists(readPath))
            {
                continue;
            }

            var content = await _staging.ReadStagedFileAsync(readPath, ct);
            if (origPath == null)
            {
                await _staging.StageOriginalAsync(runId, report.SourcePath, content, ct);
            }

            var xfrm = transform.TransformAndClassify(report.Id, content, dsMap, dsetMap);

            record.Bucket = xfrm.Bucket;
            record.BlockReasonCode = xfrm.BlockReasonCode;
            record.RdlSchemaVersion = xfrm.SchemaVersion;
            record.FeatureTags = xfrm.FeatureTags.Count > 0 ? string.Join(",", xfrm.FeatureTags) : null;
            record.ParameterCount = xfrm.ParameterCount > 0 ? xfrm.ParameterCount : record.ParameterCount;
            record.DataSourceRefs = xfrm.DataSourceNames.Count > 0 ? JsonSerializer.Serialize(xfrm.DataSourceNames) : null;
            record.DataSetRefs = xfrm.SharedDataSetReferences.Count > 0 ? JsonSerializer.Serialize(xfrm.SharedDataSetReferences) : null;
            if (xfrm.Bucket == ReportBucket.Blocked)
            {
                if (record.State != ReportState.Blocked)
                {
                    if (ReportStateMachine.CanTransition(record.State, ReportState.Blocked))
                    {
                        ReportStateMachine.Transition(record, ReportState.Blocked);
                    }
                    else
                    {
                        ReportStateMachine.Transition(record, ReportState.Analysed);
                        ReportStateMachine.Transition(record, ReportState.Blocked);
                    }
                }
            }
            else
            {
                ReportStateMachine.Transition(record, ReportState.Analysed);
            }

            MigrationMetrics.ClassificationTotal.Add(1, new KeyValuePair<string, object?>("bucket", xfrm.Bucket.ToString()));

            foreach (var act in xfrm.Actions)
            {
                await store.AddTransformActionAsync(act, ct);
            }

            await store.UpdateReportRecordAsync(record, ct);

            if (xfrm.RewrittenBytes.Length > 0)
            {
                await _staging.StageFileAsync(runId, report.SourcePath, xfrm.RewrittenBytes, ct);
            }
        }

        run.Status = RunStatus.Analysed;
        await store.UpdateRunAsync(run, ct);

        logger.Log(LogLevel.Information, "XFRM-COMPLETE", runId, "Transformation check complete.", step: 3);
    }

    public async Task StartConversionAsync(Guid runId, CrystalConvertOverrides? overrides = null, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var crystalService = scope.ServiceProvider.GetRequiredService<ICrystalConversionService>();
            await crystalService.ConvertCrystalRunAsync(runId, overrides?.ReportIds, overrides, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    /// <summary>
    /// Converts a Word or PowerPoint upload run to RDL through the out-of-process Office workers.
    /// Takes the same per-run execution lock as every other long-running phase, so a run never
    /// converts twice concurrently.
    /// </summary>
    public async Task StartOfficeConversionAsync(
        Guid runId,
        IReadOnlyCollection<Guid>? reportIds = null,
        CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var officeService = scope.ServiceProvider.GetRequiredService<IOfficeConversionService>();
            await officeService.ConvertOfficeRunAsync(runId, reportIds, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    public async Task<int> ReclassifyRunAsync(Guid runId, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        await execLock.WaitAsync(ct);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var crystalService = scope.ServiceProvider.GetRequiredService<ICrystalConversionService>();
            return await crystalService.ReclassifyRunAsync(runId, ct);
        }
        finally
        {
            execLock.Release();
        }
    }

    public Task StartUploadAsync(Guid runId, CancellationToken ct = default) =>
        StartUploadAsync(runId, conflictPolicy: null, ct);

    public async Task StartUploadAsync(Guid runId, string? conflictPolicy, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            _pausedRuns[runId] = false;
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var upload = scope.ServiceProvider.GetRequiredService<UploadLayer>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            var previousStatus = run.Status;

            // The destination is whatever the operator connected to in Step 1, and nothing else.
            //
            // This used to read `run.DestinationServerUrl` with a fallback to `run.SourceServerUrl`,
            // so a run with no destination connected aimed the entire upload at the read-only SSRS
            // source: it POSTed category, data-source and report creation calls at it and collected
            // an IIS 404 for every one. Writing to the source server is the one thing this product
            // must never do (AGENTS.md invariant 1), and those requests only failed because SSRS has
            // no such API — not because anything stopped them. A fallback that silently picks a
            // DIFFERENT SERVER cannot be right, so an unconnected destination stops the upload here
            // with something the operator can act on.
            if (string.IsNullOrWhiteSpace(run.DestinationServerUrl))
            {
                logger.Log(LogLevel.Error, "UPLD-FAIL", runId,
                    "No Bold Reports server is connected for this run. Connect the target server in " +
                    "Step 1 and try again. The upload does not fall back to the source server.", step: 5);
                return;
            }

            var token = _credStore.GetDestinationToken();
            if (string.IsNullOrWhiteSpace(token))
            {
                logger.Log(LogLevel.Error, "UPLD-FAIL", runId,
                    "The Bold Reports session for this run has no token. Re-connect the target server " +
                    "in Step 1 and try again.", step: 5);
                return;
            }

            run.Status = RunStatus.Uploading;
            run.CurrentStep = 5;
            await store.UpdateRunAsync(run, ct);

            var policy = Upload.UploadLayer.ParseConflictPolicy(conflictPolicy ?? _settings.UploadConflictPolicy);
            logger.Log(LogLevel.Information, "UPLD-STAGE", runId, $"Starting 4-stage upload to Bold Reports Server (conflict policy: {policy}).", step: 5);

            using var destClient = new DestinationClient(run.DestinationServerUrl, token);

            try
            {
                var result = await upload.UploadEstateAsync(runId, destClient, () => _pausedRuns.TryGetValue(runId, out var p) && p, policy, ct);

                // A paused run is NOT a completed run: leaving it in Uploading keeps the cutover
                // gates honest and lets ResumeRun pick the remaining items back up.
                if (result.Paused)
                {
                    run.Status = RunStatus.Uploading;
                    await store.UpdateRunAsync(run, ct);
                    logger.Log(LogLevel.Warning, "UPLD-PAUSED", runId,
                        $"Upload paused by operator after {result.UploadedCount} item(s). Run remains in Uploading until resumed.", step: 5);
                }
                else
                {
                    run.Status = RunStatus.Uploaded;
                    await store.UpdateRunAsync(run, ct);
                }
            }
            catch
            {
                run.Status = previousStatus;
                await store.UpdateRunAsync(run, CancellationToken.None);
                throw;
            }
        }
        finally
        {
            execLock.Release();
        }
    }

    public async Task StartValidationAsync(Guid runId, CancellationToken ct = default)
    {
        var execLock = GetExecutionLock(runId);
        if (!await execLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
            var validation = scope.ServiceProvider.GetRequiredService<ValidationEngine>();

            var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
            var previousStatus = run.Status;
            run.Status = RunStatus.Validating;
            run.CurrentStep = 4;
            await store.UpdateRunAsync(run, ct);

            logger.Log(LogLevel.Information, "VALD-START", runId, "Starting verification pass on staged reports and SSRS source.", step: 4);

            var cred = _credStore.GetSourceCredential(runId.ToString());
            var adapter = SourceAdapterFactory.Create(run.SourceServerUrl, run.SourceApi, cred);
            using var adapterScope = adapter as IDisposable;
            var reports = await store.GetCatalogItemsAsync(runId, ItemType.Report, ct);

            var destToken = _credStore.GetDestinationToken();
            using var destClient = !string.IsNullOrEmpty(run.DestinationServerUrl) && !string.IsNullOrEmpty(destToken)
                ? new DestinationClient(run.DestinationServerUrl, destToken)
                : null;

            var stagedRenderer = scope.ServiceProvider.GetService<IStagedReportRenderer>();

            try
            {
                foreach (var r in reports)
                {
                    var record = await store.GetReportRecordAsync(r.Id, ct);
                    if (record == null || record.State == ReportState.Blocked || record.State == ReportState.Excluded) continue;

                    await validation.ValidateReportAsync(runId, r, record, adapter, destClient, stagedRenderer, ct);
                }

                run.Status = RunStatus.Validated;
                await store.UpdateRunAsync(run, ct);
            }
            catch
            {
                run.Status = previousStatus;
                await store.UpdateRunAsync(run, CancellationToken.None);
                throw;
            }
        }
        finally
        {
            execLock.Release();
        }
    }

    public async Task RetryFailedItemsAsync(Guid runId, CancellationToken ct = default)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
            var failedReports = await store.GetReportRecordsAsync(runId, ReportState.UploadFailed, ct: ct);
            foreach (var r in failedReports)
            {
                ReportStateMachine.Transition(r, ReportState.Queued);
                await store.UpdateReportRecordAsync(r, ct);
            }
        }

        await StartUploadAsync(runId, ct);
    }

    public async Task CompleteCutoverAsync(Guid runId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

        var run = await store.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException("Run not found.");
        run.Status = RunStatus.CutOver;
        run.CurrentStep = 6;
        await store.UpdateRunAsync(run, ct);

        if (_settings.StagingDeleteOnClose)
        {
            await _staging.DeleteRunStagingAsync(runId, ct);
            CleanupDesignerCache();
        }

        _credStore.ClearRunCredentials();
        MigrationMetrics.RunsTotal.Add(1, new KeyValuePair<string, object?>("event", "complete"));
        logger.Log(LogLevel.Information, "RUN-COMPLETE", runId, "SSRS cutover confirmed. Migration complete.", step: 6);
    }

    public async Task AbandonRunAsync(Guid runId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var logger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();

        var run = await store.GetRunAsync(runId, ct);
        if (run != null)
        {
            run.Status = RunStatus.Abandoned;
            await store.UpdateRunAsync(run, ct);
            await _staging.DeleteRunStagingAsync(runId, ct);
            CleanupDesignerCache();
            _credStore.ClearRunCredentials();
            logger.Log(LogLevel.Warning, "RUN-ABANDON", runId, "Migration run abandoned by user.");
        }
    }

    private void CleanupDesignerCache()
    {
        try
        {
            var cacheDir = Path.Combine(Path.GetDirectoryName(_staging.GetRunStagingPath(Guid.Empty))!, "_designer-cache");
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
        catch { }
    }
}
