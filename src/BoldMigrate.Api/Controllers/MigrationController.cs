using System.Net;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Api.Hosting;
using BoldMigrate.Api.Preview;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Dto;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Core.StateMachine;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.DeltaSync;
using BoldMigrate.Engine.ExpressionTester;
using BoldMigrate.Engine.LocalFolder;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Orchestrator;
using BoldMigrate.Engine.Preview;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.SourceAdapters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BoldMigrate.Api.Controllers;

[ApiController]
[Route("api/migration")]
public class MigrationController : ControllerBase
{
    private readonly IMigrationOrchestrator _orchestrator;
    private readonly IMigrationStore _store;
    private readonly ICredentialStore _credStore;
    private readonly MigrationLogger _logger;
    private readonly DeltaSyncEngine _deltaSync;
    private readonly LocalFolderMigrationService _localFolderService;
    private readonly ExpressionTesterEngine _expressionTester;
    private readonly IStagingStore _staging;
    private readonly BoldMigrate.Core.Configuration.MigrationSettings _settings;
    private readonly BoldMigrate.Engine.Validation.RenderValidationEngine _renderValidation;
    private readonly IStagedReportRenderer _stagedRenderer;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICrystalConversionService _crystalConversion;
    private readonly CrystalExportService _crystalExports;
    private readonly IOfficeConversionService _officeConversion;
    private readonly BoldMigrate.Engine.Ai.AiProviderFactory _aiVisual;
    private readonly BoldMigrate.Engine.Ai.AiVisualValidator _aiVisualValidator;
    private readonly BoldMigrate.Engine.Ai.AiRdlRestructurer _aiRestructurer;
    private readonly BoldMigrate.Engine.Ai.IRdlVerificationGate _verificationGate;
    private readonly BoldMigrate.Engine.Support.SupportBundleBuilder _supportBundles;
    private readonly BoldMigrate.Engine.Support.SupportMailService _supportMail;
    private readonly BoldMigrate.Engine.Support.SupportMailClientService _supportMailClient;

    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;

    public MigrationController(
        IMigrationOrchestrator orchestrator,
        IMigrationStore store,
        ICredentialStore credStore,
        MigrationLogger logger,
        DeltaSyncEngine deltaSync,
        LocalFolderMigrationService localFolderService,
        ExpressionTesterEngine expressionTester,
        IStagingStore staging,
        BoldMigrate.Core.Configuration.MigrationSettings settings,
        BoldMigrate.Engine.Validation.RenderValidationEngine renderValidation,
        IStagedReportRenderer stagedRenderer,
        IServiceScopeFactory scopeFactory,
        ICrystalConversionService crystalConversion,
        CrystalExportService crystalExports,
        IOfficeConversionService officeConversion,
        BoldMigrate.Engine.Ai.AiProviderFactory aiVisual,
        BoldMigrate.Engine.Ai.AiVisualValidator aiVisualValidator,
        BoldMigrate.Engine.Ai.AiRdlRestructurer aiRestructurer,
        BoldMigrate.Engine.Ai.IRdlVerificationGate verificationGate,
        BoldMigrate.Engine.Support.SupportBundleBuilder supportBundles,
        BoldMigrate.Engine.Support.SupportMailService supportMail,
        BoldMigrate.Engine.Support.SupportMailClientService supportMailClient,
        Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
    {
        _cache = cache;
        _aiVisual = aiVisual;
        _aiVisualValidator = aiVisualValidator;
        _aiRestructurer = aiRestructurer;
        _verificationGate = verificationGate;
        _supportBundles = supportBundles;
        _supportMail = supportMail;
        _supportMailClient = supportMailClient;
        _orchestrator = orchestrator;
        _store = store;
        _credStore = credStore;
        _logger = logger;
        _deltaSync = deltaSync;
        _localFolderService = localFolderService;
        _expressionTester = expressionTester;
        _staging = staging;
        _settings = settings;
        _renderValidation = renderValidation;
        _stagedRenderer = stagedRenderer;
        _scopeFactory = scopeFactory;
        _crystalConversion = crystalConversion;
        _crystalExports = crystalExports;
        _officeConversion = officeConversion;
    }

    [HttpPost("runs")]
    public async Task<IActionResult> CreateOrGetRun([FromBody] CreateRunRequest req, CancellationToken ct)
    {
        if (req.ForceNew)
        {
            var current = await _orchestrator.GetActiveRunAsync(ct);
            if (current != null)
            {
                await _orchestrator.AbandonRunAsync(current.Id, ct);
            }
        }

        var kind = req.SourceKind ?? SourceKind.SsrsRest;
        var defaultName = kind switch
        {
            SourceKind.CrystalFolder or SourceKind.CrystalUpload => "Crystal Reports Migration",
            SourceKind.WordUpload or SourceKind.PowerPointUpload => OfficeConversionService.DisplayNameFor(kind),
            SourceKind.LocalRdlFolder => "Local .RDL Folder",
            _ => "SSRS Migration"
        };
        var defaultUrl = kind switch
        {
            SourceKind.CrystalFolder or SourceKind.LocalRdlFolder => string.Empty,
            SourceKind.CrystalUpload => "uploaded-crystal-reports",
            SourceKind.WordUpload or SourceKind.PowerPointUpload => OfficeConversionService.SourceServerLabelFor(kind),
            _ => "http://localhost/ReportServer"
        };

        var run = await _orchestrator.CreateOrGetActiveRunAsync(req.Name ?? defaultName, req.SourceUrl ?? defaultUrl, kind, ct);
        return Ok(run);
    }

    [HttpPut("runs/{id:guid}/credential-mode")]
    public async Task<IActionResult> SetCredentialMode(Guid id, [FromBody] CredentialModeRequest req, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (!Enum.TryParse<CredentialMode>(req.CredentialMode, ignoreCase: true, out var mode))
        {
            return BadRequest(new { message = $"Unsupported credential mode '{req.CredentialMode}'. Use InMemory or DpapiLocal." });
        }

        if (mode == CredentialMode.ExternalVault)
        {
            return BadRequest(new { message = "ExternalVault mode requires external KMS/KeyVault integration, which is not configured in this environment. Use InMemory or DpapiLocal." });
        }

        _credStore.SetMode(mode);
        run.CredentialMode = mode;
        await _store.UpdateRunAsync(run, ct);
        _logger.Log(LogLevel.Information, "CRED-MODE", id, $"Credential storage mode set to {mode}.");
        return Ok(new { success = true, credentialMode = mode.ToString() });
    }

    [HttpGet("runs/{id:guid}/permissions")]
    public async Task<IActionResult> GetPermissions(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        return Ok(await _store.GetPermissionMappingsAsync(id, ct));
    }

    [HttpGet("runs/{id:guid}/subscriptions")]
    public async Task<IActionResult> GetSubscriptions(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        return Ok(await _store.GetSubscriptionRecordsAsync(id, ct));
    }

    [HttpGet("runs/{id:guid}")]
    public async Task<IActionResult> GetRun(Guid id, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(id, ct);
        if (run == null) return NotFound();
        return Ok(run);
    }

    [HttpGet("active-run")]
    public async Task<IActionResult> GetActiveRun(CancellationToken ct)
    {
        var run = await _orchestrator.GetActiveRunAsync(ct);
        return Ok(run);
    }

    [HttpPost("runs/{id:guid}/connect")]
    public async Task<IActionResult> TestConnect(Guid id, [FromBody] ConnectRequest req, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.CredentialMode) &&
            Enum.TryParse<CredentialMode>(req.CredentialMode, ignoreCase: true, out var requestedMode) &&
            requestedMode != CredentialMode.ExternalVault)
        {
            _credStore.SetMode(requestedMode);
            run.CredentialMode = requestedMode;
        }

        if (string.IsNullOrWhiteSpace(req.SourceUrl))
        {
            return BadRequest(new { success = false, errorCode = ErrorCatalogue.Src001, message = "SSRS Report Server URL is required." });
        }

        var isBasicOverPlainHttp = string.Equals(req.AuthMode, "Basic", StringComparison.OrdinalIgnoreCase) &&
                                   Uri.TryCreate(req.SourceUrl, UriKind.Absolute, out var rawUri) &&
                                   rawUri.Scheme == Uri.UriSchemeHttp &&
                                   !rawUri.IsLoopback;
        if (isBasicOverPlainHttp)
        {
            var msg = ErrorCatalogue.FormatMessage(ErrorCatalogue.Src007);
            _logger.Log(LogLevel.Warning, ErrorCatalogue.Src007, id, msg);
            return BadRequest(new { success = false, errorCode = ErrorCatalogue.Src007, message = msg });
        }

        NetworkCredential? cred = null;
        var isIntegrated = string.Equals(req.AuthMode, "Integrated", StringComparison.OrdinalIgnoreCase) ||
                           (string.IsNullOrEmpty(req.Username) && string.IsNullOrEmpty(req.Password));

        if (!isIntegrated && !string.IsNullOrEmpty(req.Username) && !string.IsNullOrEmpty(req.Password))
        {
            if (req.Username.Contains('\\'))
            {
                var parts = req.Username.Split('\\', 2);
                cred = new NetworkCredential(parts[1], req.Password, parts[0]);
            }
            else if (req.Username.Contains('@'))
            {
                var parts = req.Username.Split('@', 2);
                cred = new NetworkCredential(parts[0], req.Password, parts[1]);
            }
            else
            {
                cred = new NetworkCredential(req.Username, req.Password);
            }
            _credStore.SetSourceCredential(id.ToString(), cred);
        }

        string resolvedUrl;
        ISourceCatalog? adapter;
        SourceApi api;
        SourceProbeResult probe;
        try
        {
            resolvedUrl = BoldMigrate.Core.Common.HostResolver.Resolve(req.SourceUrl);
            (adapter, api, probe) = await SourceAdapterFactory.CreateAndProbeWithResultAsync(resolvedUrl, cred, _settings.ExtractionPreferredApi, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            var msg = Redactor.RedactSecrets(ex.Message);
            _logger.Log(LogLevel.Warning, ErrorCatalogue.Src001, id, msg);
            return BadRequest(new { success = false, errorCode = ErrorCatalogue.Src001, message = msg });
        }
        using var adapterDisp = adapter as IDisposable;

        // If explicit credentials were provided and failed with 401 Unauthorized,
        // test whether Integrated Windows Authentication succeeds on this endpoint.
        if (!probe.Success && probe.ErrorCode == ErrorCatalogue.Src002 && cred != null)
        {
            try
            {
                var (intAdapter, _, intProbe) = await SourceAdapterFactory.CreateAndProbeWithResultAsync(resolvedUrl, null, _settings.ExtractionPreferredApi, ct);
                using var intAdapterDisp = intAdapter as IDisposable;
                if (intProbe.Success)
                {
                    _logger.Log(LogLevel.Warning, "CONN-FALLBACK", id, "Explicit credentials failed with 401, but Windows Integrated Authentication succeeded.");
                    return BadRequest(new
                    {
                        success = false,
                        errorCode = probe.ErrorCode,
                        message = $"{probe.ErrorMessage} Hint: Windows Integrated Authentication (Current User) succeeded on this server. Switch authentication to 'Windows Integrated (Current User)' to connect without entering a password."
                    });
                }
            }
            catch
            {
                // Ignore fallback probe failures
            }
        }

        if (probe.Success)
        {
            if (run.SourceKind is SourceKind.SsrsRest or SourceKind.SsrsSoap ||
                (await _store.GetCatalogItemsAsync(id, ct: ct)).Count == 0)
            {
                run.SourceKind = api == SourceApi.Soap2010 ? SourceKind.SsrsSoap : SourceKind.SsrsRest;
                if (string.IsNullOrWhiteSpace(run.Name)
                    || string.Equals(run.Name, "Migration Run", StringComparison.OrdinalIgnoreCase))
                {
                    run.Name = "SSRS Live Migration";
                }
            }
            run.SourceServerUrl = req.SourceUrl;
            run.SourceApi = api;
            run.SourceVersion = probe.SourceVersion ?? "Unknown";
            run.Status = RunStatus.Connected;
            await _store.UpdateRunAsync(run, ct);

            _logger.Log(LogLevel.Information, "CONN-OK", id, $"Connected. {run.SourceVersion}, using {api}.");
            return Ok(new { success = true, version = run.SourceVersion, api = api.ToString() });
        }

        _logger.Log(LogLevel.Error, "CONN-FAIL", id, $"Connection failed: {probe.ErrorMessage}");
        return BadRequest(new { success = false, errorCode = probe.ErrorCode, message = probe.ErrorMessage });
    }

    [HttpPost("runs/{id:guid}/connect-destination")]
    public async Task<IActionResult> TestConnectDestination(Guid id, [FromBody] ConnectDestinationRequest req, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        try
        {
            using var destClient = new DestinationClient(req.DestinationUrl, req.BearerToken);
            string token;

            if (!string.IsNullOrWhiteSpace(req.BearerToken))
            {
                token = req.BearerToken;
                destClient.SetBearerToken(token);
            }
            else
            {
                token = await destClient.AuthenticateAsync(req.Email ?? "", req.Password ?? "", ct);
            }

            if (!string.IsNullOrEmpty(token))
            {
                run.DestinationServerUrl = req.DestinationUrl;
                run.DestinationUserEmail = req.Email ?? "BearerTokenAuth";
                await _store.UpdateRunAsync(run, ct);

                // Let SecurityMiddleware widen the CSP to this origin, otherwise the embedded
                // Bold Reports Viewer/Designer cannot reach the server they are pointed at.
                _settings.DestinationServerUrl = req.DestinationUrl;

                _credStore.SetDestinationToken(token);
                _logger.Log(LogLevel.Information, "DEST-OK", id, $"Connected to Bold Reports Server ({req.DestinationUrl})");
                return Ok(new
                {
                    success = true,
                    destinationUrl = req.DestinationUrl,
                    hasToken = true,
                    message = "Authenticated with Bold Reports Server"
                });
            }

            return BadRequest(new { success = false, message = "No token returned from Bold Reports Server" });
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "DEST-FAIL", id, $"Bold Reports connection failed: {ex.Message}");
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("runs/{id:guid}/fetch")]
    public async Task<IActionResult> FetchEstate(
        Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] LocalFolderDiscoverRequest? request = null,
        CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (run.SourceKind == SourceKind.LocalRdlFolder)
        {
            var requestedFolder = !string.IsNullOrWhiteSpace(request?.FolderPath)
                ? request!.FolderPath
                : request?.ReportFolder;

            if (!string.IsNullOrWhiteSpace(requestedFolder))
            {
                var discoverRequest = new LocalFolderDiscoverRequest
                {
                    ReportFolder = requestedFolder!,
                    FolderPath = request?.FolderPath,
                    DataSourceFolder = request?.DataSourceFolder,
                    DataSetFolder = request?.DataSetFolder,
                    Recursive = request?.Recursive ?? true
                };

                try
                {
                    var result = await _orchestrator.DiscoverLocalFolderAsync(id, discoverRequest, ct);
                    if (!result.Success)
                    {
                        return BadRequest(result);
                    }
                    return Ok(result);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
                {
                    return BadRequest(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
                }
                catch (DirectoryNotFoundException ex)
                {
                    return NotFound(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
                }
            }

            if (!string.IsNullOrWhiteSpace(run.SourceFolderPath))
            {
                QueueBackgroundWork(id, "DISC-ERROR", "Discovery", (orch, token) => orch.StartFetchAsync(id, token));
                return Accepted(new { message = "Discovery started" });
            }

            return BadRequest(new { success = false, message = "Folder path is required for local RDL folder runs." });
        }

        QueueBackgroundWork(id, "DISC-ERROR", "Discovery", (orch, token) => orch.StartFetchAsync(id, token));
        return Accepted(new { message = "Discovery started" });
    }

    [HttpPost("runs/{id:guid}/check")]
    public async Task<IActionResult> CheckEstate(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        QueueBackgroundWork(id, "XFRM-ERROR", "Check", (orch, token) => orch.StartCheckAsync(id, token));
        return Accepted(new { message = "Transform check started" });
    }

    [HttpPost("runs/{id:guid}/upload")]
    public async Task<IActionResult> StartUpload(Guid id, [FromQuery] string? action, [FromQuery] string? conflictPolicy = null, CancellationToken ct = default)
    {
        if (action == "pause")
        {
            _orchestrator.PauseRun(id);
            return Ok(new { status = "paused" });
        }
        if (action == "resume")
        {
            if (await _store.GetRunAsync(id, ct) == null) return NotFound();
            _orchestrator.ResumeRun(id);
            // Clearing the pause flag alone never restarted anything: the paused upload call had
            // already returned. Re-queue it so the remaining stages actually run.
            QueueBackgroundWork(id, "UPLD-ERROR", "Upload", (orch, token) => orch.StartUploadAsync(id, conflictPolicy, token));
            return Ok(new { status = "resumed" });
        }

        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        QueueBackgroundWork(id, "UPLD-ERROR", "Upload", (orch, token) => orch.StartUploadAsync(id, conflictPolicy, token));
        return Accepted(new { message = "Upload started", conflictPolicy = UploadLayer.ParseConflictPolicy(conflictPolicy ?? _settings.UploadConflictPolicy).ToString() });
    }

    [HttpPost("runs/{id:guid}/validate")]
    public async Task<IActionResult> StartValidation(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        QueueBackgroundWork(id, "VALD-ERROR", "Validation", (orch, token) => orch.StartValidationAsync(id, token));
        return Accepted(new { message = "Validation started" });
    }

    [HttpPost("runs/{id:guid}/retry")]
    public async Task<IActionResult> RetryFailed(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        QueueBackgroundWork(id, "RETRY-ERROR", "Retry", (orch, token) => orch.RetryFailedItemsAsync(id, token));
        return Accepted(new { message = "Retrying failed items" });
    }

    private void QueueBackgroundWork(Guid runId, string errorCode, string stageName, Func<IMigrationOrchestrator, CancellationToken, Task> work)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await work(_orchestrator, CancellationToken.None);
            }
            catch (Exception ex)
            {
                using var errScope = _scopeFactory.CreateScope();
                var appLogger = errScope.ServiceProvider.GetRequiredService<MigrationLogger>();
                appLogger.Log(LogLevel.Error, errorCode, runId, $"{stageName} failed: {Redactor.RedactSecrets(ex.Message)}");
            }
        });
    }

    [HttpPost("runs/{id:guid}/abandon")]
    public async Task<IActionResult> Abandon(Guid id, CancellationToken ct)
    {
        await _orchestrator.AbandonRunAsync(id, ct);
        return Ok(new { status = "abandoned" });
    }

    [HttpGet("runs/{id:guid}/estate")]
    public async Task<IActionResult> GetEstate(Guid id, [FromQuery] int skip = 0, [FromQuery] int take = 100, CancellationToken ct = default)
    {
        var items = await _store.GetCatalogItemsAsync(id, ct: ct);
        var clampedTake = Math.Clamp(take, 1, 1000);
        var clampedSkip = Math.Max(0, skip);
        return Ok(new
        {
            totalCount = items.Count,
            skip = clampedSkip,
            take = clampedTake,
            folders = items.Count(i => i.ItemType == ItemType.Folder),
            dataSources = items.Count(i => i.ItemType == ItemType.DataSource),
            datasets = items.Count(i => i.ItemType == ItemType.DataSet),
            reports = items.Count(i => i.ItemType == ItemType.Report),
            items = items.Skip(clampedSkip).Take(clampedTake)
        });
    }

    [HttpGet("runs/{id:guid}/datasources")]
    public async Task<IActionResult> GetDataSources(Guid id, CancellationToken ct)
    {
        var items = await _store.GetCatalogItemsAsync(id, ItemType.DataSource, ct);
        return Ok(items.Select(i =>
        {
            var cred = _credStore.GetDataSourceCredential(i.Id.ToString());
            SharedDataSourceDefinition? def = null;
            if (StagedCatalog.IsStaged(i) && System.IO.File.Exists(i.StagedFilePath))
            {
                try
                {
                    def = SharedDataSourceDefinition.Parse(System.IO.File.ReadAllBytes(i.StagedFilePath));
                }
                catch { }
            }

            var retrieval = cred != null ? "Store" : (def?.CredentialRetrieval ?? "Prompt");
            var isWindows = (cred != null && !string.IsNullOrEmpty(cred.Domain)) || (def?.WindowsCredentials ?? false) || string.Equals(retrieval, "Integrated", StringComparison.OrdinalIgnoreCase);

            return new
            {
                id = i.Id,
                name = i.Name,
                sourcePath = i.SourcePath,
                parentPath = i.ParentPath,
                sizeBytes = i.SizeBytes,
                serverType = def?.Extension ?? "SQL",
                connectString = Redactor.RedactConnectionString(def?.ConnectString ?? ""),
                hasConnectString = !string.IsNullOrWhiteSpace(def?.ConnectString),
                credentialRetrieval = retrieval,
                isWindowsCredentials = isWindows,
                hasCredentials = cred != null || string.Equals(retrieval, "Integrated", StringComparison.OrdinalIgnoreCase) || string.Equals(retrieval, "None", StringComparison.OrdinalIgnoreCase),
                userName = cred == null ? (def?.UserName) : (string.IsNullOrEmpty(cred.Domain) ? cred.UserName : $"{cred.Domain}\\{cred.UserName}")
            };
        }));
    }

    [HttpGet("runs/{id:guid}/reports")]
    public async Task<IActionResult> GetReports(Guid id, CancellationToken ct)
    {
        var records = await _store.GetReportRecordsAsync(id, ct: ct);
        var items = await _store.GetCatalogItemsAsync(id, ct: ct);
        var itemMap = items.ToDictionary(i => i.Id);

        var result = records.Select(r =>
        {
            itemMap.TryGetValue(r.CatalogItemId, out var item);
            return new
            {
                id = r.CatalogItemId,
                name = item?.Name ?? "Unnamed Report",
                folder = item?.ParentPath ?? "/",
                path = item?.SourcePath ?? "",
                // The server's own id for the uploaded report. The viewer opens by it: a path
                // must match the category and final name on the server, and a root-level report
                // has no category to build one from.
                destinationItemId = IsGenuineDestinationId(item?.DestinationItemId) ? item!.DestinationItemId : null,
                sizeBytes = item?.SizeBytes ?? 0,
                status = r.State.ToString(),
                bucket = r.Bucket.ToString(),
                blockReason = r.BlockReasonCode,
                featureTags = r.FeatureTags,
                parameterCount = r.ParameterCount,
                dataSourceRefs = r.DataSourceRefs,
                uploadAttempts = r.UploadAttempts,
                sourceFormat = item?.SourceFormat.ToString() ?? "Unknown",
                conversionOutcome = r.ConversionOutcome,
                conversionVerdict = r.ConversionVerdict,
                conversionRate = r.ConversionRate,
                mappingRate = r.MappingRate,
                expressionRate = r.ExpressionRate,
                designRate = r.DesignRate,
                previewRate = r.PreviewRate,
                conversionSummary = r.ConversionSummary,
                conversionDurationMs = r.ConversionDurationMs,
                fidelity = new
                {
                    mapped = r.FidelityMapped,
                    approximated = r.FidelityApproximated,
                    noEquivalent = r.FidelityNoEquivalent,
                    unmapped = r.FidelityUnmapped,
                    notApplicable = r.FidelityNotApplicable
                }
            };
        });

        return Ok(result);
    }

    [HttpPost("runs/{id:guid}/select-reports")]
    public async Task<IActionResult> SelectReports(Guid id, [FromBody] SelectReportsRequest req, CancellationToken ct)
    {
        // A missing or unparsable selectedReportIds would otherwise silently exclude every
        // report and make the next upload look like a success that migrated nothing.
        if (req?.SelectedReportIds == null)
        {
            return BadRequest(new
            {
                success = false,
                message = "selectedReportIds is required. Send an empty array to deselect every report."
            });
        }

        var records = await _store.GetReportRecordsAsync(id, ct: ct);
        var selectedSet = new HashSet<Guid>(req.SelectedReportIds);

        foreach (var r in records)
        {
            if (r.Bucket == ReportBucket.Blocked) continue;

            // Routed through the state machine (invariant 4). Restoring the pre-exclusion state
            // means de-selecting and re-selecting an approved report no longer throws its
            // validation away and force it back through Step 3.
            if (selectedSet.Contains(r.CatalogItemId))
            {
                if (r.State == ReportState.Excluded)
                {
                    ReportStateMachine.RestoreFromDeselect(r);
                    await _store.UpdateReportRecordAsync(r, ct);
                }
            }
            else
            {
                if (r.State != ReportState.Excluded)
                {
                    ReportStateMachine.ExcludeForDeselect(r);
                    await _store.UpdateReportRecordAsync(r, ct);
                }
            }
        }

        _logger.Log(LogLevel.Information, "REP-SELECT", id, $"Updated selection: {selectedSet.Count} reports selected for migration.");
        return Ok(new { success = true, selectedCount = selectedSet.Count });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/rdl")]
    public async Task<IActionResult> GetReportRdl(Guid id, Guid reportId, CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id) return NotFound(new { message = "Report not found" });

        var record = await _store.GetReportRecordAsync(reportId, ct);

        string originalRdl = "";
        string transformedRdl = "";

        if (!string.IsNullOrWhiteSpace(item.StagedFilePath) && System.IO.File.Exists(item.StagedFilePath))
        {
            transformedRdl = await System.IO.File.ReadAllTextAsync(item.StagedFilePath, ct);
        }

        if (item.SourceFormat != SourceItemFormat.Rpt)
        {
            var originalPath = _staging.ResolveOriginalPath(id, item.SourcePath);
            if (!string.IsNullOrWhiteSpace(originalPath) && System.IO.File.Exists(originalPath))
            {
                originalRdl = await System.IO.File.ReadAllTextAsync(originalPath, ct);
            }
            else
            {
                originalRdl = transformedRdl;
            }
        }

        return Ok(new
        {
            id = item.Id,
            name = item.Name,
            folder = item.ParentPath,
            path = item.SourcePath,
            sizeBytes = item.SizeBytes,
            schemaVersion = record?.RdlSchemaVersion ?? "2016",
            bucket = record?.Bucket.ToString() ?? "Clean",
            blockReason = record?.BlockReasonCode,
            parameterCount = record?.ParameterCount ?? 0,
            originalRdl,
            transformedRdl
        });
    }

    /// <summary>
    /// Returns the most recent measured validation result for a report, or null when the
    /// report has not been validated yet. The UI must show "not validated" rather than an
    /// assumed score when this is null.
    /// </summary>
    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/validation")]
    public async Task<IActionResult> GetReportValidation(Guid id, Guid reportId, CancellationToken ct)
    {
        var record = await _store.GetReportRecordAsync(reportId, ct);
        var results = await _store.GetValidationResultsAsync(reportId, ct);
        var latest = results.OrderByDescending(r => r.RunUtc).FirstOrDefault();

        if (latest == null)
        {
            return Ok(new
            {
                validated = false,
                state = record?.State.ToString() ?? "Unknown",
                message = "This report has not been validated yet. Run validation to compare the "
                          + "source and destination renders."
            });
        }

        return Ok(new
        {
            validated = true,
            state = record?.State.ToString() ?? "Unknown",
            dataAccuracy = latest.DataAccuracy,
            visualSimilarity = latest.VisualSimilarity,
            rowsSource = latest.RowsSource,
            rowsDestination = latest.RowsDestination,
            layoutShifts = latest.LayoutShifts,
            sourcePageCount = latest.SourcePageCount,
            destinationPageCount = latest.DestinationPageCount,
            renderSummary = latest.RenderSummary,
            renderStatus = latest.RenderStatus,
            renderDurationMs = latest.RenderDurationMs,
            screenshotRelativePath = latest.ScreenshotRelativePath,
            errorMessage = latest.ErrorMessage,
            parameterSetHash = latest.ParameterSetHash,
            runUtc = latest.RunUtc
        });
    }

    public record ValidateRenderRequest(List<Guid>? ReportIds);

    [HttpPost("runs/{id:guid}/validate-render")]
    public async Task<IActionResult> RunAutomatedRenderValidation(
        Guid id,
        [FromQuery] int concurrency = 5,
        [FromBody] ValidateRenderRequest? req = null,
        CancellationToken ct = default)
    {
        var baseUrl = $"{Request.Scheme}://{Request.Host}";
        var targetIds = req?.ReportIds;
        var countMsg = targetIds != null && targetIds.Count > 0 ? $"{targetIds.Count} selected report(s)" : "all reports";
        _logger.Log(LogLevel.Information, "VALD-RENDER", id, $"Starting automated render validation for {countMsg} (concurrency: {concurrency}) via {baseUrl}");

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var engine = scope.ServiceProvider.GetRequiredService<BoldMigrate.Engine.Validation.RenderValidationEngine>();
                var appLogger = scope.ServiceProvider.GetRequiredService<MigrationLogger>();
                await engine.ValidateRunAsync(id, baseUrl, concurrency, CancellationToken.None, targetIds);
                appLogger.Log(LogLevel.Information, "VALD-COMPLETE", id, "Automated render validation completed.");
            }
            catch (Exception ex)
            {
                using var errScope = _scopeFactory.CreateScope();
                var appLogger = errScope.ServiceProvider.GetRequiredService<MigrationLogger>();
                appLogger.Log(LogLevel.Error, "VALD-FAILED", id, $"Automated render validation failed: {ex.Message}");
            }
        });

        return Accepted(new { message = "Automated render validation started", concurrency });
    }

    [HttpPost("runs/{id:guid}/skip-validation")]
    public async Task<IActionResult> SkipValidation(Guid id, CancellationToken ct)
    {
        await _renderValidation.SkipValidationAsync(id, ct);
        _logger.Log(LogLevel.Information, "VALD-SKIP", id, "Validation skipped by user request; reports marked as ready for upload.");
        return Ok(new { message = "Validation skipped. Reports approved for upload." });
    }

    private sealed record ValidationSummaryCardDto(
        Guid ReportId,
        string Name,
        string Path,
        string Status,
        string State,
        long? DurationMs,
        string? ScreenshotUrl,
        string? ErrorMessage,
        string? Summary,
        List<string> FeatureTags,
        int ParameterCount,
        bool CrystalArtifactsAvailable,
        string? CrystalDesignThumbUrl,
        string? CrystalPreviewThumbUrl,
        string? BoldPreviewThumbUrl,
        string? BoldDesignerThumbUrl,
        string? ConversionVerdict,
        double? ConversionRate);

    [HttpGet("runs/{id:guid}/validation-summary")]
    public async Task<IActionResult> GetValidationSummary(Guid id, CancellationToken ct)
    {
        var reports = await _store.GetCatalogItemsAsync(id, ItemType.Report, ct);
        var records = (await _store.GetReportRecordsAsync(id, ct: ct))
            .ToDictionary(r => r.CatalogItemId);
        var latestByReport = (await _store.GetValidationResultsByRunAsync(id, ct))
            .GroupBy(v => v.ReportId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.RunUtc).First());
        var artifactsByReport = (await _store.GetConversionArtifactsByRunAsync(id, ct))
            .GroupBy(a => a.CatalogItemId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var cards = new List<ValidationSummaryCardDto>(reports.Count);

        foreach (var report in reports)
        {
            records.TryGetValue(report.Id, out var record);
            latestByReport.TryGetValue(report.Id, out var latest);
            artifactsByReport.TryGetValue(report.Id, out var artList);

            var featureTags = (record?.FeatureTags ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            var status = latest?.RenderStatus ?? (record?.State == ReportState.AutoPassed ? "Passed" :
                                                record?.State == ReportState.Approved ? "Approved" :
                                                record?.State == ReportState.AwaitingReview ? "NeedsManualCheck" :
                                                record?.State == ReportState.ValidationFailed ? "Failed" : "NotValidated");

            string? ArtifactUrl(string kind) =>
                artList != null && artList.Any(a => string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase))
                    ? $"/api/migration/runs/{id}/reports/{report.Id}/crystal-artifacts/{kind}"
                    : null;

            var crystalDesignUrl = ArtifactUrl("CrystalDesignPng");
            var crystalPreviewUrl = ArtifactUrl("CrystalPreviewPng");
            var boldPreviewUrl = ArtifactUrl("BoldPreviewPng");
            var boldDesignerUrl = ArtifactUrl("BoldDesignerPng");
            var crystalArtifactsAvailable = artList is { Count: > 0 };

            var screenshotUrl = !string.IsNullOrEmpty(latest?.ScreenshotRelativePath)
                ? latest.ScreenshotRelativePath
                : (boldPreviewUrl ?? boldDesignerUrl);

            cards.Add(new ValidationSummaryCardDto(
                report.Id,
                report.Name,
                report.SourcePath,
                status,
                record?.State.ToString() ?? "Unknown",
                latest?.RenderDurationMs,
                screenshotUrl,
                latest?.ErrorMessage,
                latest?.RenderSummary ?? record?.ConversionSummary,
                featureTags,
                record?.ParameterCount ?? 0,
                crystalArtifactsAvailable,
                crystalDesignUrl,
                crystalPreviewUrl,
                boldPreviewUrl,
                boldDesignerUrl,
                record?.ConversionVerdict,
                record?.ConversionRate));
        }

        var total = cards.Count;
        var passed = cards.Count(c => c.Status is "Passed" or "Approved");
        var dsOffline = cards.Count(c => c.Status == "DataSourceOffline");
        var failed = cards.Count(c => c.Status == "Failed");
        var needsManual = cards.Count(c => c.Status == "NeedsManualCheck");
        var skipped = cards.Count(c => c.Status == "Skipped");

        return Ok(new
        {
            runId = id,
            total,
            passed,
            dataSourceOffline = dsOffline,
            failed,
            needsManualCheck = needsManual,
            skipped,
            reports = cards
        });
    }

    [HttpDelete("runs/{id:guid}/validation-results")]
    public async Task<IActionResult> ClearValidationResults(Guid id, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BoldMigrate.Infrastructure.Data.MigrationDbContext>();

        var reportIds = await db.CatalogItems
            .Where(c => c.RunId == id && c.ItemType == ItemType.Report)
            .Select(c => c.Id)
            .ToListAsync(ct);

        if (reportIds.Count > 0)
        {
            var oldResults = await db.ValidationResults
                .Where(v => reportIds.Contains(v.ReportId))
                .ToListAsync(ct);
            if (oldResults.Count > 0)
            {
                db.ValidationResults.RemoveRange(oldResults);
            }

            var records = await db.ReportRecords
                .Where(r => reportIds.Contains(r.CatalogItemId) &&
                            (r.State == ReportState.Approved ||
                             r.State == ReportState.AutoPassed ||
                             r.State == ReportState.AwaitingReview ||
                             r.State == ReportState.ValidationFailed))
                .ToListAsync(ct);
            foreach (var rec in records)
            {
                ReportStateMachine.TryTransition(rec, ReportState.Analysed);
            }

            await db.SaveChangesAsync(ct);
        }

        // The verdicts describe renders that are about to be deleted, so they go with them.
        await _store.DeleteAiVisualVerdictsByRunAsync(id, ct);

        // Remove cached screenshot PNGs inside staging store
        var screenshotsDir = Path.Combine(_staging.GetRunStagingPath(id), "screenshots");
        if (Directory.Exists(screenshotsDir))
        {
            try { Directory.Delete(screenshotsDir, recursive: true); } catch { }
        }

        return Ok(new { cleared = true });
    }

    [HttpGet("runs/{id:guid}/screenshots/{reportId:guid}.png")]
    public IActionResult GetScreenshot(Guid id, Guid reportId)
    {
        var filePath = Path.Combine(_staging.GetRunStagingPath(id), "screenshots", $"{reportId}.png");
        if (!System.IO.File.Exists(filePath))
        {
            return NotFound();
        }

        return PhysicalFile(filePath, "image/png");
    }

    /// <summary>
    /// Serves the deterministic ink diff written beside the pair of render snapshots: ink only in the
    /// source render is red, ink only in the Bold Reports render is blue, shared ink is grey.
    /// </summary>
    [HttpGet("runs/{id:guid}/screenshots/{reportId:guid}/visual-diff.png")]
    public IActionResult GetVisualDiff(Guid id, Guid reportId)
    {
        var screenshotsDir = Path.GetFullPath(Path.Combine(_staging.GetRunStagingPath(id), "screenshots"));
        var prefix = screenshotsDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var filePath = Path.GetFullPath(Path.Combine(screenshotsDir, $"{reportId}-diff.png"));

        // Both route values are GUIDs, so traversal is already impossible; the containment check keeps
        // that true if the staging path or the file name ever becomes caller-influenced.
        if (!filePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(filePath))
        {
            return NotFound();
        }

        return PhysicalFile(filePath, "image/png");
    }

    [HttpGet("runs/{id:guid}/review-queue")]
    public async Task<IActionResult> GetReviewQueue(Guid id, CancellationToken ct)
    {
        var queue = (await _store.GetReportRecordsAsync(id, ReportState.AwaitingReview, ct: ct))
            .OrderBy(r => r.Bucket)
            .ToList();
        return Ok(queue);
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/approve")]
    public async Task<IActionResult> ApproveReport(Guid id, Guid reportId, [FromBody] ApproveRequest req, CancellationToken ct)
    {
        var record = await _store.GetReportRecordAsync(reportId, ct);
        if (record == null) return NotFound();

        ReportStateMachine.TryTransition(record, ReportState.Approved);
        await _store.UpdateReportRecordAsync(record, ct);

        await _store.AddApprovalAsync(new Approval
        {
            Id = Guid.NewGuid(),
            ReportId = reportId,
            Decision = "Approved",
            UserId = req.UserId ?? "Administrator",
            UserName = req.UserName ?? "Administrator",
            DecidedUtc = DateTime.UtcNow,
            Comment = req.Comment ?? "Approved via review queue"
        }, ct);

        _logger.Log(LogLevel.Information, "VALD-APPROVE", id, $"Report '{reportId}' approved by {req.UserName ?? "Administrator"}.");
        return Ok(new { success = true });
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/flag")]
    public async Task<IActionResult> FlagReport(Guid id, Guid reportId, [FromBody] ApproveRequest req, CancellationToken ct)
    {
        var record = await _store.GetReportRecordAsync(reportId, ct);
        if (record == null) return NotFound();

        ReportStateMachine.TryTransition(record, ReportState.Flagged);
        await _store.UpdateReportRecordAsync(record, ct);

        _logger.Log(LogLevel.Information, "VALD-FLAG", id, $"Report '{reportId}' flagged for review: {req.Comment}");
        return Ok(new { success = true });
    }

    [HttpPost("runs/{id:guid}/reports/bulk-approve")]
    public async Task<IActionResult> BulkApprove(Guid id, [FromQuery] decimal minAccuracy = 99.0m, CancellationToken ct = default)
    {
        var queue = await _store.GetReportRecordsAsync(id, ReportState.AwaitingReview, ct: ct);
        var approvedCount = 0;

        foreach (var r in queue)
        {
            var results = await _store.GetValidationResultsAsync(r.CatalogItemId, ct);
            var latest = results.OrderByDescending(v => v.RunUtc).FirstOrDefault();
            if (latest != null && latest.DataAccuracy >= minAccuracy)
            {
                ReportStateMachine.TryTransition(r, ReportState.Approved);
                await _store.UpdateReportRecordAsync(r, ct);
                approvedCount++;
            }
            else
            {
                // Spec rule: Must stop at first report below threshold rather than skipping it!
                break;
            }
        }

        return Ok(new { approved = approvedCount });
    }

    [HttpPost("runs/{id:guid}/delta-sync")]
    public async Task<IActionResult> DeltaSync(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { message = "Run not found." });

        if (string.IsNullOrWhiteSpace(run.DestinationServerUrl))
        {
            return BadRequest(new { message = "Destination server URL is not configured for this run." });
        }

        var cred = _credStore.GetSourceCredential(id.ToString());
        var source = SourceAdapterFactory.Create(run.SourceServerUrl, run.SourceApi, cred);
        using var sourceDisp = source as IDisposable;

        var token = _credStore.GetDestinationToken();
        using var dest = new DestinationClient(run.DestinationServerUrl, token);
        var res = await _deltaSync.RunDeltaSyncAsync(id, source, dest, ct);
        return Ok(res);
    }

    [HttpGet("runs/{id:guid}/cutover")]
    public async Task<IActionResult> GetCutoverGates(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        var reports = await _store.GetReportRecordsAsync(id, ct: ct);
        var catalogReports = await _store.GetCatalogItemsAsync(id, ItemType.Report, ct);
        var validatedReportIds = (await _store.GetValidationResultsByRunAsync(id, ct))
            .Select(v => v.ReportId)
            .ToHashSet();

        var uploadedItems = catalogReports.Where(r => IsGenuineDestinationId(r.DestinationItemId)).ToList();
        var actuallyUploaded = uploadedItems.Count;

        var selected = reports.Where(r => r.State != ReportState.Excluded).ToList();
        var awaitingReview = selected.Count(r => r.State == ReportState.AwaitingReview);
        var uploadFailed = selected.Count(r => r.State == ReportState.UploadFailed);
        var validationFailed = selected.Count(r => r.State == ReportState.ValidationFailed);
        var notStarted = selected.Count(r => r.State is ReportState.Discovered or ReportState.Analysed or ReportState.Queued);

        // A report counts as validated only when a measured validation result exists for it.
        var validatedCount = uploadedItems.Count(item => validatedReportIds.Contains(item.Id));

        var isConvertedRun = run?.SourceKind.IsConverted() == true;
        var allReady = actuallyUploaded > 0
                       && validatedCount == actuallyUploaded
                       && awaitingReview == 0
                       && uploadFailed == 0
                       && validationFailed == 0
                       && notStarted == 0;

        var gates = new List<object>
        {
            new
            {
                name = "Reports uploaded to destination",
                passed = actuallyUploaded > 0,
                detail = actuallyUploaded > 0
                    ? $"{actuallyUploaded} of {catalogReports.Count} reports uploaded to Bold Reports"
                    : "0 reports uploaded. Run Start Upload in Step 3 with valid Bold Reports credentials first."
            },
            new
            {
                name = "Every uploaded report validated against destination",
                passed = actuallyUploaded > 0 && validatedCount == actuallyUploaded,
                detail = actuallyUploaded == 0
                    ? "No reports uploaded yet"
                    : $"{validatedCount} of {actuallyUploaded} uploaded reports have a measured validation result"
            },
            new
            {
                name = "No reports awaiting manual review",
                passed = awaitingReview == 0,
                detail = awaitingReview == 0
                    ? "Nothing queued for review"
                    : $"{awaitingReview} report(s) flagged for manual review"
            },
            new
            {
                name = "No failed uploads or validations",
                passed = uploadFailed == 0 && validationFailed == 0,
                detail = uploadFailed == 0 && validationFailed == 0
                    ? "No failures recorded"
                    : $"{uploadFailed} upload failure(s), {validationFailed} validation failure(s)"
            },
            new
            {
                name = "No reports left unprocessed",
                passed = notStarted == 0,
                detail = notStarted == 0
                    ? "All selected reports have been through the pipeline"
                    : $"{notStarted} selected report(s) have not been uploaded yet"
            }
        };

        if (!isConvertedRun)
        {
            gates.Add(new
            {
                name = "URL compatibility shim configured",
                passed = _settings.UrlShimEnabled,
                detail = _settings.UrlShimEnabled
                    ? $"Shim enabled on {_settings.UrlShimListenPath}"
                    : "Disabled in Settings. Optional — only needed to keep existing SSRS bookmarks working."
            });
        }

        // The shim gate is advisory: a team that is not preserving old SSRS URLs can cut over
        // without it, so it is reported but does not gate readiness.
        return Ok(new
        {
            ready = allReady,
            gates,
            gateCount = gates.Count,
            advisoryGates = isConvertedRun
                ? Array.Empty<string>()
                : new[] { "URL compatibility shim configured" }
        });
    }

    [HttpPost("runs/{id:guid}/cutover")]
    public async Task<IActionResult> ConfirmCutover(Guid id, CancellationToken ct)
    {
        var catalogReports = await _store.GetCatalogItemsAsync(id, ItemType.Report, ct);
        var actuallyUploaded = catalogReports.Count(r => IsGenuineDestinationId(r.DestinationItemId));
        if (actuallyUploaded == 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "Cannot cutover: 0 reports have been uploaded to Bold Reports. Connect to Bold Reports in Step 1 and complete upload in Step 3 first."
            });
        }

        await _orchestrator.CompleteCutoverAsync(id, ct);
        return Ok(new { success = true, status = "CutOver" });
    }

    [HttpGet("runs/{id:guid}/log")]
    public IActionResult GetLiveLog(Guid id)
    {
        return Ok(_logger.GetLiveLog(id));
    }

    [HttpGet("runs/{id:guid}/poll")]
    public async Task<IActionResult> PollState(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var reports = await _store.GetReportRecordsAsync(id, ct: ct);
        var items = await _store.GetCatalogItemsAsync(id, ct: ct);

        return Ok(new
        {
            status = run.Status.ToString(),
            currentStep = run.CurrentStep,
            itemsTotal = items.Count,
            foldersCount = items.Count(i => i.ItemType == ItemType.Folder),
            datasourcesCount = items.Count(i => i.ItemType == ItemType.DataSource),
            datasetsCount = items.Count(i => i.ItemType == ItemType.DataSet),
            reportsTotal = reports.Count,
            reportsUploaded = reports.Count(r => r.State == ReportState.Uploaded),
            reportsValidated = reports.Count(r => r.State is ReportState.AutoPassed or ReportState.Approved or ReportState.AwaitingReview or ReportState.ValidationFailed or ReportState.Flagged or ReportState.Uploaded),
            reportsAutoPassed = reports.Count(r => r.State == ReportState.AutoPassed),
            reportsAwaitingReview = reports.Count(r => r.State == ReportState.AwaitingReview),
            reportsApproved = reports.Count(r => r.State == ReportState.Approved),
            reportsFailed = reports.Count(r => r.State is ReportState.UploadFailed or ReportState.ValidationFailed),
            reportsClean = reports.Count(r => r.Bucket == ReportBucket.Clean),
            reportsAutoFixed = reports.Count(r => r.Bucket == ReportBucket.AutoFixed),
            reportsNeedsReview = reports.Count(r => r.Bucket == ReportBucket.NeedsReview),
            reportsBlocked = reports.Count(r => r.Bucket == ReportBucket.Blocked),
            sourceKind = run.SourceKind.ToString(),
            sourceFolderPath = run.SourceFolderPath,
            conversionPhaseSummary = run.ConversionPhaseSummary,
            reportsConverting = reports.Count(r => r.State == ReportState.Converting),
            reportsConverted = reports.Count(r => string.Equals(r.ConversionOutcome, "Converted", StringComparison.OrdinalIgnoreCase) ||
                                                  string.Equals(r.ConversionOutcome, "ConvertedWithGaps", StringComparison.OrdinalIgnoreCase)),
            fidelityTotals = new
            {
                mapped = reports.Sum(r => r.FidelityMapped),
                approximated = reports.Sum(r => r.FidelityApproximated),
                noEquivalent = reports.Sum(r => r.FidelityNoEquivalent),
                unmapped = reports.Sum(r => r.FidelityUnmapped),
                notApplicable = reports.Sum(r => r.FidelityNotApplicable)
            }
        });
    }

    [HttpPost("runs/{id:guid}/local-folder/discover")]
    public async Task<IActionResult> DiscoverLocalFolder(
        Guid id,
        [FromBody] LocalFolderDiscoverRequest req,
        CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        try
        {
            var result = await _orchestrator.DiscoverLocalFolderAsync(id, req, ct);
            if (!result.Success)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return BadRequest(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
        }
    }

    [HttpPost("runs/{id:guid}/local-folder/upload")]
    [RequestSizeLimit(420_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 420_000_000)]
    public async Task<IActionResult> UploadLocalFolderFiles(
        Guid id,
        [FromForm] List<IFormFile>? files,
        [FromForm] string[]? relativePaths,
        [FromForm] string? sourceLabel,
        CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var formFiles = files is { Count: > 0 } ? files : Request.Form.Files.ToList();
        if (formFiles.Count == 0)
        {
            return BadRequest(new { success = false, message = "No .rdl, .rsds, .rds, or .rsd files supplied." });
        }
        if (formFiles.Count > 500)
        {
            return BadRequest(new { success = false, message = "Maximum 500 files per local folder upload batch." });
        }

        const long maxFileBytes = 50L * 1024 * 1024;
        const long maxBatchBytes = 400L * 1024 * 1024;
        long totalBytes = 0;

        var buffered = new List<(string RelativePath, byte[] Content)>(formFiles.Count);
        for (int i = 0; i < formFiles.Count; i++)
        {
            var file = formFiles[i];
            var rel = (relativePaths != null && i < relativePaths.Length && !string.IsNullOrWhiteSpace(relativePaths[i]))
                ? relativePaths[i]
                : (file.FileName ?? string.Empty);

            if (file.Length <= 0)
            {
                return BadRequest(new { success = false, message = $"File '{rel}' is empty." });
            }
            if (file.Length > maxFileBytes)
            {
                return BadRequest(new { success = false, message = $"File '{rel}' exceeds the 50 MB limit." });
            }

            totalBytes += file.Length;
            if (totalBytes > maxBatchBytes)
            {
                return BadRequest(new { success = false, message = "Total upload size exceeds 400 MB batch limit." });
            }

            await using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            buffered.Add((rel, ms.ToArray()));
        }

        var result = await _orchestrator.UploadLocalFolderFilesAsync(id, buffered, sourceLabel, ct);
        if (!result.Success)
        {
            return BadRequest(result);
        }
        return Ok(result);
    }

    [HttpGet("local-folder/browse")]
    public IActionResult BrowseLocalFolders([FromQuery] string? path = null)
    {
        var allowedRoots = _settings.AllowedLocalFolderRoots?
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .ToArray() ?? [];

        if (string.IsNullOrWhiteSpace(path))
        {
            var roots = new List<object>();
            if (allowedRoots.Length > 0)
            {
                foreach (var r in allowedRoots)
                {
                    if (LocalFolderGuard.TryValidateFolderPath(r, allowedRoots, out var full, out _) && Directory.Exists(full))
                    {
                        roots.Add(new { name = full, fullPath = full });
                    }
                }
            }
            else
            {
                foreach (var special in new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                }.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                 .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    roots.Add(new { name = Path.GetFileName(special) is { Length: > 0 } n ? $"{n} ({special})" : special, fullPath = special });
                }

                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                {
                    var full = Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName);
                    roots.Add(new { name = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : $"{drive.Name} ({drive.VolumeLabel})", fullPath = full });
                }
            }

            return Ok(new { currentPath = string.Empty, parentPath = (string?)null, directories = roots });
        }

        try
        {
            var validated = LocalFolderGuard.ValidateFolderPath(path, nameof(path), allowedRoots);
            if (!Directory.Exists(validated))
            {
                return NotFound(new { message = $"Directory '{validated}' does not exist." });
            }

            string? parentPath = null;
            var parent = Directory.GetParent(validated)?.FullName;
            if (!string.IsNullOrEmpty(parent) && LocalFolderGuard.TryValidateFolderPath(parent, allowedRoots, out var validParent, out _))
            {
                parentPath = validParent;
            }

            var dirs = new List<object>();
            try
            {
                foreach (var dir in new DirectoryInfo(validated).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if ((dir.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                        continue;

                    dirs.Add(new { name = dir.Name, fullPath = dir.FullName });
                    if (dirs.Count >= 250) break;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = $"Access denied to '{validated}'." });
            }

            return Ok(new { currentPath = validated, parentPath, directories = dirs });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = Redactor.RedactSecrets(ex.Message) });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return BadRequest(new { message = Redactor.RedactSecrets(ex.Message) });
        }
    }

    [HttpPost("local-folder")]
    public async Task<IActionResult> RunLocalFolderMigration([FromBody] LocalFolderMigrationRequest req, CancellationToken ct)
    {
        var result = await _localFolderService.RunMigrationAsync(req, ct);
        return Ok(result);
    }

    [HttpGet("local-folder/logs")]
    public IActionResult GetLocalFolderLogs()
    {
        return Ok(_localFolderService.CurrentLogs);
    }

    [HttpPost("expression/evaluate")]
    public IActionResult EvaluateExpression([FromBody] ExpressionTestRequest req)
    {
        var result = _expressionTester.Evaluate(req);
        return Ok(result);
    }

    [HttpGet("expression/samples")]
    public IActionResult GetExpressionSamples()
    {
        return Ok(ExpressionTesterEngine.GetSampleExpressions());
    }

    /// <summary>
    /// Step 4: every staged report with the shared data sources and datasets it uses, as they
    /// resolve inside the staged SSRS folder tree. Drives the local Viewer / Designer list.
    /// </summary>
    [HttpGet("runs/{id:guid}/preview/reports")]
    public async Task<IActionResult> GetPreviewReports(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var catalog = new StagedCatalog(id, await _store.GetCatalogItemsAsync(id, ct: ct));
        var records = (await _store.GetReportRecordsAsync(id, ct: ct)).ToDictionary(r => r.CatalogItemId);

        var reports = new List<object>();
        foreach (var report in catalog.OfType(ItemType.Report).OrderBy(r => r.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            records.TryGetValue(report.Id, out var record);
            var staged = StagedCatalog.IsStaged(report);
            var folder = StagedCatalog.ParentOf(report.SourcePath);
            var deps = staged ? ReportDependencies.Read(await System.IO.File.ReadAllBytesAsync(report.StagedFilePath!, ct)) : new ReportDependencies();

            var dataSources = deps.DataSources.Select(ds =>
            {
                if (ds.SharedReference == null)
                {
                    return new { name = ds.Name, kind = "Embedded", reference = (string?)null, resolvedPath = (string?)null, resolved = true, credentials = "InReport" };
                }

                var shared = catalog.ResolveReference(ds.SharedReference, folder, ItemType.DataSource);
                return new
                {
                    name = ds.Name,
                    kind = "Shared",
                    reference = (string?)ds.SharedReference,
                    resolvedPath = shared != null ? StagedCatalog.NormalizePath(shared.SourcePath) : null,
                    resolved = shared != null && StagedCatalog.IsStaged(shared),
                    credentials = shared == null ? "Unresolved" : DescribeCredentials(shared)
                };
            }).ToList();

            var dataSets = deps.SharedDataSets.Select(dset =>
            {
                var shared = catalog.ResolveReference(dset.SharedReference, folder, ItemType.DataSet);
                return new
                {
                    name = dset.Name,
                    reference = dset.SharedReference,
                    resolvedPath = shared != null ? StagedCatalog.NormalizePath(shared.SourcePath) : null,
                    resolved = shared != null && StagedCatalog.IsStaged(shared)
                };
            }).ToList();

            reports.Add(new
            {
                id = report.Id,
                name = report.Name,
                folder,
                // The SSRS path is what the viewer and designer open.
                path = StagedCatalog.NormalizePath(report.SourcePath),
                staged,
                status = record?.State.ToString() ?? "Discovered",
                bucket = record?.Bucket.ToString() ?? "Clean",
                uploaded = IsGenuineDestinationId(report.DestinationItemId),
                // The server's own id for the uploaded report: the viewer opens by it, so no category
                // or renamed-on-conflict guess is needed to build a path.
                destinationItemId = IsGenuineDestinationId(report.DestinationItemId) ? report.DestinationItemId : null,
                // SQLite drops DateTimeKind; mark it UTC so clients do not read it as local time.
                localEditUtc = record?.LocalEditUtc is { } edited ? DateTime.SpecifyKind(edited, DateTimeKind.Utc) : (DateTime?)null,
                localEditPendingUpload = record?.LocalEditPendingUpload ?? false,
                dataSources,
                dataSets,
                unresolvedCount = dataSources.Count(d => !d.resolved) + dataSets.Count(d => !d.resolved)
            });
        }

        return Ok(new
        {
            viewerServiceUrl = $"/api/preview/runs/{id}/viewer",
            designerServiceUrl = $"/api/preview/runs/{id}/designer",
            reports
        });
    }

    /// <summary>
    /// Step 1: tests connectivity for a shared data source and, if valid, saves the credentials
    /// and connection string. Returns detailed error information if the connection fails.
    /// </summary>
    [HttpPost("runs/{id:guid}/datasources/{dataSourceId:guid}/validate-and-save")]
    public async Task<IActionResult> ValidateAndSaveDataSourceCredentials(
        Guid id,
        Guid dataSourceId,
        [FromBody] DataSourceCredentialRequest req,
        CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(dataSourceId, ct);
        if (item == null || item.RunId != id || item.ItemType != ItemType.DataSource) return NotFound();

        var mode = ResolveCredentialMode(req);
        SharedDataSourceDefinition? stagedDef = null;
        if (!string.IsNullOrEmpty(item.StagedFilePath) && System.IO.File.Exists(item.StagedFilePath))
        {
            try
            {
                stagedDef = SharedDataSourceDefinition.Parse(await System.IO.File.ReadAllBytesAsync(item.StagedFilePath, ct));
            }
            catch
            {
                // Ignore parse failures here; connection string validation will report if empty
            }
        }

        var effectiveConnectString = !string.IsNullOrWhiteSpace(req.ConnectString)
            ? req.ConnectString.Trim()
            : (stagedDef?.ConnectString ?? string.Empty);

        var (ok, message, detail, certUntrusted) = await TestDataSourceConnectionAsync(
            dataSourceId,
            effectiveConnectString,
            mode,
            req.UserName,
            req.Password,
            stagedDef?.Extension,
            req.TrustServerCertificate,
            ct);

        if (!ok)
        {
            _logger.Log(LogLevel.Warning, "CONN-DS-FAIL", id, $"Validation failed for data source '{item.Name}': {message}", itemPath: item.SourcePath);
            return BadRequest(new { success = false, message, detail, certUntrusted });
        }

        var hasCredentials = PersistDataSourceCredentials(id, item, req, mode, effectiveConnectString);
        _logger.Log(LogLevel.Information, "CONN-DS-CRED", id, $"Validated and saved credentials ({mode}) for data source '{item.Name}'.", itemPath: item.SourcePath);
        return Ok(new { success = true, hasCredentials, credentialRetrieval = mode, message });
    }

    /// <summary>
    /// Step 1: stores the authentication configuration for a shared data source (Prompt, Store, Integrated, None),
    /// optional user/password, and optional updated connection string.
    /// Updates both the in-memory credential store and the staged .rsds definition.
    /// </summary>
    [HttpPut("runs/{id:guid}/datasources/{dataSourceId:guid}/credentials")]
    public async Task<IActionResult> SetDataSourceCredentials(Guid id, Guid dataSourceId, [FromBody] DataSourceCredentialRequest req, CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(dataSourceId, ct);
        if (item == null || item.RunId != id || item.ItemType != ItemType.DataSource) return NotFound();

        var mode = ResolveCredentialMode(req);
        var hasCredentials = PersistDataSourceCredentials(id, item, req, mode);

        _logger.Log(LogLevel.Information, "CONN-DS-CRED", id, $"Credentials updated ({mode}) for data source '{item.Name}'.", itemPath: item.SourcePath);
        return Ok(new { success = true, hasCredentials, credentialRetrieval = mode });
    }

    private static string ResolveCredentialMode(DataSourceCredentialRequest req)
    {
        var mode = req.CredentialRetrieval?.Trim();
        if (string.IsNullOrEmpty(mode))
        {
            mode = !string.IsNullOrWhiteSpace(req.UserName) ? "Store" : "Prompt";
        }
        return mode;
    }

    private async Task<(bool Ok, string Message, string? Detail, bool CertUntrusted)> TestDataSourceConnectionAsync(
        Guid dataSourceId,
        string connectString,
        string mode,
        string? userName,
        string? password,
        string? extension,
        bool? explicitTrustCert,
        CancellationToken ct)
    {
        if (string.Equals(mode, "Prompt", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "Saved in Prompt mode (credentials will be requested at runtime).", null, false);
        }

        if (string.IsNullOrWhiteSpace(connectString))
        {
            return (false, "Connection string is required.", "Enter a valid SQL Server connection string before validating.", false);
        }

        if (!BoldMigrate.Core.Common.SqlConnectionHelper.IsSqlServerConnection(connectString, extension))
        {
            return (true, $"Saved ({extension} server validation is skipped; verified format only).", null, false);
        }

        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectString)
            {
                ConnectTimeout = 5
            };

            if (explicitTrustCert == true)
            {
                builder.TrustServerCertificate = true;
            }
            else if (BoldMigrate.Core.Common.SqlConnectionHelper.ShouldTrustSqlCertificate(
                         connectString, extension, _settings.PreviewAllowUntrustedSqlCert))
            {
                builder.TrustServerCertificate = true;
            }

            if (string.Equals(mode, "Store", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(userName))
                {
                    return (false, "Username is required for 'Store (Saved Account)' mode.", "Enter a SQL username (for example: sa) and password.", false);
                }

                var effectivePassword = password;
                if (string.IsNullOrEmpty(effectivePassword))
                {
                    var existing = _credStore.GetDataSourceCredential(dataSourceId.ToString());
                    if (existing != null)
                    {
                        effectivePassword = existing.Password;
                    }
                }

                if (string.IsNullOrEmpty(effectivePassword))
                {
                    return (false, "Password is required for 'Store (Saved Account)' mode.", "Enter the password for this SQL account.", false);
                }

                builder.IntegratedSecurity = false;
                builder.UserID = userName.Trim();
                builder.Password = effectivePassword;
            }
            else if (string.Equals(mode, "Integrated", StringComparison.OrdinalIgnoreCase))
            {
                builder.IntegratedSecurity = true;
                builder.Remove("User ID");
                builder.Remove("Password");
            }

            await using var conn = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct);
            var dbName = string.IsNullOrWhiteSpace(conn.Database) ? "default" : conn.Database;
            return (true, $"Connection verified (SQL Server {conn.ServerVersion}, database '{dbName}') and saved.", null, false);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            var redacted = Redactor.RedactSecrets(ex.Message);
            var isCertIssue = BoldMigrate.Core.Common.SqlConnectionHelper.IsUntrustedCertificateSqlError(ex.Number, ex.Message);
            var friendlyMsg = isCertIssue
                ? "SQL Server presented a TLS certificate issued by an authority that is not trusted. Enable 'Trust self-signed SQL Server certificates' and retry."
                : redacted;
            return (false, friendlyMsg, $"SQL Error {ex.Number} (State {ex.State}, Class {ex.Class}): {redacted}", isCertIssue);
        }
        catch (Exception ex)
        {
            var redacted = Redactor.RedactSecrets(ex.Message);
            return (false, redacted, $"{ex.GetType().Name}: {redacted}", false);
        }
    }

    private bool PersistDataSourceCredentials(Guid runId, CatalogItem item, DataSourceCredentialRequest req, string mode, string? effectiveConnectString = null)
    {
        bool hasCredentials;

        if (string.Equals(mode, "Integrated", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase))
        {
            _credStore.RemoveDataSourceCredential(item.Id.ToString());
            hasCredentials = true;
        }
        else if (string.Equals(mode, "Prompt", StringComparison.OrdinalIgnoreCase))
        {
            _credStore.RemoveDataSourceCredential(item.Id.ToString());
            hasCredentials = false;
        }
        else // Store
        {
            if (!string.IsNullOrWhiteSpace(req.UserName))
            {
                var user = req.UserName.Trim();
                var effectivePass = req.Password;
                if (string.IsNullOrEmpty(effectivePass))
                {
                    effectivePass = _credStore.GetDataSourceCredential(item.Id.ToString())?.Password ?? "";
                }
                var cred = user.Contains('\\')
                    ? new NetworkCredential(user.Split('\\', 2)[1], effectivePass, user.Split('\\', 2)[0])
                    : new NetworkCredential(user, effectivePass);
                _credStore.SetDataSourceCredential(item.Id.ToString(), cred);
                hasCredentials = true;
            }
            else
            {
                _credStore.RemoveDataSourceCredential(item.Id.ToString());
                hasCredentials = false;
            }
        }

        // Update staged RSDS/RDS file if available
        if (!string.IsNullOrEmpty(item.StagedFilePath) && System.IO.File.Exists(item.StagedFilePath))
        {
            try
            {
                var doc = BoldMigrate.Core.Common.SafeXml.LoadFile(item.StagedFilePath);
                var root = doc.Root;
                if (root != null)
                {
                    var ns = root.Name.Namespace;
                    var props = root.Name.LocalName switch
                    {
                        "RptDataSource" => root.Element(ns + "ConnectionProperties"),
                        "DataSourceDefinition" => root,
                        _ => null
                    };
                    if (props != null)
                    {
                        var updatedConnStr = !string.IsNullOrWhiteSpace(req.ConnectString)
                            ? req.ConnectString.Trim()
                            : effectiveConnectString;
                        if (req.TrustServerCertificate == true &&
                            !string.IsNullOrWhiteSpace(updatedConnStr) &&
                            BoldMigrate.Core.Common.SqlConnectionHelper.IsSqlServerConnection(updatedConnStr) &&
                            !BoldMigrate.Core.Common.SqlConnectionHelper.HasTrustServerCertificateSetting(updatedConnStr))
                        {
                            updatedConnStr = updatedConnStr.TrimEnd(';') + ";TrustServerCertificate=True;";
                        }

                        if (!string.IsNullOrWhiteSpace(updatedConnStr) &&
                            (!string.IsNullOrWhiteSpace(req.ConnectString) || req.TrustServerCertificate == true))
                        {
                            var csElem = props.Element(ns + "ConnectString");
                            if (csElem == null)
                            {
                                csElem = new System.Xml.Linq.XElement(ns + "ConnectString");
                                props.Add(csElem);
                            }
                            csElem.Value = updatedConnStr;
                        }

                        var crElem = props.Element(ns + "CredentialRetrieval");
                        if (crElem == null)
                        {
                            crElem = new System.Xml.Linq.XElement(ns + "CredentialRetrieval");
                            props.Add(crElem);
                        }
                        crElem.Value = mode;

                        var winElem = props.Element(ns + "WindowsCredentials");
                        if (winElem == null)
                        {
                            winElem = new System.Xml.Linq.XElement(ns + "WindowsCredentials");
                            props.Add(winElem);
                        }
                        winElem.Value = (string.Equals(mode, "Integrated", StringComparison.OrdinalIgnoreCase) ||
                                        (!string.IsNullOrEmpty(req.UserName) && req.UserName.Contains('\\')))
                                        ? "True" : "False";

                        doc.Save(item.StagedFilePath);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, "DS-XML-UPDATE", runId, $"Failed to update staged data source XML: {ex.Message}");
            }
        }

        return hasCredentials;
    }

    private string DescribeCredentials(CatalogItem dataSource)
    {
        if (_credStore.GetDataSourceCredential(dataSource.Id.ToString()) != null) return "Stored";
        if (!StagedCatalog.IsStaged(dataSource)) return "Unresolved";

        var def = SharedDataSourceDefinition.Parse(System.IO.File.ReadAllBytes(dataSource.StagedFilePath!));
        return def?.CredentialRetrieval switch
        {
            "Integrated" => "Integrated",
            "None" => "None",
            _ => "PromptAtRunTime"
        };
    }

    private static bool IsGenuineDestinationId(string? id) =>
        !string.IsNullOrEmpty(id) &&
        !id.StartsWith("dest-", StringComparison.OrdinalIgnoreCase) &&
        !id.StartsWith("rep-", StringComparison.OrdinalIgnoreCase) &&
        !id.StartsWith("existing-", StringComparison.OrdinalIgnoreCase);

    [HttpGet("runs/{id:guid}/designer-config")]
    public async Task<IActionResult> GetDesignerConfig(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var destUrl = !string.IsNullOrWhiteSpace(run.DestinationServerUrl) ? run.DestinationServerUrl : "http://localhost:8090/reporting/site/site1";
        var token = _credStore.GetDestinationToken();

        var endpoints = Uri.TryCreate(destUrl, UriKind.Absolute, out var uri)
            ? BoldEmbedEndpoints.For(uri)
            : BoldEmbedEndpoints.For(new Uri("http://localhost:8090/reporting/site/site1"));

        // Security: never expose raw Bearer JWT tokens over GET endpoints.
        return Ok(new
        {
            serviceUrl = endpoints.DesignerServiceUrl,
            cloudServiceUrl = BoldEmbedEndpoints.CloudDesignerServiceUrl,
            reportServerUrl = endpoints.ReportServerUrl,
            serviceAuthorizationToken = string.Empty,
            hasAuthorizationToken = !string.IsNullOrEmpty(token),
            tenantId = endpoints.TenantId,
            serverUrl = endpoints.Origin
        });
    }

    /// <summary>
    /// Configuration for embedding the Bold Reports Viewer / Designer against the DESTINATION
    /// server, built from the run plus the stored admin token.
    ///
    /// The widgets talk to Bold Reports directly from the browser, so per the embedding API they
    /// need serviceUrl, reportServerUrl and a bearer token client-side — the front end previously
    /// guessed these URLs (producing paths like /reporting/api/reporting/reportservice/api/Viewer)
    /// and relied on a token held only in a JS variable, which was empty after any page refresh.
    ///
    /// This is POST, not GET, so SecurityMiddleware's CSRF + same-origin check applies before a
    /// token is handed out, and so the response is never cached or replayable from a URL.
    /// </summary>
    [HttpPost("runs/{id:guid}/embed-config")]
    public async Task<IActionResult> GetEmbedConfig(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (string.IsNullOrWhiteSpace(run.DestinationServerUrl))
        {
            return BadRequest(new { message = "Connect a Bold Reports destination server first (Step 1)." });
        }

        if (!Uri.TryCreate(run.DestinationServerUrl, UriKind.Absolute, out var uri))
        {
            return BadRequest(new { message = $"Destination server URL '{run.DestinationServerUrl}' is not a valid absolute URL." });
        }

        var token = _credStore.GetDestinationToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return BadRequest(new
            {
                message = "No Bold Reports session token is held. Re-connect the destination server in Step 1."
            });
        }

        var endpoints = BoldEmbedEndpoints.For(uri);

        return Ok(new
        {
            origin = endpoints.Origin,
            tenantId = endpoints.TenantId,
            reportServerUrl = endpoints.ReportServerUrl,
            viewerServiceUrl = endpoints.ViewerServiceUrl,
            designerServiceUrl = endpoints.DesignerServiceUrl,
            isCloud = endpoints.IsCloud,
            // The embedding model requires this in the browser; it is the operator's own session
            // token, released only over a same-origin, CSRF-checked POST.
            serviceAuthorizationToken = $"bearer {token}"
        });
    }

    /// <summary>
    /// Per-report upload outcome, with a plain reason for every report that did NOT reach the
    /// destination.
    ///
    /// The upload gate silently skips reports in states like AwaitingReview or ValidationFailed,
    /// logging UPLD-GATE-SKIP into a collapsed execution drawer. Operators saw "9 reports" become
    /// "6 uploaded" with nothing explaining the other three. This is derived from persisted state,
    /// so it survives a refresh and is correct even for a run uploaded in an earlier session.
    /// </summary>
    [HttpGet("runs/{id:guid}/upload/outcome")]
    public async Task<IActionResult> GetUploadOutcome(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var items = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct)).ToList();
        var records = (await _store.GetReportRecordsAsync(id, ct: ct))
            .ToDictionary(r => r.CatalogItemId, r => r);

        var uploaded = new List<object>();
        var notUploaded = new List<object>();

        foreach (var item in items)
        {
            records.TryGetValue(item.Id, out var rec);
            var state = rec?.State ?? ReportState.Discovered;

            if (IsGenuineDestinationId(item.DestinationItemId))
            {
                uploaded.Add(new { reportId = item.Id, name = item.Name, path = item.SourcePath, state = state.ToString() });
                continue;
            }

            var (reason, fix) = DescribeNotUploaded(state, rec?.Bucket ?? ReportBucket.Clean, rec?.ExcludedReason);

            notUploaded.Add(new
            {
                reportId = item.Id,
                name = item.Name,
                path = item.SourcePath,
                state = state.ToString(),
                reason,
                fix
            });
        }

        return Ok(new
        {
            total = items.Count,
            uploadedCount = uploaded.Count,
            notUploadedCount = notUploaded.Count,
            uploaded,
            notUploaded
        });
    }

    /// <summary>Plain-language reason a report is not on the destination, plus the way to fix it.</summary>
    private static (string Reason, string Fix) DescribeNotUploaded(ReportState state, ReportBucket bucket, string? excludedReason)
    {
        if (bucket == ReportBucket.Blocked)
        {
            return ("Blocked by a compatibility rule — it cannot run on Bold Reports as-is.",
                    "Open the compatibility note in Step 2 and edit the report, or exclude it from this migration.");
        }

        return state switch
        {
            ReportState.Excluded => (
                string.IsNullOrWhiteSpace(excludedReason)
                    ? "De-selected in Step 2, so it was never queued."
                    : $"Excluded: {excludedReason}",
                "Re-select it in Step 2 to include it."),

            ReportState.AwaitingReview => (
                "Waiting for manual review. It is uploaded with the rest, so this appears only if the upload has not run since.",
                "Run the upload again; fix any data source on the destination server afterwards."),

            ReportState.ValidationFailed => (
                "Render validation failed, but that no longer holds a report back, so it has not been uploaded yet.",
                "Run the upload again. If the report then fails to open, fix its data source on the destination server."),

            ReportState.Flagged => (
                "Flagged for designer attention during review. It is uploaded with the rest.",
                "Run the upload again; edit it in the designer afterwards if needed."),

            ReportState.UploadFailed => (
                "The upload to Bold Reports failed.",
                "Use Retry Failed in Step 3; check the execution log for the server's error."),

            ReportState.Uploading => (
                "Left mid-upload by a restart, so its outcome is unknown.",
                "Use Retry Failed in Step 3 to re-upload it."),

            ReportState.Discovered or ReportState.Staged or ReportState.Analysed or ReportState.Queued => (
                "Not uploaded yet.",
                "Run the upload in Step 3."),

            _ => ($"Not uploaded (state: {state}).",
                  "Re-run validation in Step 2, then upload again.")
        };
    }

    [HttpGet("runs/{id:guid}/destination/sections")]
    public async Task<IActionResult> GetSections(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var reports = await _store.GetCatalogItemsAsync(id, ItemType.Report, ct);
        var records = (await _store.GetReportRecordsAsync(id, ct: ct)).ToDictionary(r => r.CatalogItemId);

        // Check live items on Bold Reports Server if connected with an active session token
        List<DestinationItemInfo>? liveRemoteReports = null;
        if (!string.IsNullOrWhiteSpace(run.DestinationServerUrl))
        {
            try
            {
                var token = _credStore.GetDestinationToken();
                if (!string.IsNullOrEmpty(token))
                {
                    using var client = new DestinationClient(run.DestinationServerUrl, token);
                    var tenantId = client.GetTenantId();
                    liveRemoteReports = await client.GetItemsAsync(tenantId, "Report", ct);
                }
            }
            catch { }
        }

        var groups = reports
            .GroupBy(r => string.IsNullOrEmpty(r.ParentPath) ? "/" : r.ParentPath)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var secName = g.Key.Trim('/');
                var remoteInSec = liveRemoteReports?.Count(lr =>
                    string.Equals(lr.CategoryName, secName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(lr.CategoryName, g.Key, StringComparison.OrdinalIgnoreCase)) ?? 0;

                return new
                {
                    section = g.Key,
                    totalReports = g.Count(),
                    uploadedReports = Math.Max(remoteInSec, g.Count(r => !string.IsNullOrEmpty(r.DestinationItemId) ||
                        (records.TryGetValue(r.Id, out var rec) && rec.State == ReportState.Uploaded))),
                    remoteLiveCount = remoteInSec,
                    reports = g.Select(r => new
                    {
                        id = r.Id,
                        name = r.Name,
                        path = r.SourcePath,
                        destinationItemId = r.DestinationItemId,
                        isUploaded = !string.IsNullOrEmpty(r.DestinationItemId) || (liveRemoteReports?.Any(lr => string.Equals(lr.Name, r.Name, StringComparison.OrdinalIgnoreCase)) ?? false)
                    }).ToList()
                };
            })
            .ToList();

        return Ok(new
        {
            sections = groups,
            totalLiveServerReports = liveRemoteReports?.Count ?? 0
        });
    }

    [HttpPost("runs/{id:guid}/destination/delete-reports")]
    public async Task<IActionResult> DeleteDestinationReports(Guid id, [FromBody] DeleteDestinationReportsRequest req, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { success = false, message = "Run not found" });

        var hasScope = req.DeleteAll || (req.Sections?.Length > 0) || (req.ReportIds?.Length > 0);
        if (!hasScope)
            return BadRequest(new { success = false, message = "Specify ReportIds, Sections, or set DeleteAll to true." });

        var token = _credStore.GetDestinationToken();
        if (string.IsNullOrWhiteSpace(run.DestinationServerUrl) || string.IsNullOrEmpty(token))
            return BadRequest(new { success = false, message = "Not connected to the Bold Reports destination. Connect (sign in) first, then retry." });

        using var client = new DestinationClient(run.DestinationServerUrl, token);
        var tenantId = client.GetTenantId();

        var allReports = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct)).ToList();
        var records = (await _store.GetReportRecordsAsync(id, ct: ct)).ToDictionary(r => r.CatalogItemId);

        List<DestinationItemInfo> live;
        try
        {
            live = await client.GetItemsAsync(tenantId, "Report", ct);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { success = false, message = $"Failed to list reports on Bold Reports: {ex.Message}" });
        }

        // Which local reports are in scope, and which remote reports must be deleted.
        List<CatalogItem> localTargets;
        var remoteTargets = new Dictionary<string, DestinationItemInfo>();

        if (req.DeleteAll)
        {
            localTargets = allReports;
            foreach (var r in live) remoteTargets[r.Id] = r;
        }
        else if (req.Sections?.Length > 0)
        {
            var sections = req.Sections.Select(s => s.Trim().Trim('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            localTargets = allReports.Where(r => sections.Contains((r.ParentPath ?? "").Trim('/'))).ToList();
            foreach (var r in live.Where(r => !string.IsNullOrEmpty(r.CategoryName) && sections.Contains(r.CategoryName.Trim('/'))))
                remoteTargets[r.Id] = r;
            foreach (var t in localTargets) AddRemoteMatch(t, live, remoteTargets);
        }
        else
        {
            var idSet = new HashSet<Guid>(req.ReportIds!);
            localTargets = allReports.Where(r => idSet.Contains(r.Id)).ToList();
            foreach (var t in localTargets) AddRemoteMatch(t, live, remoteTargets);
        }

        var deletedIds = new HashSet<string>();
        var failedIds = new HashSet<string>();
        var errors = new List<string>();

        foreach (var remote in remoteTargets.Values)
        {
            try
            {
                if (await client.DeleteItemAsync(tenantId, remote.Id, ct)) deletedIds.Add(remote.Id);
                else { failedIds.Add(remote.Id); errors.Add($"Server refused to delete '{remote.Name}'."); }
            }
            catch (Exception ex)
            {
                failedIds.Add(remote.Id);
                errors.Add($"Error deleting '{remote.Name}': {ex.Message}");
            }
        }

        // Reset local state only for reports whose remote copy is gone (or never existed).
        foreach (var r in localTargets)
        {
            var remoteId = !string.IsNullOrEmpty(r.DestinationItemId) ? r.DestinationItemId
                : live.FirstOrDefault(l => string.Equals(l.Name, r.Name, StringComparison.OrdinalIgnoreCase))?.Id;
            if (remoteId != null && failedIds.Contains(remoteId)) continue;

            r.DestinationItemId = null;
            await _store.UpdateCatalogItemAsync(r, ct);
            if (records.TryGetValue(r.Id, out var rec))
            {
                ReportStateMachine.TryTransition(rec, ReportState.Analysed);
                rec.UploadAttempts = 0;
                await _store.UpdateReportRecordAsync(rec, ct);
            }
        }

        // Delete categories only when everything else succeeded.
        if (req.DeleteCategories && errors.Count == 0)
        {
            try
            {
                var liveCats = await client.GetItemsAsync(tenantId, "Category", ct);
                var protectedCats = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "General", "Sample Reports", "Solution Reports" };
                foreach (var cat in liveCats.Where(c => !protectedCats.Contains(c.Name)))
                {
                    if (req.DeleteAll || (req.Sections?.Any(s => s.Trim().Trim('/').Equals(cat.Name, StringComparison.OrdinalIgnoreCase)) ?? false))
                    {
                        try { await client.DeleteItemAsync(tenantId, cat.Id, ct); }
                        catch (Exception ex) { errors.Add($"Could not delete category '{cat.Name}': {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Could not list categories: {ex.Message}");
            }
        }

        var scopeDesc = req.DeleteAll ? "All reports" :
                        req.Sections?.Length > 0 ? $"{req.Sections.Length} section(s)" :
                        $"{localTargets.Count} selected report(s)";

        var level = errors.Count > 0 ? LogLevel.Warning : LogLevel.Information;
        _logger.Log(level, "DEST-DEL", id, $"Bulk delete ({scopeDesc}): {deletedIds.Count} deleted, {failedIds.Count} failed.");
        foreach (var e in errors) _logger.Log(LogLevel.Warning, "DEST-DEL", id, e);

        return Ok(new
        {
            success = errors.Count == 0,
            deletedCount = deletedIds.Count,
            failedCount = failedIds.Count,
            scope = scopeDesc,
            message = errors.Count == 0
                ? $"Deleted {deletedIds.Count} report(s) ({scopeDesc}) from Bold Reports Server."
                : $"Deleted {deletedIds.Count} report(s); {errors.Count} problem(s). See details.",
            errors = errors.Count > 0 ? errors : null
        });
    }

    private static void AddRemoteMatch(CatalogItem local, List<DestinationItemInfo> live, Dictionary<string, DestinationItemInfo> into)
    {
        var match = !string.IsNullOrEmpty(local.DestinationItemId)
            ? live.FirstOrDefault(l => l.Id == local.DestinationItemId)
            : live.FirstOrDefault(l => string.Equals(l.Name, local.Name, StringComparison.OrdinalIgnoreCase));
        if (match != null) into[match.Id] = match;
    }

    /// <summary>
    /// Feature 1: Bulk Data Source Host / Database Remapping (+ optional bulk credentials).
    /// Supports DryRun preview or persisting updated .rsds XML and credential vault entries.
    /// </summary>
    [HttpPost("runs/{id:guid}/datasources/bulk-remap")]
    public async Task<IActionResult> BulkRemapDataSources(Guid id, [FromBody] BulkRemapDataSourcesRequest req, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound(new { message = "Run not found." });

        var dataSources = (await _store.GetCatalogItemsAsync(id, ItemType.DataSource, ct)).ToList();
        if (req.DataSourceIds != null && req.DataSourceIds.Length > 0)
        {
            var idSet = req.DataSourceIds.ToHashSet();
            dataSources = dataSources.Where(d => idSet.Contains(d.Id)).ToList();
        }

        var previews = new List<object>();
        var updatedCount = 0;
        var changedCount = 0;

        foreach (var ds in dataSources)
        {
            SharedDataSourceDefinition? def = null;
            if (!string.IsNullOrEmpty(ds.StagedFilePath) && System.IO.File.Exists(ds.StagedFilePath))
            {
                try { def = SharedDataSourceDefinition.Parse(await System.IO.File.ReadAllBytesAsync(ds.StagedFilePath, ct)); }
                catch { }
            }

            var before = def?.ConnectString ?? string.Empty;
            var after = BoldMigrate.Core.Common.SqlConnectionHelper.RemapConnectionString(
                before,
                req.FindServer,
                req.ReplaceServer,
                req.FindDatabase,
                req.ReplaceDatabase,
                req.RawFind,
                req.RawReplace,
                req.TrustServerCertificate);

            var hasConnChange = !string.Equals(before, after, StringComparison.Ordinal);
            var hasCredOverride = !string.IsNullOrWhiteSpace(req.CredentialRetrieval);
            var changed = hasConnChange || hasCredOverride;
            if (changed) changedCount++;

            if (!req.DryRun && changed)
            {
                var effectiveMode = !string.IsNullOrWhiteSpace(req.CredentialRetrieval)
                    ? req.CredentialRetrieval.Trim()
                    : (def?.CredentialRetrieval ?? (_credStore.GetDataSourceCredential(ds.Id.ToString()) != null ? "Store" : "Prompt"));

                var existingCred = _credStore.GetDataSourceCredential(ds.Id.ToString());
                var effectiveUser = !string.IsNullOrWhiteSpace(req.UserName)
                    ? req.UserName
                    : (!string.IsNullOrEmpty(existingCred?.Domain) ? $"{existingCred.Domain}\\{existingCred.UserName}" : existingCred?.UserName);
                var effectivePass = !string.IsNullOrEmpty(req.Password) ? req.Password : existingCred?.Password;

                var credReq = new DataSourceCredentialRequest(effectiveUser, effectivePass, effectiveMode, after, req.TrustServerCertificate);
                PersistDataSourceCredentials(id, ds, credReq, effectiveMode, after);
                updatedCount++;
            }

            previews.Add(new
            {
                id = ds.Id,
                name = ds.Name,
                before = Redactor.RedactConnectionString(before),
                after = Redactor.RedactConnectionString(after),
                changed
            });
        }

        if (!req.DryRun && updatedCount > 0)
        {
            _logger.Log(LogLevel.Information, "CONN-DS-BULK", id, $"Bulk remapped {updatedCount} data source(s).");
        }

        return Ok(new
        {
            success = true,
            dryRun = req.DryRun,
            total = previews.Count,
            updatedCount = req.DryRun ? changedCount : updatedCount,
            items = previews
        });
    }

    /// <summary>
    /// Every report-level ("embedded") connection in the run's staged RDLs. These never appeared in
    /// the Discovered Data Sources drawer, because that drawer lists standalone .rsds files - and
    /// every Crystal-converted report has only embedded connections, so the whole Crystal estate was
    /// invisible here.
    /// </summary>
    [HttpGet("runs/{id:guid}/embedded-datasources")]
    public async Task<IActionResult> GetEmbeddedDataSources(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound(new { message = "Run not found." });

        var reports = await _store.GetCatalogItemsAsync(id, ItemType.Report, ct);
        var rows = new List<object>();

        foreach (var report in reports)
        {
            if (string.IsNullOrEmpty(report.StagedFilePath) || !System.IO.File.Exists(report.StagedFilePath))
            {
                continue;
            }

            IReadOnlyList<EmbeddedDataSourceScanner.EmbeddedDataSource> embedded;
            try
            {
                embedded = EmbeddedDataSourceScanner.Read(await System.IO.File.ReadAllBytesAsync(report.StagedFilePath, ct));
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var ds in embedded)
            {
                if (string.IsNullOrWhiteSpace(ds.DataSourceName)) continue;

                var cred = _credStore.GetDataSourceCredential(
                    EmbeddedDataSourceScanner.CredentialKey(report.Id, ds.DataSourceName));
                var safe = ds.Redacted();

                rows.Add(new
                {
                    reportId = report.Id,
                    reportName = report.Name,
                    reportPath = report.SourcePath,
                    dataSourceName = safe.DataSourceName,
                    provider = safe.Provider,
                    connectString = safe.ConnectString,
                    hasConnectString = !string.IsNullOrWhiteSpace(safe.ConnectString),
                    server = safe.Server,
                    database = safe.Database,
                    integratedSecurity = safe.IntegratedSecurity,
                    hasCredentials = cred != null || safe.IntegratedSecurity,
                    credentialRetrieval = cred != null ? "Store" : (safe.IntegratedSecurity ? "Integrated" : "Prompt"),
                    userName = cred == null ? null : (string.IsNullOrEmpty(cred.Domain) ? cred.UserName : $"{cred.Domain}\\{cred.UserName}")
                });
            }
        }

        return Ok(new { total = rows.Count, items = rows });
    }

    /// <summary>
    /// Stores (or clears) the account one report's embedded connection should use on Bold Reports.
    /// The password goes to the credential vault and nowhere else: the upload creates a server-side
    /// data source from it and binds the report by name, so the RDL itself is never rewritten.
    /// </summary>
    [HttpPut("runs/{id:guid}/reports/{reportId:guid}/embedded-datasources/credentials")]
    public async Task<IActionResult> SetEmbeddedDataSourceCredentials(
        Guid id,
        Guid reportId,
        [FromBody] EmbeddedDataSourceCredentialRequest req,
        CancellationToken ct)
    {
        var report = await _store.GetCatalogItemAsync(reportId, ct);
        if (report == null || report.RunId != id || report.ItemType != ItemType.Report)
        {
            return NotFound(new { message = "Report not found." });
        }
        if (string.IsNullOrWhiteSpace(req.DataSourceName))
        {
            return BadRequest(new { message = "DataSourceName is required." });
        }

        var key = EmbeddedDataSourceScanner.CredentialKey(reportId, req.DataSourceName.Trim());
        var mode = string.IsNullOrWhiteSpace(req.CredentialRetrieval)
            ? (!string.IsNullOrWhiteSpace(req.UserName) ? "Store" : "Prompt")
            : req.CredentialRetrieval.Trim();

        if (!string.Equals(mode, "Store", StringComparison.OrdinalIgnoreCase))
        {
            _credStore.RemoveDataSourceCredential(key);
            _logger.Log(LogLevel.Information, "CONN-EMB-CRED", id,
                $"Cleared stored credentials for '{report.Name}' / '{req.DataSourceName.Trim()}' (mode {mode}).");
            return Ok(new { success = true, hasCredentials = string.Equals(mode, "Integrated", StringComparison.OrdinalIgnoreCase), credentialRetrieval = mode });
        }

        if (string.IsNullOrWhiteSpace(req.UserName))
        {
            return BadRequest(new { message = "A username is required for 'Store (Saved Account)' mode." });
        }

        var user = req.UserName.Trim();
        var password = req.Password;
        if (string.IsNullOrEmpty(password))
        {
            // An empty password on an edit means "leave the stored one alone", the same convention
            // the shared data source editor uses.
            password = _credStore.GetDataSourceCredential(key)?.Password ?? "";
        }

        var credential = user.Contains('\\')
            ? new NetworkCredential(user.Split('\\', 2)[1], password, user.Split('\\', 2)[0])
            : new NetworkCredential(user, password);
        _credStore.SetDataSourceCredential(key, credential);

        _logger.Log(LogLevel.Information, "CONN-EMB-CRED", id,
            $"Stored credentials for '{report.Name}' / '{req.DataSourceName.Trim()}'.");

        return Ok(new { success = true, hasCredentials = true, credentialRetrieval = "Store" });
    }

    /// <summary>
    /// Rewrites the server or database inside embedded connection strings, in the staged RDLs only.
    /// Dry run first, the same shape as the shared data source bulk remap.
    /// </summary>
    [HttpPost("runs/{id:guid}/embedded-datasources/remap")]
    public async Task<IActionResult> RemapEmbeddedDataSources(
        Guid id,
        [FromBody] RemapEmbeddedDataSourcesRequest req,
        CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound(new { message = "Run not found." });

        var reports = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct)).ToList();
        if (req.ReportIds is { Length: > 0 })
        {
            var wanted = req.ReportIds.ToHashSet();
            reports = reports.Where(r => wanted.Contains(r.Id)).ToList();
        }

        var request = new EmbeddedDataSourceScanner.RemapRequest(
            req.DataSourceNames,
            req.FindServer,
            req.ReplaceServer,
            req.FindDatabase,
            req.ReplaceDatabase,
            req.RawFind,
            req.RawReplace);

        var previews = new List<object>();
        var changedReports = 0;
        var writtenReports = 0;

        foreach (var report in reports)
        {
            if (string.IsNullOrEmpty(report.StagedFilePath) || !System.IO.File.Exists(report.StagedFilePath))
            {
                continue;
            }

            EmbeddedDataSourceScanner.RemapResult result;
            try
            {
                result = EmbeddedDataSourceScanner.Remap(
                    await System.IO.File.ReadAllBytesAsync(report.StagedFilePath, ct), request);
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, "CONN-EMB-REMAP", id,
                    $"Could not remap '{report.Name}': {Redactor.RedactSecrets(ex.Message)}");
                continue;
            }

            if (result.Changes.Count == 0) continue;
            changedReports++;

            if (!req.DryRun && result.Rewritten != null)
            {
                try
                {
                    await System.IO.File.WriteAllBytesAsync(report.StagedFilePath, result.Rewritten, ct);
                    writtenReports++;
                }
                catch (Exception ex)
                {
                    _logger.Log(LogLevel.Warning, "CONN-EMB-REMAP", id,
                        $"Could not write the remapped definition for '{report.Name}': {Redactor.RedactSecrets(ex.Message)}");
                    continue;
                }
            }

            previews.Add(new
            {
                reportId = report.Id,
                reportName = report.Name,
                changes = result.Changes.Select(c => new { dataSourceName = c.DataSourceName, before = c.Before, after = c.After })
            });
        }

        if (!req.DryRun && writtenReports > 0)
        {
            _logger.Log(LogLevel.Information, "CONN-EMB-REMAP", id,
                $"Remapped embedded connections in {writtenReports} report(s).");
        }

        return Ok(new
        {
            success = true,
            dryRun = req.DryRun,
            total = previews.Count,
            updatedCount = req.DryRun ? changedReports : writtenReports,
            items = previews
        });
    }

    /// <summary>
    /// The sample-data choices the Step 2 viewer should use for this run.
    /// </summary>
    [HttpGet("runs/{id:guid}/sample-data-options")]
    public IActionResult GetSampleDataOptions(Guid id)
    {
        var options = SampleDataOptionsStore.Get(_cache, id);
        return Ok(new { rowsPerDataset = options.RowsPerDataset, randomSeed = options.RandomSeed });
    }

    [HttpPut("runs/{id:guid}/sample-data-options")]
    public IActionResult SetSampleDataOptions(Guid id, [FromBody] SampleDataOptionsRequest req)
    {
        var options = SampleDataOptionsStore.Set(_cache, id, new SampleDataOptions(
            req.RowsPerDataset ?? 5,
            RandomSeed: req.RandomSeed ?? 0));

        return Ok(new { success = true, rowsPerDataset = options.RowsPerDataset, randomSeed = options.RandomSeed });
    }

    /// <summary>
    /// The same sample rows the viewer invents, as a file.
    ///
    /// This is the useful half of "generate me a test database" without requiring one: the customer
    /// loads these rows into their own system with their own tooling. It is explicitly not a
    /// migration step - the staged report keeps the data source it was converted with.
    /// </summary>
    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/sample-data.{format}")]
    public async Task<IActionResult> GetReportSampleData(
        Guid id,
        Guid reportId,
        string format,
        [FromQuery] int? rows,
        [FromQuery] int? seed,
        CancellationToken ct)
    {
        var isCsv = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);
        if (!isCsv && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Format must be json or csv." });
        }

        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id || item.ItemType != ItemType.Report)
        {
            return NotFound(new { message = "Report not found." });
        }

        var stored = SampleDataOptionsStore.Get(_cache, id);
        var options = new SampleDataOptions(
            rows ?? stored.RowsPerDataset,
            RandomSeed: seed ?? stored.RandomSeed);

        var catalog = new StagedCatalog(id, await _store.GetCatalogItemsAsync(id, ct: ct));
        StagedSampleDataBuilder.PreparedLocalPreview? prepared;
        try
        {
            prepared = StagedSampleDataBuilder.PrepareLocalPreview(catalog, item.SourcePath, "/", options);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = Redactor.RedactSecrets(ex.Message) });
        }

        if (prepared == null)
        {
            return BadRequest(new { message = "This report is not staged, so no sample data can be generated for it." });
        }
        prepared.RdlStream.Dispose();

        var tables = prepared.DataSources
            .Select(d => d.Value as System.Data.DataTable)
            .Where(t => t != null)
            .Select(t => t!)
            .ToList();

        if (tables.Count == 0)
        {
            return BadRequest(new { message = "This report has no datasets to generate sample data for." });
        }

        var safeName = string.Concat((item.Name ?? "report").Split(Path.GetInvalidFileNameChars()));

        if (isCsv)
        {
            // One CSV cannot hold several datasets honestly, so each is written under its own
            // header block rather than silently flattened into the first one's columns.
            var csv = new System.Text.StringBuilder();
            foreach (var table in tables)
            {
                csv.Append("# dataset: ").AppendLine(table.TableName);
                csv.AppendLine(string.Join(",", table.Columns.Cast<System.Data.DataColumn>().Select(c => CsvField(c.ColumnName))));
                foreach (System.Data.DataRow row in table.Rows)
                {
                    csv.AppendLine(string.Join(",", table.Columns.Cast<System.Data.DataColumn>()
                        .Select(c => CsvField(FormatSampleValue(row[c])))));
                }
                csv.AppendLine();
            }
            return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", $"{safeName}-sample-data.csv");
        }

        var payload = tables.ToDictionary(
            t => t.TableName,
            t => t.Rows.Cast<System.Data.DataRow>()
                .Select(r => t.Columns.Cast<System.Data.DataColumn>()
                    .ToDictionary(c => c.ColumnName, c => FormatSampleValue(r[c])))
                .ToList());

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        return File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", $"{safeName}-sample-data.json");
    }

    private static string FormatSampleValue(object? value) => value switch
    {
        null or DBNull => "",
        DateTime dt => dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        bool b => b ? "True" : "False",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    /// <summary>
    /// Feature 2: Pre-flight dry-run preview of Step 5 upload actions under the selected conflict policy.
    /// </summary>
    [HttpPost("runs/{id:guid}/upload/dry-run")]
    public async Task<IActionResult> DryRunUpload(Guid id, [FromQuery] string? conflictPolicy = null, CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { message = "Run not found." });

        // Same rule as the real upload in MigrationOrchestrator.StartUploadAsync: the destination is
        // the Bold Reports server the operator connected, never the source server. A dry run that
        // fell back to the source would describe actions against the wrong machine entirely.
        var destUrl = run.DestinationServerUrl;
        if (string.IsNullOrWhiteSpace(destUrl))
            return BadRequest(new { message = "No Bold Reports server is connected for this run. Connect the target server in Step 1 first." });

        var policy = UploadLayer.ParseConflictPolicy(conflictPolicy ?? _settings.UploadConflictPolicy);
        var token = _credStore.GetDestinationToken();
        using var destClient = new DestinationClient(destUrl, token);
        using var scope = _scopeFactory.CreateScope();
        var upload = scope.ServiceProvider.GetRequiredService<UploadLayer>();

        var plan = await upload.PreviewUploadPlanAsync(id, destClient, policy, ct);
        return Ok(plan);
    }

    /// <summary>
    /// Feature 3: Verifies all staged Subreport, Shared DataSet, and Shared DataSource links.
    /// </summary>
    [HttpGet("runs/{id:guid}/dependencies/verify")]
    public async Task<IActionResult> VerifyDependencies(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        var items = await _store.GetCatalogItemsAsync(id, ct: ct);
        var summary = DependencyVerifier.VerifyCatalog(id, items);
        return Ok(summary);
    }

    /// <summary>
    /// Feature 3: Rebinds a broken DataSourceReference, SharedDataSetReference, or Subreport ReportName in staged RDL XML.
    /// </summary>
    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/rebind-reference")]
    public async Task<IActionResult> RebindReference(Guid id, Guid reportId, [FromBody] RebindReferenceRequest req, CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id || item.ItemType != ItemType.Report) return NotFound(new { message = "Report not found." });
        if (string.IsNullOrEmpty(item.StagedFilePath) || !System.IO.File.Exists(item.StagedFilePath))
            return BadRequest(new { message = "Staged RDL file not found." });
        if (string.IsNullOrWhiteSpace(req.NewReference))
            return BadRequest(new { message = "NewReference is required." });

        var originalBytes = await System.IO.File.ReadAllBytesAsync(item.StagedFilePath, ct);
        var (updated, updatedBytes) = DependencyVerifier.RebindReferenceInRdl(originalBytes, req.ReferenceType, req.OldReference ?? string.Empty, req.NewReference);
        if (!updated)
            return BadRequest(new { message = $"Matching {req.ReferenceType} reference '{req.OldReference}' was not found in '{item.Name}'." });

        await System.IO.File.WriteAllBytesAsync(item.StagedFilePath, updatedBytes, ct);
        var record = await _store.GetReportRecordAsync(reportId, ct);
        if (record != null)
        {
            record.LocalEditUtc = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(item.DestinationItemId)) record.LocalEditPendingUpload = true;
            await _store.UpdateReportRecordAsync(record, ct);
        }

        _logger.Log(LogLevel.Information, "DEP-REBIND", id, $"Rebound {req.ReferenceType} '{req.OldReference}' -> '{req.NewReference}' in '{item.Name}'.", itemPath: item.SourcePath);
        return Ok(new { success = true, message = $"Rebound '{req.OldReference}' to '{req.NewReference}'." });
    }

    /// <summary>
    /// Feature 4: Captures/serves an SSRS source render PNG for side-by-side slider & pixel-diff comparison.
    /// </summary>
    [HttpGet("runs/{id:guid}/screenshots/{reportId:guid}/source.png")]
    public async Task<IActionResult> GetSourceScreenshot(Guid id, Guid reportId, [FromQuery] bool refresh = false, CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { available = false, reason = "Run not found." });

        var report = await _store.GetCatalogItemAsync(reportId, ct);
        if (report == null || report.RunId != id || report.ItemType != ItemType.Report)
            return NotFound(new { available = false, reason = "Report not found." });

        var dir = Path.Combine(_staging.GetRunStagingPath(id), "screenshots");
        var sourcePngPath = Path.Combine(dir, $"{reportId}-source.png");
        if (!refresh && System.IO.File.Exists(sourcePngPath))
        {
            return PhysicalFile(sourcePngPath, "image/png");
        }

        if (run.SourceKind is SourceKind.CrystalFolder or SourceKind.CrystalUpload)
        {
            var artifacts = await _store.GetConversionArtifactsByReportAsync(reportId, ct);
            var crystalArt = artifacts.FirstOrDefault(a => string.Equals(a.Kind, "CrystalPreviewPng", StringComparison.OrdinalIgnoreCase))
                ?? artifacts.FirstOrDefault(a => string.Equals(a.Kind, "CrystalDesignPng", StringComparison.OrdinalIgnoreCase));

            if (crystalArt != null)
            {
                var stagingRoot = Path.GetFullPath(_staging.GetRunStagingPath(id));
                var prefix = stagingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var artPath = Path.GetFullPath(Path.Combine(stagingRoot, crystalArt.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (artPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(artPath))
                {
                    return PhysicalFile(artPath, "image/png");
                }
            }

            return NotFound(new { available = false, reason = "Crystal preview PNG artifact was not captured for this report." });
        }

        if (run.SourceKind.IsOffice())
        {
            return NotFound(new
            {
                available = false,
                reason = "Converted Office documents have no source server render. Compare the staged RDL preview against the original document instead."
            });
        }

        if (string.IsNullOrWhiteSpace(run.SourceServerUrl))
            return NotFound(new { available = false, reason = "Source SSRS server URL is not configured (local-folder run)." });

        try
        {
            var cred = _credStore.GetSourceCredential(id.ToString());
            var source = SourceAdapterFactory.Create(run.SourceServerUrl, run.SourceApi, cred);
            using var disp = source as IDisposable;

            var renderParams = new Dictionary<string, string> { ["rc:OutputFormat"] = "PNG", ["rc:StartPage"] = "1" };
            var bytes = await source.RenderAsync(report.SourcePath, "IMAGE", renderParams, ct);

            // Check PNG signature (89 50 4E 47)
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                Directory.CreateDirectory(dir);
                await System.IO.File.WriteAllBytesAsync(sourcePngPath, bytes, ct);
                return File(bytes, "image/png");
            }

            return StatusCode(502, new { available = false, reason = "SSRS IMAGE output was not PNG (may require parameters or non-PNG TIFF fallback)." });
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { available = false, reason = $"SSRS source render unavailable: {ex.Message}" });
        }
    }

    /// <summary>
    /// Compares the DATA behind the SSRS render and the staged local render of the same report.
    ///
    /// The swipe / side-by-side / pixel-diff views answer "do these look the same", but a pixel
    /// diff cannot separate "the table shifted a few pixels" from "the query returned different
    /// rows" — both light up red. This exports both sides to CSV and diffs the records, so the
    /// operator gets a straight answer: layout only, reordered, changed values, or missing rows.
    /// </summary>
    /// <summary>
    /// The cached AI verdict for a report, or a reason there isn't one. Never calls a provider.
    /// </summary>
    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/ai-visual-verdict")]
    public async Task<IActionResult> GetAiVisualVerdict(
        Guid id, Guid reportId, [FromQuery] string? pairId = null, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var ready = _aiVisual.Resolve();
        if (run!.SourceKind.IsOffice() && !await _aiVisualValidator.HasRenderPairAsync(run, report!, ct, pairId))
        {
            return Ok(new
            {
                available = false,
                configured = ready.Ok,
                hasImages = false,
                errorCode = (string?)null,
                reason = "AI visual comparison requires both a source render and a Bold Reports render. Word and PowerPoint sources do not produce a source server render."
            });
        }

        var verdict = await _store.GetAiVisualVerdictAsync(reportId, ct);
        if (verdict == null)
        {
            var hasImages = await _aiVisualValidator.HasRenderPairAsync(run, report!, ct, pairId);
            if (!hasImages && run.SourceKind.IsCrystal())
            {
                return Ok(new
                {
                    available = false,
                    configured = ready.Ok,
                    hasImages = false,
                    errorCode = (string?)null,
                    reason = "Both a Crystal render (Preview or Design PNG) and a Bold Reports render are needed for AI visual comparison. Run Step 2 visual verification or Crystal Full/Essential evidence conversion first."
                });
            }

            return Ok(new
            {
                available = false,
                configured = ready.Ok,
                hasImages,
                errorCode = ready.ErrorCode,
                reason = ready.Ok
                    ? (hasImages
                        ? "This report has not been reviewed yet."
                        : "Capture both source and Bold Reports screenshots in Step 2 first.")
                    : ready.ErrorMessage
            });
        }

        return Ok(BuildAiVerdictDto(verdict));
    }

    /// <summary>
    /// Runs the review now. On demand only: nothing in a migration run calls this, and a failure
    /// here never changes the report's validation outcome.
    /// </summary>
    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-visual-verdict")]
    public async Task<IActionResult> RunAiVisualVerdict(
        Guid id, Guid reportId, [FromBody] AiVisualVerdictRequest? req, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        if (req?.Refresh != true)
        {
            var cached = await _store.GetAiVisualVerdictAsync(reportId, ct);
            if (cached is { Status: "Ok" }) return Ok(BuildAiVerdictDto(cached));
        }

        var outcome = await _aiVisualValidator.JudgeAsync(run!, report!, ct, req?.PairId);

        if (!outcome.Available)
        {
            return Ok(new { available = false, configured = outcome.ErrorCode != ErrorCatalogue.Ai001, errorCode = outcome.ErrorCode, reason = outcome.Reason });
        }

        return Ok(BuildAiVerdictDto(outcome.Verdict!));
    }

    private object BuildAiVerdictDto(AiVisualVerdict v) => new
    {
        available = true,
        configured = true,
        status = v.Status,
        errorCode = v.ErrorCode,
        reason = v.ErrorMessage,
        verdict = v.Verdict,
        confidence = v.Confidence,
        similarityScore = v.SimilarityScore,
        layoutOnly = v.LayoutOnly,
        summary = v.Summary,
        recommendedAction = v.RecommendedAction,
        differences = BoldMigrate.Engine.Ai.AiVerdictParser.ReadDifferences(v.DifferencesJson),
        layoutSimilarity = v.LayoutSimilarity,
        contentSimilarity = v.ContentSimilarity,
        sourceDataPoints = v.SourceDataPoints,
        matchedDataPoints = v.MatchedDataPoints,
        dataComplete = v.DataComplete,
        missingData = BoldMigrate.Engine.Ai.AiVerdictParser.ReadMissingData(v.MissingDataJson),
        instructions = BoldMigrate.Engine.Ai.AiVisualPrompt.OperatorSteps,
        deterministicScore = v.DeterministicScore,
        deterministicDrift = v.DeterministicDrift,
        providerId = v.ProviderId,
        model = v.Model,
        inputTokens = v.InputTokens,
        outputTokens = v.OutputTokens,
        durationMs = v.DurationMs,
        createdUtc = v.CreatedUtc
    };

    private async Task<(MigrationRun? Run, CatalogItem? Report, IActionResult? Failure)> ResolveReportAsync(
        Guid id, Guid reportId, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return (null, null, NotFound(new { available = false, reason = "Run not found." }));

        var report = await _store.GetCatalogItemAsync(reportId, ct);
        if (report == null || report.RunId != id || report.ItemType != ItemType.Report)
            return (null, null, NotFound(new { available = false, reason = "Report not found." }));

        return (run, report, null);
    }

    // --- Unified AI RDL Repair, Layout Optimization, Query Fix & Support Escalation ---------

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/ai-fix")]
    public async Task<IActionResult> GetAiFixPlan(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var ready = _aiVisual.Resolve();
        var plan = await _aiRestructurer.GetPlanAsync(id, reportId, ct);
        var escalation = await _aiRestructurer.GetEscalationAsync(id, reportId, ct);

        IReadOnlyList<BoldMigrate.Engine.Ai.RdlParameterPrompt> requiredParams = [];
        if (!string.IsNullOrWhiteSpace(report!.StagedFilePath)
            && !report.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)
            && System.IO.File.Exists(report.StagedFilePath))
        {
            var rdlBytes = await System.IO.File.ReadAllBytesAsync(report.StagedFilePath, ct);
            requiredParams = _verificationGate.InspectMissingParameters(rdlBytes, null);
        }

        _supportMail.IsConfigured(out var smtpProblem);

        return Ok(new
        {
            success = true,
            configured = ready.Ok,
            provider = BoldMigrate.Core.Configuration.MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider),
            model = BoldMigrate.Engine.Ai.AiModels.ResolveModel(_settings.AiVisualProvider, _settings.AiVisualModel),
            errorCode = ready.Ok ? null : ready.ErrorCode,
            reason = ready.Ok ? null : ready.ErrorMessage,
            strictMasking = _settings.AiPrivacyStrictMasking,
            maskScreenshots = _settings.AiPrivacyMaskScreenshots,
            autoFixEnabled = _settings.AiAutoFixEnabled,
            autoApplySafeFixes = _settings.AiAutoFixAutoApplySafeFixes,
            maxAttempts = _settings.AiAutoFixMaxAttempts,
            requiredParameters = requiredParams,
            instructions = BoldMigrate.Engine.Ai.AiRestructurePrompt.OperatorSteps,
            plan,
            escalationAvailable = escalation != null,
            escalationSummary = escalation?.IssueSummary,
            smtpConfigured = smtpProblem == null
        });
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-fix")]
    public async Task<IActionResult> RunAiFixPlan(
        Guid id,
        Guid reportId,
        [FromBody] AiFixRequest? req,
        CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var repairReq = new BoldMigrate.Engine.Ai.AiRepairRequest
        {
            UserPrompt = req?.UserPrompt,
            AllowQueryEdits = req?.AllowQueryEdits ?? false,
            AutoApplySafeFixes = req?.AutoApplySafeFixes ?? false,
            IncludeVisuals = req?.IncludeVisuals ?? true,
            SingleImageLayoutAuditOnly = req?.SingleImageLayoutAuditOnly ?? _settings.AiPrivacyMaskScreenshots,
            AllowIterativeOnAccepted = req?.AllowIterativeOnAccepted ?? !string.IsNullOrWhiteSpace(req?.UserPrompt),
            Parameters = req?.Parameters
        };

        var plan = await _aiRestructurer.RepairAsync(run!, report!, repairReq, ct);
        _supportMail.IsConfigured(out var smtpProblem);

        return Ok(new
        {
            success = plan.Status is BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Ready
                or BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Accepted
                or BoldMigrate.Engine.Ai.AiRdlRestructurer.States.NoChanges,
            configured = plan.ErrorCode != ErrorCatalogue.Ai001,
            plan,
            smtpConfigured = smtpProblem == null
        });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/ai-fix/candidate-rdl")]
    public async Task<IActionResult> GetAiCandidateRdl(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var candidatePath = _aiRestructurer.CandidatePath(id, reportId);
        var originalPath = _aiRestructurer.OriginalPath(id, reportId);
        var originalText = System.IO.File.Exists(originalPath)
            ? await System.IO.File.ReadAllTextAsync(originalPath, ct)
            : string.Empty;
        var stagedText = (!string.IsNullOrWhiteSpace(report!.StagedFilePath) && System.IO.File.Exists(report.StagedFilePath))
            ? await System.IO.File.ReadAllTextAsync(report.StagedFilePath, ct)
            : string.Empty;
        var candidateText = System.IO.File.Exists(candidatePath)
            ? await System.IO.File.ReadAllTextAsync(candidatePath, ct)
            : string.Empty;

        return Ok(new
        {
            hasCandidate = System.IO.File.Exists(candidatePath),
            hasOriginal = System.IO.File.Exists(originalPath),
            originalRdl = originalText,
            stagedRdl = stagedText,
            candidateRdl = candidateText
        });
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-fix/accept")]
    public async Task<IActionResult> AcceptAiFixPlan(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var res = await _aiRestructurer.AcceptAsync(run!, report!, ct);
        if (!res.Ok) return BadRequest(new { success = false, message = res.Message, plan = res.Plan });
        return Ok(new { success = true, message = res.Message, plan = res.Plan });
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-fix/revert")]
    public async Task<IActionResult> RevertAiFixPlan(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var res = await _aiRestructurer.RevertAsync(run!, report!, ct);
        if (!res.Ok) return BadRequest(new { success = false, message = res.Message, plan = res.Plan });
        return Ok(new { success = true, message = res.Message, plan = res.Plan });
    }

    [HttpGet("runs/{id:guid}/ai-auto-fix")]
    public async Task<IActionResult> GetAiAutoFixStatus(Guid id, CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { message = "Run not found." });

        var ready = _aiVisual.Resolve();
        var eligibleIds = await _aiRestructurer.SelectBelowFullAsync(id, ct);
        var reports = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct)).ToDictionary(r => r.Id);
        var records = (await _store.GetReportRecordsAsync(id, ct: ct)).ToDictionary(r => r.CatalogItemId);
        var plans = await _aiRestructurer.GetPlansAsync(id, ct);
        var planMap = plans.ToDictionary(p => p.ReportId);

        var items = eligibleIds.Select(rid =>
        {
            reports.TryGetValue(rid, out var item);
            records.TryGetValue(rid, out var rec);
            planMap.TryGetValue(rid, out var plan);
            return new
            {
                reportId = rid,
                name = item?.Name ?? "Report",
                path = item?.SourcePath ?? "",
                bucket = rec?.Bucket.ToString() ?? "Clean",
                blockReasonCode = rec?.BlockReasonCode,
                conversionRate = rec?.ConversionRate,
                planStatus = plan?.Status,
                escalationReady = plan?.EscalationReady ?? false,
                containsQueryChanges = plan?.ContainsQueryChanges ?? false,
                autoApplied = plan?.AutoApplied ?? false
            };
        }).ToList();

        var escalated = plans.Where(p => p.EscalationReady).Select(p => new
        {
            reportId = p.ReportId,
            reportName = p.ReportName,
            summary = p.EscalationReason ?? p.ErrorMessage ?? "All 3 AI repair attempts failed.",
            attemptsUsed = p.AttemptsUsed
        }).ToList();

        var queryPending = plans.Where(p => p.Status == BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Ready && p.ContainsQueryChanges)
            .Select(p => new { reportId = p.ReportId, reportName = p.ReportName, p.OriginalQuerySummary, p.UpdatedQuerySummary })
            .ToList();

        var repaired = plans
            .Where(p => p.Status is BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Accepted or BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Ready)
            .Select(p =>
            {
                reports.TryGetValue(p.ReportId, out var repItem);
                return new
                {
                    reportId = p.ReportId,
                    reportName = p.ReportName,
                    path = repItem?.SourcePath ?? "",
                    status = p.Status,
                    autoApplied = p.AutoApplied,
                    containsQueryChanges = p.ContainsQueryChanges,
                    attemptsUsed = p.AttemptsUsed,
                    appliedCount = p.Applied,
                    skippedCount = p.Skipped,
                    verifiedDom = p.VerifiedDom,
                    verifiedRender = p.VerifiedRender,
                    hasOriginal = p.HasOriginal || System.IO.File.Exists(_aiRestructurer.OriginalPath(id, p.ReportId)),
                    summary = p.Summary,
                    edits = p.Edits.Where(e => e.Applied).Select(e => new
                    {
                        operation = e.Operation,
                        target = e.Target,
                        finding = e.Finding,
                        reason = e.Reason,
                        change = e.Change
                    }).ToList(),
                    unresolved = p.Unresolved.Select(u => new
                    {
                        finding = u.Finding,
                        reason = u.Reason
                    }).ToList()
                };
            }).ToList();

        _supportMail.IsConfigured(out var smtpProblem);

        return Ok(new
        {
            success = true,
            configured = ready.Ok,
            provider = BoldMigrate.Core.Configuration.MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider),
            model = BoldMigrate.Engine.Ai.AiModels.ResolveModel(_settings.AiVisualProvider, _settings.AiVisualModel),
            errorCode = ready.Ok ? null : ready.ErrorCode,
            reason = ready.Ok ? null : ready.ErrorMessage,
            running = BoldMigrate.Engine.Ai.AiRdlRestructurer.IsBulkRunning(id),
            eligibleCount = items.Count,
            eligible = items,
            repaired,
            readyCount = plans.Count(p => p.Status == BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Ready),
            acceptedCount = plans.Count(p => p.Status == BoldMigrate.Engine.Ai.AiRdlRestructurer.States.Accepted),
            autoAppliedCount = plans.Count(p => p.AutoApplied),
            escalated,
            queryPending,
            autoFixEnabled = _settings.AiAutoFixEnabled,
            autoApplySafeFixes = _settings.AiAutoFixAutoApplySafeFixes,
            strictMasking = _settings.AiPrivacyStrictMasking,
            smtpConfigured = smtpProblem == null
        });
    }

    [HttpPost("runs/{id:guid}/ai-auto-fix")]
    public async Task<IActionResult> RunAiAutoFixBulk(
        Guid id,
        [FromBody] AiAutoFixBulkRequest? req,
        CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { success = false, message = "Run not found." });

        var ready = _aiVisual.Resolve();
        if (!ready.Ok)
        {
            return BadRequest(new { success = false, errorCode = ready.ErrorCode, message = ready.ErrorMessage });
        }

        if (!BoldMigrate.Engine.Ai.AiRdlRestructurer.TryBeginBulk(id))
        {
            return Conflict(new { success = false, message = "AI Auto-Fix & Verify is already running for this run." });
        }

        try
        {
            var targets = req?.ReportIds is { Length: > 0 } explicitIds
                ? explicitIds.Distinct().ToList()
                : (await _aiRestructurer.SelectBelowFullAsync(id, ct)).ToList();

            if (targets.Count == 0)
            {
                BoldMigrate.Engine.Ai.AiRdlRestructurer.EndBulk(id);
                return Ok(new { success = true, started = false, targetedCount = 0, message = "All reports are already clean or repaired." });
            }

            var repairReq = new BoldMigrate.Engine.Ai.AiRepairRequest
            {
                UserPrompt = req?.UserPrompt,
                AllowQueryEdits = req?.AllowQueryEdits ?? false,
                AutoApplySafeFixes = req?.AutoApplySafeFixes ?? _settings.AiAutoFixAutoApplySafeFixes,
                IncludeVisuals = req?.IncludeVisuals ?? true,
                SingleImageLayoutAuditOnly = _settings.AiPrivacyMaskScreenshots
            };

            _ = Task.Run(async () =>
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var scopedRestructurer = scope.ServiceProvider.GetRequiredService<BoldMigrate.Engine.Ai.AiRdlRestructurer>();
                    await scopedRestructurer.RestructureManyAsync(id, targets, repairReq, CancellationToken.None, begun: true);
                }
                catch (Exception ex)
                {
                    _logger.Log(LogLevel.Error, EventCodes.ConvAiRestructureFail, id,
                        $"Bulk AI Auto-Fix failed: {Redactor.RedactSecrets(ex.Message)}");
                    BoldMigrate.Engine.Ai.AiRdlRestructurer.EndBulk(id);
                }
            });

            return Accepted(new { success = true, started = true, targetedCount = targets.Count });
        }
        catch
        {
            BoldMigrate.Engine.Ai.AiRdlRestructurer.EndBulk(id);
            throw;
        }
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-layout-audit")]
    public async Task<IActionResult> RunSingleImageLayoutAudit(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var outcome = await _aiVisualValidator.AuditSampleLayoutAsync(run!, report!, null, ct);
        if (!outcome.Available)
        {
            return Ok(new { available = false, configured = outcome.ErrorCode != ErrorCatalogue.Ai001, errorCode = outcome.ErrorCode, reason = outcome.Reason });
        }

        return Ok(BuildAiVerdictDto(outcome.Verdict!));
    }

    [HttpPost("runs/{id:guid}/reports/{reportId:guid}/ai-escalate")]
    public async Task<IActionResult> EscalateAiFailureToSupport(
        Guid id,
        Guid reportId,
        [FromBody] AiEscalationSendRequest? req,
        CancellationToken ct = default)
    {
        var (run, report, failure) = await ResolveReportAsync(id, reportId, ct);
        if (failure != null) return failure;

        var escalation = await _aiRestructurer.GetEscalationAsync(id, reportId, ct);
        if (escalation == null)
        {
            return BadRequest(new { success = false, message = "No failed 3-attempt AI escalation record exists for this report." });
        }

        var method = (req?.Method ?? "download").Trim().ToLowerInvariant();
        var description = $"Automated 3-attempt AI repair escalation for report '{report!.Name}' ({report.SourcePath}).\n"
            + $"Issue: {escalation.IssueSummary}\n"
            + (string.IsNullOrWhiteSpace(req?.Notes) ? string.Empty : $"\nOperator notes:\n{req.Notes.Trim()}");

        var supportReq = new BoldMigrate.Engine.Support.SupportRequest
        {
            RunId = id,
            EscalationReportId = reportId,
            IncludeAiTranscript = true,
            IncludeRunDetails = true,
            IncludeLog = true,
            IncludeSettings = true,
            Description = description.Length > 4800 ? description[..4800] : description,
            ReplyTo = req?.ReplyTo?.Trim() ?? string.Empty
        };

        var bundle = await _supportBundles.BuildSupportBundleAsync(
            supportReq,
            BoldMigrate.Engine.Support.SupportMailService.AppVersion,
            ct);

        var fileName = $"migrate-ai-escalation-{reportId:N}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";

        if (method == "smtp")
        {
            var pre = _supportMail.Precheck(supportReq);
            if (pre != null) return Ok(new { success = false, message = pre.Message });

            var sent = await _supportMail.SendSupportRequestAsync(supportReq, bundle, fileName, ct);
            return Ok(new
            {
                success = sent.Success,
                method = "smtp",
                message = sent.Message,
                recipient = sent.Recipient,
                attachment = fileName,
                attachmentBytes = bundle.Bytes.Length
            });
        }

        if (method == "mailclient")
        {
            var remote = HttpContext.Connection.RemoteIpAddress;
            if (remote != null && !IPAddress.IsLoopback(remote))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "Mail app launch is only available on the local computer." });
            }

            var pre = BoldMigrate.Engine.Support.SupportMailClientService.Precheck(supportReq);
            if (pre != null) return Ok(new { success = false, message = pre.Message });

            var dir = Path.Combine(SettingsController.ResolveDataDirectory(_settings), "support-requests");
            Directory.CreateDirectory(dir);
            var zipPath = Path.Combine(dir, fileName);
            await System.IO.File.WriteAllBytesAsync(zipPath, bundle.Bytes, ct);

            var opened = await Task.Run(() => _supportMailClient.Open(supportReq, bundle, zipPath), ct);
            return Ok(new
            {
                success = opened.Success,
                method = opened.Method,
                message = opened.Message,
                filePath = zipPath,
                attachmentBytes = bundle.Bytes.Length
            });
        }

        return File(bundle.Bytes, "application/zip", fileName);
    }

    // --- Crystal Reports AI Recovery (failed or missed conversions) ----------------------------
    //
    // Uses any configured provider in Settings -> AI (OpenAI, Anthropic, Google Gemini, or Azure
    // OpenAI). Never compares designer images; re-runs conversion + proof on failed/missed reports.

    [HttpGet("runs/{id:guid}/crystal/ai-recover")]
    public async Task<IActionResult> GetCrystalAiRecoverStatus(Guid id, CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { message = "Run not found." });

        if (!run.SourceKind.IsCrystal())
        {
            return Ok(new
            {
                applicable = false,
                configured = false,
                running = false,
                recoverable = Array.Empty<object>(),
                failedCount = 0,
                missedCount = 0,
                cleanCount = 0
            });
        }

        var providerId = BoldMigrate.Core.Configuration.MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider);
        var modelId = BoldMigrate.Engine.Ai.AiModels.ResolveModel(providerId, _settings.AiVisualModel);
        var ready = _aiVisual.Resolve();

        var items = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct))
            .Where(i => i.SourceFormat == SourceItemFormat.Rpt)
            .ToDictionary(i => i.Id);
        var records = await _store.GetReportRecordsAsync(id, ct: ct);

        var recoverable = new List<object>();
        int failedCount = 0, missedCount = 0, cleanCount = 0;

        foreach (var rec in records)
        {
            if (!items.TryGetValue(rec.CatalogItemId, out var item)) continue;
            if (string.Equals(rec.BlockReasonCode, ErrorCatalogue.Src010, StringComparison.OrdinalIgnoreCase)) continue;

            var isFailed = rec.State == ReportState.Blocked
                || string.Equals(rec.ConversionOutcome, "Failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rec.ConversionOutcome, "Blocked", StringComparison.OrdinalIgnoreCase);

            var hasMissed = !isFailed && (
                rec.Bucket == ReportBucket.NeedsReview
                || rec.FidelityNoEquivalent > 0
                || rec.FidelityUnmapped > 0
                || (rec.ConversionRate.HasValue && rec.ConversionRate.Value < 100.0)
                || string.Equals(rec.ConversionOutcome, "ConvertedWithGaps", StringComparison.OrdinalIgnoreCase));

            if (isFailed)
            {
                failedCount++;
                recoverable.Add(new
                {
                    reportId = item.Id,
                    name = item.Name,
                    path = item.SourcePath,
                    kind = "failed",
                    bucket = rec.Bucket.ToString(),
                    verdict = rec.ConversionVerdict ?? "FAILED",
                    conversionRate = rec.ConversionRate,
                    noEquivalentCount = rec.FidelityNoEquivalent,
                    unmappedCount = rec.FidelityUnmapped,
                    approximatedCount = rec.FidelityApproximated,
                    summary = rec.ConversionSummary ?? "Conversion failed"
                });
            }
            else if (hasMissed)
            {
                missedCount++;
                recoverable.Add(new
                {
                    reportId = item.Id,
                    name = item.Name,
                    path = item.SourcePath,
                    kind = "missed",
                    bucket = rec.Bucket.ToString(),
                    verdict = rec.ConversionVerdict ?? "NEEDS REVIEW",
                    conversionRate = rec.ConversionRate,
                    noEquivalentCount = rec.FidelityNoEquivalent,
                    unmappedCount = rec.FidelityUnmapped,
                    approximatedCount = rec.FidelityApproximated,
                    summary = rec.ConversionSummary ?? "Converted with missed or approximated items"
                });
            }
            else if (rec.State != ReportState.Excluded && rec.ConversionRate.HasValue)
            {
                cleanCount++;
            }
        }

        return Ok(new
        {
            applicable = true,
            configured = ready.Ok,
            provider = providerId,
            model = modelId,
            errorCode = ready.ErrorCode,
            reason = ready.Ok ? null : ready.ErrorMessage,
            running = run.Status == RunStatus.Converting,
            recoverable,
            failedCount,
            missedCount,
            cleanCount
        });
    }

    [HttpPost("runs/{id:guid}/crystal/ai-recover")]
    public async Task<IActionResult> RecoverCrystalWithAi(
        Guid id,
        [FromBody] CrystalAiRecoverRequest? req,
        CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { success = false, message = "Run not found." });

        if (!run.SourceKind.IsCrystal())
            return BadRequest(new { success = false, message = "Crystal AI recovery applies only to Crystal Reports runs." });

        if (run.Status == RunStatus.Converting)
            return Conflict(new { success = false, message = "Crystal conversion is already running for this run." });

        var providerId = BoldMigrate.Core.Configuration.MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider);
        var modelId = BoldMigrate.Engine.Ai.AiModels.ResolveModel(providerId, _settings.AiVisualModel);
        var ready = _aiVisual.Resolve();
        if (!ready.Ok)
        {
            return BadRequest(new
            {
                success = false,
                errorCode = ready.ErrorCode,
                message = ready.ErrorMessage
            });
        }

        var rptIds = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct))
            .Where(i => i.SourceFormat == SourceItemFormat.Rpt)
            .Select(i => i.Id)
            .ToHashSet();
        var records = await _store.GetReportRecordsAsync(id, ct: ct);

        List<Guid> targets;
        if (req?.ReportIds is { Length: > 0 } requested)
        {
            var reqSet = requested.ToHashSet();
            targets = records
                .Where(r => rptIds.Contains(r.CatalogItemId)
                    && reqSet.Contains(r.CatalogItemId)
                    && !string.Equals(r.BlockReasonCode, ErrorCatalogue.Src010, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.CatalogItemId)
                .Distinct()
                .ToList();
        }
        else
        {
            targets = records
                .Where(r => rptIds.Contains(r.CatalogItemId)
                    && !string.Equals(r.BlockReasonCode, ErrorCatalogue.Src010, StringComparison.OrdinalIgnoreCase)
                    && (r.State == ReportState.Blocked
                        || r.Bucket == ReportBucket.NeedsReview
                        || r.FidelityNoEquivalent > 0
                        || r.FidelityUnmapped > 0
                        || (r.ConversionRate.HasValue && r.ConversionRate.Value < 100.0)
                        || string.Equals(r.ConversionOutcome, "Failed", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(r.ConversionOutcome, "Blocked", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(r.ConversionOutcome, "ConvertedWithGaps", StringComparison.OrdinalIgnoreCase)))
                .Select(r => r.CatalogItemId)
                .Distinct()
                .ToList();
        }

        if (targets.Count == 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "No recoverable failed or missed Crystal report was selected."
            });
        }

        var overrides = new CrystalConvertOverrides(
            ReportIds: targets,
            AiEnabled: true);

        _logger.Log(LogLevel.Information, EventCodes.ConvStart, id,
            $"Queued AI recovery for {targets.Count} Crystal report(s) using {providerId} ({modelId}).", step: 2);

        QueueBackgroundWork(id, EventCodes.ConvFail, "Crystal AI recovery", (orch, token) =>
            orch.StartConversionAsync(id, overrides, token));

        return Accepted(new
        {
            success = true,
            status = "Converting",
            runId = id,
            targetedCount = targets.Count,
            provider = providerId,
            model = modelId
        });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/data-diff")]
    public async Task<IActionResult> GetReportDataDiff(Guid id, Guid reportId, CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound(new { available = false, reason = "Run not found." });

        var report = await _store.GetCatalogItemAsync(reportId, ct);
        if (report == null || report.RunId != id || report.ItemType != ItemType.Report)
            return NotFound(new { available = false, reason = "Report not found." });

        if (run.SourceKind.IsConverted())
        {
            return NotFound(new
            {
                available = false,
                reason = "Source SSRS CSV comparison does not apply to converted Crystal or Office runs. Check Evidence and Preview Pages instead."
            });
        }

        if (string.IsNullOrWhiteSpace(run.SourceServerUrl))
        {
            return NotFound(new
            {
                available = false,
                reason = "This run has no SSRS source server (local-folder import), so there is nothing to compare against."
            });
        }

        string sourceCsv;
        try
        {
            var cred = _credStore.GetSourceCredential(id.ToString());
            var source = SourceAdapterFactory.Create(run.SourceServerUrl, run.SourceApi, cred);
            using var disp = source as IDisposable;

            var bytes = await source.RenderAsync(report.SourcePath, "CSV", new Dictionary<string, string>(), ct);
            sourceCsv = System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new
            {
                available = false,
                reason = $"Could not export the SSRS report as CSV: {Redactor.RedactSecrets(ex.Message)}"
            });
        }

        string stagedCsv;
        try
        {
            var bytes = await _stagedRenderer.RenderStagedReportAsync(
                id, report.SourcePath, "CSV", new Dictionary<string, string>(), ct);

            if (bytes == null || bytes.Length == 0)
            {
                return StatusCode(502, new
                {
                    available = false,
                    reason = "The staged report produced no CSV output. Run validation first, or check the data source credentials."
                });
            }

            stagedCsv = System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new
            {
                available = false,
                reason = $"Could not export the staged report as CSV: {Redactor.RedactSecrets(ex.Message)}"
            });
        }

        var diff = BoldMigrate.Engine.Validation.DataDiffEngine.Compare(
            sourceCsv, stagedCsv, _settings.ValidationSampleRowLimit);

        return Ok(new
        {
            available = true,
            reportName = report.Name,
            reportPath = report.SourcePath,
            verdict = diff.Verdict.ToString(),
            summary = diff.Summary,
            isLayoutOnlyDifference = diff.IsLayoutOnlyDifference,
            sourceColumns = diff.SourceColumns,
            targetColumns = diff.TargetColumns,
            sourceRowCount = diff.SourceRowCount,
            targetRowCount = diff.TargetRowCount,
            cellDifferences = diff.CellDifferences,
            onlyInSource = diff.OnlyInSource,
            onlyInTarget = diff.OnlyInTarget,
            truncated = diff.Truncated
        });
    }

    // -----------------------------------------------------------------------
    // Crystal Reports (.rpt) Source, Conversion, Fidelity, Artifacts & Exports
    // -----------------------------------------------------------------------

    [HttpPost("runs/{id:guid}/crystal/credentials")]
    public async Task<IActionResult> SetCrystalCredentials(Guid id, [FromBody] CrystalCredentialsRequest req, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.DatabaseLogonsJson))
        {
            try
            {
                using var parsed = JsonDocument.Parse(req.DatabaseLogonsJson);
                if (parsed.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return BadRequest(new { success = false, message = "databaseLogonsJson must be a JSON array." });
                }
            }
            catch (JsonException)
            {
                return BadRequest(new { success = false, message = "databaseLogonsJson is not valid JSON." });
            }
        }

        var existing = _credStore.GetCrystalCredentials() ?? new CrystalCredentialSet();
        var updated = new CrystalCredentialSet
        {
            LicenseKey = req.LicenseKey != null
                ? (string.IsNullOrWhiteSpace(req.LicenseKey) ? null : req.LicenseKey.Trim())
                : existing.LicenseKey,
            IsOfflineKey = req.IsOfflineKey ?? existing.IsOfflineKey,
            DatabaseLogonsJson = req.ClearDatabaseLogons
                ? null
                : (req.DatabaseLogonsJson != null
                    ? (string.IsNullOrWhiteSpace(req.DatabaseLogonsJson) ? null : req.DatabaseLogonsJson.Trim())
                    : existing.DatabaseLogonsJson),
            AnthropicApiKey = req.ClearAnthropicKey
                ? null
                : (req.AnthropicApiKey != null
                    ? (string.IsNullOrWhiteSpace(req.AnthropicApiKey) ? null : req.AnthropicApiKey.Trim())
                    : existing.AnthropicApiKey)
        };

        _credStore.SetCrystalCredentials(updated);
        _logger.Log(LogLevel.Information, EventCodes.SecCredClear, id, "Updated Crystal conversion credentials in credential vault (secrets redacted).");

        return Ok(BuildCrystalCredentialsStatus(updated, _credStore, _settings, _aiVisual));
    }

    [HttpGet("runs/{id:guid}/crystal/credentials/status")]
    public async Task<IActionResult> GetCrystalCredentialsStatus(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        return Ok(BuildCrystalCredentialsStatus(_credStore.GetCrystalCredentials(), _credStore, _settings, _aiVisual));
    }

    private static object BuildCrystalCredentialsStatus(
        CrystalCredentialSet? creds,
        ICredentialStore credStore,
        BoldMigrate.Core.Configuration.MigrationSettings settings,
        BoldMigrate.Engine.Ai.AiProviderFactory aiVisual)
    {
        var hasVaultLicense = !string.IsNullOrWhiteSpace(creds?.LicenseKey);
        var hasEnvLicense = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY"));
        var activeProvider = BoldMigrate.Core.Configuration.MigrationSettings.NormalizeAiProvider(settings.AiVisualProvider);
        var activeModel = BoldMigrate.Engine.Ai.AiModels.ResolveModel(activeProvider, settings.AiVisualModel);
        var resolvedAi = aiVisual.Resolve(activeProvider, activeModel);

        return new
        {
            success = true,
            hasLicenseKey = hasVaultLicense || hasEnvLicense,
            isOfflineKey = creds?.IsOfflineKey ?? false,
            hasDatabaseLogons = !string.IsNullOrWhiteSpace(creds?.DatabaseLogonsJson),
            hasAiKey = resolvedAi.Ok,
            aiKeyConfigured = resolvedAi.Ok,
            aiProvider = activeProvider,
            aiModel = activeModel,
            aiProviderName = BoldMigrate.Engine.Ai.AiModels.Find(activeProvider)?.Name ?? activeProvider,
            hasAnthropicKey = resolvedAi.Ok || !string.IsNullOrWhiteSpace(creds?.AnthropicApiKey),
            licenseSource = hasVaultLicense ? "vault" : hasEnvLicense ? "environment" : "none"
        };
    }

    [HttpPost("runs/{id:guid}/crystal/discover-folder")]
    public async Task<IActionResult> DiscoverCrystalFolder(Guid id, [FromBody] CrystalDiscoverFolderRequest req, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        try
        {
            var result = await _crystalConversion.DiscoverFolderAsync(
                id, req.FolderPath, req.Recursive, req.DataFolders, ct);

            return Ok(new
            {
                success = true,
                runId = result.RunId,
                discoveredCount = result.DiscoveredCount,
                validRptCount = result.ValidRptCount,
                invalidFiles = result.InvalidFiles
            });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return BadRequest(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(new { success = false, message = Redactor.RedactSecrets(ex.Message) });
        }
    }

    [HttpPost("runs/{id:guid}/crystal/upload")]
    [RequestSizeLimit(210_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 210_000_000)]
    public async Task<IActionResult> UploadCrystalReports(Guid id, [FromForm] List<IFormFile>? files, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var formFiles = files is { Count: > 0 } ? files : Request.Form.Files.ToList();
        if (formFiles.Count == 0)
        {
            return BadRequest(new { success = false, runId = id, uploadedCount = 0, message = "No .rpt files supplied." });
        }

        const long maxPerFileBytes = 50L * 1024 * 1024;
        const long maxBatchBytes = 200L * 1024 * 1024;
        long totalBytes = 0;

        var buffered = new List<(string RawFileName, byte[] Content)>(formFiles.Count);
        var preRejected = new List<CrystalRejectedUpload>();

        foreach (var file in formFiles)
        {
            var rawName = file.FileName ?? string.Empty;
            if (file.Length <= 0)
            {
                preRejected.Add(new CrystalRejectedUpload(rawName, "File is empty."));
                continue;
            }
            if (file.Length > maxPerFileBytes)
            {
                preRejected.Add(new CrystalRejectedUpload(rawName, "File exceeds the 50 MB limit."));
                continue;
            }
            totalBytes += file.Length;
            if (totalBytes > maxBatchBytes)
            {
                return BadRequest(new { success = false, runId = id, message = "Total upload exceeds 200 MB batch limit." });
            }

            using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            buffered.Add((rawName, ms.ToArray()));
        }

        var staged = buffered.Count > 0
            ? await _crystalConversion.StageUploadedFilesAsync(id, buffered, ct)
            : new CrystalUploadStageResult(id, 0, []);

        var allRejected = preRejected.Concat(staged.RejectedFiles).ToList();
        if (staged.UploadedCount == 0 && allRejected.Count > 0)
        {
            var reasonMsg = allRejected.Count == 1
                ? allRejected[0].Reason
                : $"{allRejected.Count} file(s) rejected: {allRejected[0].Reason}";
            return BadRequest(new
            {
                success = false,
                runId = id,
                uploadedCount = 0,
                message = reasonMsg,
                rejectedFiles = allRejected
            });
        }

        return Ok(new
        {
            success = true,
            runId = id,
            uploadedCount = staged.UploadedCount,
            rejectedFiles = allRejected
        });
    }

    [HttpPost("runs/{id:guid}/crystal/convert")]
    public async Task<IActionResult> StartCrystalConversion(
        Guid id,
        [FromBody] CrystalConvertRequest? req,
        CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var overrides = req == null
            ? null
            : new CrystalConvertOverrides(
                ReportIds: req.ReportIds,
                DesignerMode: req.DesignerMode,
                KeepEvidence: req.KeepEvidence,
                AiEnabled: req.AiEnabled,
                DataFolders: req.DataFolders,
                MarkerStyle: req.MarkerStyle,
                RepairExpressions: req.RepairExpressions,
                Evidence: req.Evidence);

        QueueBackgroundWork(id, EventCodes.ConvFail, "Crystal conversion", (orch, token) =>
            orch.StartConversionAsync(id, overrides, token));

        return Accepted(new { status = "Converting", runId = id });
    }

    // -----------------------------------------------------------------------
    // Word (.docx) & PowerPoint (.pptx) Source, Upload & Conversion
    // -----------------------------------------------------------------------

    [HttpPost("runs/{id:guid}/office/upload")]
    [RequestSizeLimit(420_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 420_000_000)]
    public async Task<IActionResult> UploadOfficeDocuments(
        Guid id,
        [FromQuery] string sourceKind,
        [FromForm] List<IFormFile>? files,
        CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        if (!Enum.TryParse<SourceKind>(sourceKind, ignoreCase: true, out var parsedKind)
            || !OfficeConversionService.IsOfficeSourceKind(parsedKind))
        {
            return BadRequest(new
            {
                success = false,
                message = "sourceKind must be 'WordUpload' or 'PowerPointUpload'."
            });
        }

        var allowed = OfficeConversionService.AllowedExtensions(parsedKind);
        var formFiles = files is { Count: > 0 } ? files : Request.Form.Files.ToList();
        if (formFiles.Count == 0)
        {
            return BadRequest(new
            {
                success = false,
                runId = id,
                uploadedCount = 0,
                message = $"No {string.Join(" / ", allowed)} files supplied."
            });
        }

        const long maxBatchBytes = 400L * 1024 * 1024;
        long totalBytes = 0;

        var buffered = new List<(string RawFileName, byte[] Content)>(formFiles.Count);
        var preRejected = new List<OfficeRejectedUpload>();

        foreach (var file in formFiles)
        {
            var rawName = file.FileName ?? string.Empty;
            if (file.Length <= 0)
            {
                preRejected.Add(new OfficeRejectedUpload(rawName, "File is empty."));
                continue;
            }
            if (file.Length > OfficeConversionService.MaxFileBytes)
            {
                preRejected.Add(new OfficeRejectedUpload(rawName,
                    $"File exceeds the {OfficeConversionService.MaxFileBytes / (1024 * 1024)} MB limit."));
                continue;
            }
            totalBytes += file.Length;
            if (totalBytes > maxBatchBytes)
            {
                return BadRequest(new { success = false, runId = id, message = "Total upload exceeds the 400 MB batch limit." });
            }

            using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            buffered.Add((rawName, ms.ToArray()));
        }

        var staged = buffered.Count > 0
            ? await _officeConversion.StageUploadedFilesAsync(id, parsedKind, buffered, ct)
            : new OfficeUploadStageResult(id, parsedKind, 0, []);

        var allRejected = preRejected.Concat(staged.RejectedFiles).ToList();
        if (staged.UploadedCount == 0 && allRejected.Count > 0)
        {
            var reasonMsg = allRejected.Count == 1
                ? allRejected[0].Reason
                : $"{allRejected.Count} file(s) rejected: {allRejected[0].Reason}";
            return BadRequest(new
            {
                success = false,
                runId = id,
                uploadedCount = 0,
                message = reasonMsg,
                rejectedFiles = allRejected
            });
        }

        return Ok(new
        {
            success = true,
            runId = id,
            sourceKind = parsedKind.ToString(),
            uploadedCount = staged.UploadedCount,
            rejectedFiles = allRejected
        });
    }

    [HttpPost("runs/{id:guid}/office/convert")]
    public async Task<IActionResult> StartOfficeConversion(
        Guid id,
        [FromBody] OfficeConvertRequest? req,
        CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        if (!OfficeConversionService.IsOfficeSourceKind(run.SourceKind))
        {
            return BadRequest(new
            {
                success = false,
                message = $"Run {id} is a '{run.SourceKind}' run, so there are no Office documents to convert."
            });
        }

        var reportIds = req?.ReportIds;
        QueueBackgroundWork(id, EventCodes.ConvFail, "Office document conversion", (orch, token) =>
            orch.StartOfficeConversionAsync(id, reportIds, token));

        return Accepted(new { status = "Converting", runId = id });
    }

    /// <summary>
    /// The default selection for a proving pass: every report whose first pass left a question open,
    /// plus a 5% sample of the clean ones as a control. Without the control sample, "clean in pass A"
    /// is an assertion rather than a measurement. The sample is seeded from the run id, so reloading
    /// the page does not reshuffle it under the operator.
    /// </summary>
    [HttpGet("runs/{id:guid}/crystal/proof-selection")]
    public async Task<IActionResult> GetCrystalProofSelection(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var records = await _store.GetReportRecordsAsync(id, ct: ct);
        var names = (await _store.GetCatalogItemsAsync(id, ItemType.Report, ct))
            .ToDictionary(i => i.Id, i => i.Name);

        var converted = records
            .Where(r => !string.IsNullOrWhiteSpace(r.ConversionOutcome))
            .ToList();

        var flagged = new List<CrystalProofEntry>();
        var clean = new List<ReportRecord>();

        foreach (var r in converted)
        {
            var reasons = new List<string>();
            if (r.FidelityUnmapped > 0) reasons.Add($"{r.FidelityUnmapped} unmapped construct(s)");
            if (r.FidelityNoEquivalent > 0) reasons.Add($"{r.FidelityNoEquivalent} construct(s) with no equivalent");
            if (r.ExpressionRate is < 100) reasons.Add($"expressions {r.ExpressionRate:0.0}%");
            // DesignRate folds in DesignImagePass on the worker side, so a failed drawing comparison
            // shows up here as a design rate below 100.
            if (r.DesignRate is < 100) reasons.Add($"design {r.DesignRate:0.0}%");

            if (reasons.Count == 0)
            {
                clean.Add(r);
                continue;
            }

            flagged.Add(new CrystalProofEntry(
                r.CatalogItemId,
                names.GetValueOrDefault(r.CatalogItemId) ?? r.CatalogItemId.ToString(),
                string.Join(", ", reasons),
                false));
        }

        var sampleSize = clean.Count == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(clean.Count * 0.05));
        var rng = new Random(id.GetHashCode());
        var control = clean
            .OrderBy(_ => rng.Next())
            .Take(sampleSize)
            .Select(r => new CrystalProofEntry(
                r.CatalogItemId,
                names.GetValueOrDefault(r.CatalogItemId) ?? r.CatalogItemId.ToString(),
                "control sample",
                true))
            .ToList();

        var selection = flagged.Concat(control).ToList();

        return Ok(new
        {
            runId = id,
            convertedCount = converted.Count,
            flaggedCount = flagged.Count,
            controlCount = control.Count,
            cleanCount = clean.Count,
            reportIds = selection.Select(s => s.ReportId).ToList(),
            reports = selection
        });
    }

    [HttpGet("runs/{id:guid}/fidelity")]
    public async Task<IActionResult> GetRunFidelity(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();

        var reports = await _store.GetReportRecordsAsync(id, ct: ct);
        var findings = await _store.GetFidelityFindingsByRunAsync(id, ct);

        var grouped = findings
            .GroupBy(f => (f.Construct, f.Status))
            .OrderByDescending(g => g.Key.Status is MapStatus.Unmapped or MapStatus.NoEquivalent)
            .ThenByDescending(g => g.Count())
            .Select(g => new
            {
                construct = g.Key.Construct,
                status = g.Key.Status.ToString(),
                count = g.Count(),
                reportCount = g.Select(x => x.CatalogItemId).Distinct().Count(),
                sampleDetail = g.Select(x => x.Detail).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)),
                articleUrl = g.Select(x => x.ArticleUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
            })
            .ToList();

        return Ok(new
        {
            runId = id,
            totals = new
            {
                mapped = reports.Sum(r => r.FidelityMapped),
                approximated = reports.Sum(r => r.FidelityApproximated),
                noEquivalent = reports.Sum(r => r.FidelityNoEquivalent),
                unmapped = reports.Sum(r => r.FidelityUnmapped),
                notApplicable = reports.Sum(r => r.FidelityNotApplicable)
            },
            findingsCount = findings.Count,
            constructs = grouped
        });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/fidelity")]
    public async Task<IActionResult> GetReportFidelity(Guid id, Guid reportId, CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id) return NotFound();

        var record = await _store.GetReportRecordAsync(reportId, ct);
        var findings = await _store.GetFidelityFindingsByReportAsync(reportId, ct);

        return Ok(new
        {
            runId = id,
            reportId,
            name = item.Name,
            conversionOutcome = record?.ConversionOutcome,
            conversionVerdict = record?.ConversionVerdict,
            conversionRate = record?.ConversionRate,
            counts = new
            {
                mapped = record?.FidelityMapped ?? 0,
                approximated = record?.FidelityApproximated ?? 0,
                noEquivalent = record?.FidelityNoEquivalent ?? 0,
                unmapped = record?.FidelityUnmapped ?? 0,
                notApplicable = record?.FidelityNotApplicable ?? 0
            },
            findings = findings.Select(f => new
            {
                f.Id,
                f.Path,
                f.Construct,
                status = f.Status.ToString(),
                f.Detail,
                f.ArticleUrl,
                f.SourceExcerpt
            })
        });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/crystal-artifacts")]
    public async Task<IActionResult> GetReportCrystalArtifacts(Guid id, Guid reportId, CancellationToken ct)
    {
        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id) return NotFound();

        var artifacts = await _store.GetConversionArtifactsByReportAsync(reportId, ct);
        var stagingRoot = Path.GetFullPath(_staging.GetRunStagingPath(id));
        var prefix = stagingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        List<Dictionary<string, string>>? designChecks = null;
        List<Dictionary<string, string>>? expressions = null;

        string? ResolveArtifactPath(string kind)
        {
            var art = artifacts.FirstOrDefault(a => string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase));
            if (art == null) return null;
            var full = Path.GetFullPath(Path.Combine(stagingRoot, art.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(full) ? full : null;
        }

        var checksCsv = ResolveArtifactPath("DesignChecksCsv");
        if (checksCsv != null)
        {
            designChecks = ParseCsvRows(await System.IO.File.ReadAllTextAsync(checksCsv, ct));
        }

        var exprCsv = ResolveArtifactPath("ExpressionsCsv");
        if (exprCsv != null)
        {
            expressions = ParseCsvRows(await System.IO.File.ReadAllTextAsync(exprCsv, ct));
        }

        return Ok(new
        {
            runId = id,
            reportId,
            artifacts = artifacts.Select(a => new
            {
                a.Id,
                a.Kind,
                a.RelativePath,
                a.SizeBytes,
                createdUtc = DateTime.SpecifyKind(a.CreatedUtc, DateTimeKind.Utc),
                url = $"/api/migration/runs/{id}/reports/{reportId}/crystal-artifacts/{Uri.EscapeDataString(a.Kind)}"
            }),
            designChecks,
            expressions
        });
    }

    [HttpGet("runs/{id:guid}/reports/{reportId:guid}/crystal-artifacts/{kind}")]
    public async Task<IActionResult> DownloadReportCrystalArtifact(Guid id, Guid reportId, string kind, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(kind) ||
            kind.Contains("..", StringComparison.Ordinal) ||
            kind.Contains('/') ||
            kind.Contains('\\') ||
            kind.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return BadRequest(new { message = "Invalid artifact kind." });
        }

        var item = await _store.GetCatalogItemAsync(reportId, ct);
        if (item == null || item.RunId != id) return NotFound();

        var artifacts = await _store.GetConversionArtifactsByReportAsync(reportId, ct);
        var art = artifacts.FirstOrDefault(a =>
            string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(a.RelativePath), kind, StringComparison.OrdinalIgnoreCase));
        if (art == null) return NotFound();

        if (art.RelativePath.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(art.RelativePath))
        {
            return BadRequest(new { message = "Unsafe artifact path." });
        }

        var stagingRoot = Path.GetFullPath(_staging.GetRunStagingPath(id));
        var prefix = stagingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(stagingRoot, art.RelativePath.Replace('/', Path.DirectorySeparatorChar)));

        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Artifact path resolves outside staging root." });
        }

        if (!System.IO.File.Exists(fullPath))
        {
            return NotFound();
        }

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        var contentType = ext switch
        {
            ".png" => "image/png",
            ".pdf" => "application/pdf",
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".csv" => "text/csv; charset=utf-8",
            ".xml" or ".rdl" => "application/xml",
            ".json" => "application/json",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };

        return PhysicalFile(fullPath, contentType);
    }

    [HttpGet("runs/{id:guid}/exports/{name}")]
    public async Task<IActionResult> DownloadCrystalExport(Guid id, string name, CancellationToken ct)
    {
        var payload = await _crystalExports.ExportAsync(_store, _staging, id, name, ct);
        if (payload == null) return NotFound();

        return File(payload.Bytes, payload.ContentType, payload.DownloadFileName);
    }

    [HttpPost("runs/{id:guid}/reclassify")]
    public async Task<IActionResult> ReclassifyRun(Guid id, CancellationToken ct)
    {
        if (await _store.GetRunAsync(id, ct) == null) return NotFound();
        var count = await _orchestrator.ReclassifyRunAsync(id, ct);
        return Ok(new { success = true, runId = id, reclassifiedCount = count });
    }

    private static List<Dictionary<string, string>> ParseCsvRows(string csvText)
    {
        var records = new List<List<string>>();
        var currentRow = new List<string>();
        var currentField = new System.Text.StringBuilder();
        var inQuotes = false;

        var clean = (csvText ?? string.Empty).TrimStart('\uFEFF');
        for (var i = 0; i < clean.Length; i++)
        {
            var ch = clean[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < clean.Length && clean[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                currentRow.Add(currentField.ToString());
                currentField.Clear();
            }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < clean.Length && clean[i + 1] == '\n') i++;
                currentRow.Add(currentField.ToString());
                currentField.Clear();
                if (currentRow.Any(c => c.Length > 0))
                {
                    records.Add(currentRow);
                }
                currentRow = new List<string>();
            }
            else
            {
                currentField.Append(ch);
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            records.Add(currentRow);
        }

        if (records.Count < 2) return new List<Dictionary<string, string>>();

        var headers = records[0];
        var result = new List<Dictionary<string, string>>(records.Count - 1);
        for (var r = 1; r < records.Count; r++)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < headers.Count && c < records[r].Count; c++)
            {
                dict[headers[c]] = records[r][c];
            }
            result.Add(dict);
        }
        return result;
    }
}

public record CreateRunRequest(string? Name, string? SourceUrl, bool ForceNew = false, SourceKind? SourceKind = null);
public record CrystalCredentialsRequest(
    string? LicenseKey = null,
    bool? IsOfflineKey = null,
    string? DatabaseLogonsJson = null,
    string? AnthropicApiKey = null,
    bool ClearAnthropicKey = false,
    bool ClearDatabaseLogons = false);
public record OfficeConvertRequest(List<Guid>? ReportIds = null);

/// <summary><c>Refresh</c> forces a new call even when a good verdict is already cached.</summary>
public record AiVisualVerdictRequest(bool Refresh = false, string? PairId = null);

public record CrystalAiRecoverRequest(Guid[]? ReportIds = null);
public record CrystalDiscoverFolderRequest(string FolderPath, bool Recursive = true, List<string>? DataFolders = null);
public record CrystalConvertRequest(
    List<Guid>? ReportIds = null,
    string? DesignerMode = null,
    bool? KeepEvidence = null,
    bool? AiEnabled = null,
    List<string>? DataFolders = null,
    string? MarkerStyle = null,
    bool? RepairExpressions = null,
    /// <summary>"full", "essential" or "none"; omitted uses Conversion.Evidence. A proving pass
    /// over already-converted reports sends ReportIds together with "full".</summary>
    string? Evidence = null);
/// <summary>One row of the default proving selection: why this report is in it, and whether it is
/// there because something looked wrong or as part of the clean-report control sample.</summary>
public record CrystalProofEntry(Guid ReportId, string Name, string Reason, bool Control);
public record CredentialModeRequest(string CredentialMode);
public record ConnectRequest(string SourceUrl, string? Username = null, string? Password = null, string? AuthMode = "Integrated", string? CredentialMode = null);
public record ConnectDestinationRequest(string DestinationUrl, string? Email = null, string? Password = null, string? BearerToken = null);
public record DataSourceCredentialRequest(string? UserName = null, string? Password = null, string? CredentialRetrieval = null, string? ConnectString = null, bool? TrustServerCertificate = null);
/// <summary>The account one report's embedded connection should use. No ConnectString: an embedded
/// connection is rewritten through the remap endpoint, never through the credential editor.</summary>
/// <summary>How much sample data the Step 2 viewer should invent. Preview only - it never touches a
/// staged file or the uploaded report.</summary>
public record SampleDataOptionsRequest(int? RowsPerDataset = null, int? RandomSeed = null);
public record EmbeddedDataSourceCredentialRequest(
    string? DataSourceName = null,
    string? UserName = null,
    string? Password = null,
    string? CredentialRetrieval = null);
public record RemapEmbeddedDataSourcesRequest(
    Guid[]? ReportIds = null,
    string[]? DataSourceNames = null,
    string? FindServer = null,
    string? ReplaceServer = null,
    string? FindDatabase = null,
    string? ReplaceDatabase = null,
    string? RawFind = null,
    string? RawReplace = null,
    bool DryRun = true);
public record ApproveRequest(string? UserId, string? UserName, string? Comment);
public record SelectReportsRequest(Guid[]? SelectedReportIds);
public record DeleteDestinationReportsRequest(Guid[]? ReportIds = null, string[]? Sections = null, bool DeleteAll = false, bool DeleteCategories = false);
public record BulkRemapDataSourcesRequest(
    Guid[]? DataSourceIds = null,
    string? FindServer = null,
    string? ReplaceServer = null,
    string? FindDatabase = null,
    string? ReplaceDatabase = null,
    string? RawFind = null,
    string? RawReplace = null,
    string? CredentialRetrieval = null,
    string? UserName = null,
    string? Password = null,
    bool? TrustServerCertificate = null,
    bool DryRun = false);
public record RebindReferenceRequest(string ReferenceType, string? OldReference, string NewReference);
public record AiFixRequest(
    string? UserPrompt = null,
    bool AllowQueryEdits = false,
    bool AutoApplySafeFixes = false,
    bool IncludeVisuals = true,
    bool SingleImageLayoutAuditOnly = false,
    bool AllowIterativeOnAccepted = false,
    Dictionary<string, string>? Parameters = null);
public record AiAutoFixBulkRequest(
    Guid[]? ReportIds = null,
    string? UserPrompt = null,
    bool AllowQueryEdits = false,
    bool? AutoApplySafeFixes = null,
    bool IncludeVisuals = true);
public record AiEscalationSendRequest(
    string? Method = "download",
    string? ReplyTo = null,
    string? Notes = null);
