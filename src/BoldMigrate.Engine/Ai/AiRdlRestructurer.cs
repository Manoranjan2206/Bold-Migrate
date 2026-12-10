using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Preview;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Ai;

/// <summary>Parameters for a single AI report repair / layout optimization run.</summary>
public sealed class AiRepairRequest
{
    public string? UserPrompt { get; init; }
    public bool AllowQueryEdits { get; init; }
    public bool AutoApplySafeFixes { get; init; }
    public bool IncludeVisuals { get; init; } = true;
    public bool SingleImageLayoutAuditOnly { get; init; }
    public bool AllowIterativeOnAccepted { get; init; }
    public Dictionary<string, string>? Parameters { get; init; }
    public IReadOnlyList<string>? RuntimeErrors { get; init; }
}

/// <summary>
/// Unified AI RDL repair, query-adjustment, and layout-optimization engine across ALL sources
/// (SSRS, Local RDL, Crystal Reports, Word, and PowerPoint).
///
/// <para>Features:</para>
/// <list type="bullet">
/// <item><b>Privacy Masking:</b> Uses <see cref="AiMaskSession"/> before outbound calls and
/// deterministically remaps tokens back onto the real report.</item>
/// <item><b>3-Attempt Self-Healing Verification Loop:</b> Each attempt applies XML-safe edits and
/// verifies against Bold Reports RDL DOM + local report execution. Failures feed back into the next
/// attempt (max 3).</item>
/// <item><b>Gated Query Fixes &amp; Auto-Fix:</b> Safe layout/style/expression fixes can auto-apply
/// when opt-in Auto-Fix is enabled (keeping <c>.original.rdl</c> for Revert); Query/Field edits
/// always pause in <c>Ready</c> state for explicit operator approval.</item>
/// <item><b>Support Escalation on 3rd Failure:</b> When all attempts fail to produce a verified fix,
/// builds a redacted <see cref="AiEscalationRecord"/> with the full 3-attempt Q&amp;A transcript for
/// 1-click Support escalation.</item>
/// </list>
/// </summary>
public sealed class AiRdlRestructurer
{
    public const string FolderName = "ai-restructure";

    /// <summary>Ceiling for outbound RDL prompt text (larger reports automatically switch to skeleton + targeted slices).</summary>
    public const int MaxRdlBytes = 512 * 1024;

    /// <summary>Hard ceiling on raw staged RDL before XML load.</summary>
    public const int MaxRawRdlBytes = 8 * 1024 * 1024;

    /// <summary>Findings beyond this are trimmed worst-first.</summary>
    public const int MaxFindings = 60;

    public static class States
    {
        public const string Running = "Running";
        public const string Ready = "Ready";
        public const string NoChanges = "NoChanges";
        public const string NeedsParameters = "NeedsParameters";
        public const string Failed = "Failed";
        public const string Accepted = "Accepted";
        public const string Reverted = "Reverted";
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static readonly ConcurrentDictionary<Guid, byte> BulkRuns = new();

    private readonly AiProviderFactory _providers;
    private readonly IMigrationStore _store;
    private readonly IStagingStore _staging;
    private readonly MigrationSettings _settings;
    private readonly MigrationLogger _logger;
    private readonly IRdlVerificationGate? _verificationGate;
    private readonly IRenderLogStore? _renderLogs;

    public AiRdlRestructurer(
        AiProviderFactory providers,
        IMigrationStore store,
        IStagingStore staging,
        MigrationSettings settings,
        MigrationLogger logger,
        IRdlVerificationGate? verificationGate = null,
        IRenderLogStore? renderLogs = null)
    {
        _providers = providers;
        _store = store;
        _staging = staging;
        _settings = settings;
        _logger = logger;
        _verificationGate = verificationGate;
        _renderLogs = renderLogs;
    }

    public sealed class AttemptTranscript
    {
        public int AttemptNumber { get; set; }
        public string QuestionSummary { get; set; } = string.Empty;
        public string MaskedPromptSent { get; set; } = string.Empty;
        public string RawAnswerJson { get; set; } = string.Empty;
        public string AiSummary { get; set; } = string.Empty;
        public List<RdlEditOutcome> EditOutcomes { get; set; } = [];
        public List<UnresolvedFinding> Unresolved { get; set; } = [];
        public bool DomValid { get; set; }
        public bool RenderVerified { get; set; }
        public bool VerificationPassed { get; set; }
        public List<string> VerificationErrors { get; set; } = [];
        public int? InputTokens { get; set; }
        public int? OutputTokens { get; set; }
        public long DurationMs { get; set; }
    }

    public sealed class UnresolvedFinding
    {
        public string Finding { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }

    public sealed class Plan
    {
        public Guid ReportId { get; set; }
        public string ReportName { get; set; } = string.Empty;
        public string Status { get; set; } = States.Running;
        public string ProviderId { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? UserPrompt { get; set; }
        public double? ConversionRate { get; set; }
        public int FindingsConsidered { get; set; }
        public List<RdlEditOutcome> Edits { get; set; } = [];
        public List<UnresolvedFinding> Unresolved { get; set; } = [];
        public int Applied { get; set; }
        public int Skipped { get; set; }
        public int AttemptsUsed { get; set; }
        public int MaxAttempts { get; set; } = 3;
        public List<AttemptTranscript> Attempts { get; set; } = [];
        public bool ContainsQueryChanges { get; set; }
        public bool RequiresExplicitApproval { get; set; }
        public string? OriginalQuerySummary { get; set; }
        public string? UpdatedQuerySummary { get; set; }
        public bool VerifiedDom { get; set; }
        public bool VerifiedRender { get; set; }
        public bool AutoApplied { get; set; }
        public bool EscalationReady { get; set; }
        public string? EscalationReason { get; set; }
        public List<RdlParameterPrompt> MissingParameters { get; set; } = [];
        public int MaskedTokensCount { get; set; }
        public int? InputTokens { get; set; }
        public int? OutputTokens { get; set; }
        public long DurationMs { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
        public bool HasCandidate { get; set; }
        public bool HasOriginal { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime? AcceptedUtc { get; set; }
        public DateTime? RevertedUtc { get; set; }

        [JsonIgnore]
        public bool StopsBulk { get; set; }
    }

    public sealed class AiEscalationRecord
    {
        public Guid RunId { get; set; }
        public Guid ReportId { get; set; }
        public string ReportName { get; set; } = string.Empty;
        public string ReportPath { get; set; } = string.Empty;
        public string SourceKind { get; set; } = string.Empty;
        public string? BlockReasonCode { get; set; }
        public string ProviderId { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string IssueSummary { get; set; } = string.Empty;
        public List<string> RuntimeErrors { get; set; } = [];
        public List<string> FidelityIssues { get; set; } = [];
        public List<AttemptTranscript> Attempts { get; set; } = [];
        public string OriginalRdlRedacted { get; set; } = string.Empty;
        public string? LastCandidateRdlRedacted { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed record ActionResult(bool Ok, string Message, Plan? Plan);

    public static bool IsBulkRunning(Guid runId) => BulkRuns.ContainsKey(runId);
    public static bool TryBeginBulk(Guid runId) => BulkRuns.TryAdd(runId, 0);
    public static void EndBulk(Guid runId) => BulkRuns.TryRemove(runId, out _);

    private string Folder(Guid runId) => Path.Combine(_staging.GetRunStagingPath(runId), FolderName);
    private string PlanPath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.plan.json");
    public string CandidatePath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.candidate.rdl");
    public string OriginalPath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.original.rdl");
    public string EscalationPath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.escalation.json");

    public async Task<Plan?> GetPlanAsync(Guid runId, Guid reportId, CancellationToken ct = default)
    {
        var path = PlanPath(runId, reportId);
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<Plan>(stream, Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<Plan>> GetPlansAsync(Guid runId, CancellationToken ct = default)
    {
        var folder = Folder(runId);
        if (!Directory.Exists(folder)) return [];

        var plans = new List<Plan>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.plan.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileName(file).Split('.')[0], "N", out var reportId)) continue;
            var plan = await GetPlanAsync(runId, reportId, ct);
            if (plan != null) plans.Add(plan);
        }
        return plans;
    }

    public async Task<AiEscalationRecord?> GetEscalationAsync(Guid runId, Guid reportId, CancellationToken ct = default)
    {
        var path = EscalationPath(runId, reportId);
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<AiEscalationRecord>(stream, Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private async Task SavePlanAsync(Guid runId, Plan plan, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder(runId));
        plan.HasCandidate = File.Exists(CandidatePath(runId, plan.ReportId));
        plan.HasOriginal = File.Exists(OriginalPath(runId, plan.ReportId));
        var path = PlanPath(runId, plan.ReportId);
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(plan, Json), ct);
        File.Move(temp, path, overwrite: true);
    }

    private async Task SaveEscalationAsync(Guid runId, AiEscalationRecord escalation, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder(runId));
        var path = EscalationPath(runId, escalation.ReportId);
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(escalation, Json), ct);
        File.Move(temp, path, overwrite: true);
    }

    private void ClearEscalationFile(Guid runId, Guid reportId)
    {
        try
        {
            var path = EscalationPath(runId, reportId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Non-fatal cleanup.
        }
    }

    /// <summary>
    /// Selects all reports in a run that are eligible for AI repair / Auto-Fix &amp; Verify:
    /// reports with compatibility issues (`NeedsReview`/`Blocked`), low conversion rate (&lt;100%),
    /// unmapped fidelity findings, failed/flagged visual validation, or runtime render errors.
    /// Already accepted repairs are skipped so bulk runs don't overwrite approved changes.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> SelectBelowFullAsync(Guid runId, CancellationToken ct = default)
    {
        var reports = await _store.GetCatalogItemsAsync(runId, ItemType.Report, ct);
        var records = (await _store.GetReportRecordsAsync(runId, ct: ct)).ToDictionary(r => r.CatalogItemId);
        var plans = (await GetPlansAsync(runId, ct)).ToDictionary(p => p.ReportId);

        var selected = new List<Guid>();
        foreach (var report in reports)
        {
            if (string.IsNullOrWhiteSpace(report.StagedFilePath) || !File.Exists(report.StagedFilePath)) continue;
            if (report.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) continue;
            if (plans.TryGetValue(report.Id, out var plan) && plan.Status == States.Accepted) continue;

            records.TryGetValue(report.Id, out var record);
            if (record?.State == ReportState.Excluded) continue;

            var hasIssue = record?.Bucket is ReportBucket.NeedsReview or ReportBucket.Blocked
                || record?.State is ReportState.Blocked or ReportState.AwaitingReview or ReportState.UploadFailed
                || (record?.ConversionRate is { } rate && rate < 100);

            if (!hasIssue)
            {
                var findings = await _store.GetFidelityFindingsByReportAsync(report.Id, ct);
                hasIssue = findings.Any(NeedsWork);
            }

            if (!hasIssue)
            {
                var valResults = await _store.GetValidationResultsAsync(report.Id, ct);
                var latest = valResults.FirstOrDefault();
                if (latest != null && (!string.Equals(latest.RenderStatus, "Passed", StringComparison.OrdinalIgnoreCase)
                    || (latest.VisualSimilarity.HasValue && latest.VisualSimilarity.Value < _settings.ValidationVisualSimilarityThreshold)))
                {
                    hasIssue = true;
                }
            }

            if (!hasIssue && _renderLogs != null)
            {
                var rLogs = _renderLogs.GetEntries(runId, report.SourcePath);
                if (rLogs.Any(l => l.ErrorType.Contains("Error", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(l.ExceptionMessage)))
                {
                    hasIssue = true;
                }
            }

            if (hasIssue) selected.Add(report.Id);
        }
        return selected;
    }

    private static bool NeedsWork(FidelityFinding f) =>
        f.Status is MapStatus.Approximated or MapStatus.NoEquivalent or MapStatus.Unmapped;

    public Task RestructureManyAsync(Guid runId, IReadOnlyCollection<Guid> reportIds, CancellationToken ct = default, bool begun = false) =>
        RestructureManyAsync(runId, reportIds, new AiRepairRequest(), ct, begun);

    public async Task RestructureManyAsync(
        Guid runId,
        IReadOnlyCollection<Guid> reportIds,
        AiRepairRequest request,
        CancellationToken ct = default,
        bool begun = false)
    {
        if (!begun && !TryBeginBulk(runId)) return;
        try
        {
            var run = await _store.GetRunAsync(runId, ct);
            if (run == null) return;

            foreach (var reportId in reportIds)
            {
                ct.ThrowIfCancellationRequested();
                var report = await _store.GetCatalogItemAsync(reportId, ct);
                if (report == null || report.RunId != runId || report.ItemType != ItemType.Report) continue;

                var plan = await RepairAsync(run, report, request, ct);
                if (plan.StopsBulk) break;
            }
        }
        finally
        {
            EndBulk(runId);
        }
    }

    public Task<Plan> RestructureAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default) =>
        RepairAsync(run, report, new AiRepairRequest(), ct);

    public async Task<Plan> RepairAsync(
        MigrationRun run,
        CatalogItem report,
        AiRepairRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);
        request ??= new AiRepairRequest();

        var totalSw = Stopwatch.StartNew();
        var record = await _store.GetReportRecordAsync(report.Id, ct);
        var previous = await GetPlanAsync(run.Id, report.Id, ct);
        var maxAttempts = Math.Clamp(_settings.AiAutoFixMaxAttempts, 1, 3);

        var plan = new Plan
        {
            ReportId = report.Id,
            ReportName = report.Name,
            ConversionRate = record?.ConversionRate,
            UserPrompt = string.IsNullOrWhiteSpace(request.UserPrompt) ? null : request.UserPrompt.Trim(),
            MaxAttempts = maxAttempts,
            Status = States.Running
        };

        if (previous?.Status == States.Accepted && !request.AllowIterativeOnAccepted)
        {
            return await RefuseAsync(run, report, plan,
                "This report's last AI repair was accepted. Revert it first to start fresh from the baseline RDL, or submit an explicit follow-up prompt.");
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null)
        {
            return await RefuseAsync(run, report, plan, "This report has no staged RDL file. Discover or convert it first.");
        }

        var rdl = await File.ReadAllBytesAsync(rdlPath, ct);
        if (rdl.Length > MaxRawRdlBytes)
        {
            return await RefuseAsync(run, report, plan,
                $"The staged RDL is {rdl.Length / 1024} KB (over the {MaxRawRdlBytes / 1024} KB limit). Edit it in the designer instead.");
        }

        var doc = RdlEditApplier.Load(rdl, out var loadError);
        if (doc == null)
        {
            return await RefuseAsync(run, report, plan, loadError ?? "The RDL could not be read.");
        }

        // Gather all diagnostic inputs across conversion, rules, validation, visual review, and runtime logs.
        var findings = (await _store.GetFidelityFindingsByReportAsync(report.Id, ct))
            .Where(NeedsWork)
            .OrderBy(f => f.Status switch { MapStatus.Unmapped => 0, MapStatus.NoEquivalent => 1, _ => 2 })
            .Take(MaxFindings)
            .ToList();

        var validationResults = await _store.GetValidationResultsAsync(report.Id, ct);
        var latestValidation = validationResults.FirstOrDefault();
        var visualVerdict = await _store.GetAiVisualVerdictAsync(report.Id, ct);

        var runtimeErrors = new List<string>();
        if (request.RuntimeErrors != null) runtimeErrors.AddRange(request.RuntimeErrors);
        if (_renderLogs != null)
        {
            runtimeErrors.AddRange(_renderLogs.GetEntries(run.Id, report.SourcePath)
                .Where(e => !string.IsNullOrWhiteSpace(e.Message) || !string.IsNullOrWhiteSpace(e.ExceptionMessage))
                .Select(e => $"[{e.ErrorType}] {e.Message}" + (string.IsNullOrWhiteSpace(e.ExceptionMessage) ? "" : $" ({e.ExceptionMessage})")));
        }
        if (latestValidation != null && !string.IsNullOrWhiteSpace(latestValidation.ErrorMessage)
            && !string.Equals(latestValidation.RenderStatus, "Passed", StringComparison.OrdinalIgnoreCase))
        {
            runtimeErrors.Add($"Validation ({latestValidation.RenderStatus}): {latestValidation.ErrorMessage}");
        }
        runtimeErrors = runtimeErrors.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();

        var compatibilityNotes = new List<string>();
        if (record != null)
        {
            if (!string.IsNullOrWhiteSpace(record.BlockReasonCode))
            {
                compatibilityNotes.Add($"Rule code {record.BlockReasonCode} ({record.Bucket})");
            }
            else if (record.Bucket is ReportBucket.NeedsReview or ReportBucket.Blocked)
            {
                compatibilityNotes.Add($"Classification bucket is {record.Bucket}");
            }

            if (record.ConversionRate is { } convRate && convRate < 100)
            {
                compatibilityNotes.Add($"Conversion rate measured at {convRate:0.#}% (< 100%)");
            }

            if (!string.IsNullOrWhiteSpace(record.ConversionSummary) && record.Bucket != ReportBucket.Clean)
            {
                compatibilityNotes.Add(record.ConversionSummary);
            }
        }

        var hasVisualDifferences = visualVerdict is { Status: "Ok" } && !visualVerdict.LayoutOnly;
        var hasPrompt = !string.IsNullOrWhiteSpace(request.UserPrompt);

        if (findings.Count == 0 && runtimeErrors.Count == 0 && compatibilityNotes.Count == 0 && !hasVisualDifferences && !hasPrompt && !request.SingleImageLayoutAuditOnly)
        {
            plan.Status = States.NoChanges;
            plan.Summary = "Every construct mapped cleanly and no errors or visual issues were detected, so there is nothing for AI to repair.";
            await SavePlanAsync(run.Id, plan, ct);
            return plan;
        }

        // If live execution verification is needed and report parameters lack defaults, ask the operator first.
        if ((request.AllowQueryEdits || request.AutoApplySafeFixes) && _verificationGate != null)
        {
            var missingParams = _verificationGate.InspectMissingParameters(rdl, request.Parameters);
            if (missingParams.Count > 0 && (request.Parameters == null || request.Parameters.Count == 0))
            {
                plan.Status = States.NeedsParameters;
                plan.MissingParameters = missingParams.ToList();
                plan.Summary = $"This report requires {missingParams.Count} parameter value(s) to execute and verify fixes locally.";
                return plan;
            }
        }

        plan.FindingsConsidered = findings.Count;

        var resolution = _providers.Resolve();
        if (!resolution.Ok)
        {
            plan.ErrorCode = resolution.ErrorCode;
            plan.StopsBulk = true;
            return await RefuseAsync(run, report, plan, resolution.ErrorMessage ?? "No AI provider is configured.");
        }

        var used = (await GetPlansAsync(run.Id, ct)).Count(p => p.ReportId != report.Id && !string.IsNullOrEmpty(p.Model));
        var reviews = (await _store.GetAiVisualVerdictsByRunAsync(run.Id, ct)).Count;
        if (used + reviews >= _settings.AiVisualMaxPerRun)
        {
            plan.StopsBulk = true;
            return await RefuseAsync(run, report, plan,
                $"This run has used its {_settings.AiVisualMaxPerRun} AI calls. Raise Ai.Visual.MaxPerRun in Settings -> AI Review to continue.");
        }

        var provider = resolution.Provider!;
        plan.ProviderId = provider.ProviderId;
        plan.Model = provider.Model;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, request.AutoApplySafeFixes ? EventCodes.ConvAiAutoFix : EventCodes.ConvAiRestructure, run.Id,
            $"Starting up to {maxAttempts}-attempt verified AI repair for '{report.Name}' via {provider.ProviderId}/{provider.Model}.",
            itemPath: report.SourcePath);

        var images = request.IncludeVisuals
            ? await ResolveImagesAsync(run, report, rdl, request.SingleImageLayoutAuditOnly, ct)
            : [];

        var earlierSummaries = new List<AiRepairAttemptSummary>();
        RdlEditResult? lastApplied = null;
        RdlVerificationResult? lastVerification = null;
        byte[]? lastCandidateBytes = null;
        var totalInTokens = 0;
        var totalOutTokens = 0;
        var providerFailureStopped = false;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            plan.AttemptsUsed = attempt;

            // Mask outbound context cleanly using Tier 1 + Tier 2 privacy masker.
            var maskSession = new AiMaskSession(new AiMaskOptions(StrictMasking: _settings.AiPrivacyStrictMasking));
            var (maskedRdl, maskedDataSets) = maskSession.PrepareRdl(doc);
            plan.MaskedTokensCount = Math.Max(plan.MaskedTokensCount, maskSession.MaskedTokenCount);

            var focusTerms = findings.Select(f => f.Path ?? f.Construct)
                .Concat(runtimeErrors)
                .Concat(hasPrompt ? [request.UserPrompt!] : Array.Empty<string>());
            var outboundRdl = RdlSkeletonExtractor.ExtractFocusedContext(maskedRdl, focusTerms, MaxRdlBytes);

            var maskedFindings = findings.Select(f => new FidelityFinding
            {
                Id = f.Id,
                RunId = f.RunId,
                CatalogItemId = f.CatalogItemId,
                Construct = f.Construct,
                Status = f.Status,
                Path = f.Path,
                Detail = maskSession.MaskExternalText(f.Detail),
                SourceExcerpt = maskSession.MaskExternalText(f.SourceExcerpt)
            }).ToList();

            var maskedRuntimeErrors = runtimeErrors.Select(maskSession.MaskExternalText).ToList();
            var maskedCompatNotes = compatibilityNotes.Select(maskSession.MaskExternalText).ToList();
            var maskedPrompt = hasPrompt ? maskSession.MaskExternalText(request.UserPrompt) : null;

            var userContext = AiRestructurePrompt.Context(
                report,
                record,
                run.SourceKind,
                maskedFindings,
                maskedDataSets,
                outboundRdl,
                maskedRuntimeErrors,
                maskedCompatNotes,
                visualVerdict,
                maskedPrompt,
                earlierSummaries);

            var systemPrompt = AiRestructurePrompt.System(run.SourceKind, request.AllowQueryEdits, request.SingleImageLayoutAuditOnly);
            var aiRequest = new AiVisionRequest
            {
                Model = provider.Model,
                SystemPrompt = systemPrompt,
                UserText = userContext,
                Images = images,
                Schema = AiRestructurePrompt.Schema,
                MaxOutputTokens = Encoding.UTF8.GetByteCount(outboundRdl) > 240_000 ? 4096 : 8192
            };

            var transcript = new AttemptTranscript
            {
                AttemptNumber = attempt,
                QuestionSummary = $"Attempt {attempt}: {findings.Count} finding(s), {runtimeErrors.Count} runtime error(s), queryRepair={request.AllowQueryEdits}",
                MaskedPromptSent = Redactor.RedactSecrets(userContext)
            };
            plan.Attempts.Add(transcript);

            var aiResult = await provider.CompleteAsync(aiRequest, ct);
            transcript.DurationMs = aiResult.DurationMs;
            transcript.InputTokens = aiResult.InputTokens;
            transcript.OutputTokens = aiResult.OutputTokens;
            if (aiResult.InputTokens.HasValue) totalInTokens += aiResult.InputTokens.Value;
            if (aiResult.OutputTokens.HasValue) totalOutTokens += aiResult.OutputTokens.Value;

            if (!aiResult.Success)
            {
                var safeErr = Redactor.RedactSecrets(aiResult.ErrorMessage ?? "The provider could not answer.");
                transcript.VerificationErrors.Add(safeErr);
                plan.ErrorCode = aiResult.ErrorCode;
                plan.ErrorMessage = safeErr;
                plan.Summary = safeErr;
                providerFailureStopped = true;
                break;
            }

            transcript.RawAnswerJson = Redactor.RedactSecrets(aiResult.Json ?? string.Empty);

            if (!AiRestructurePrompt.TryParsePlan(aiResult.Json, out var aiSummary, out var rawEdits, out var unresolved, out var parseError))
            {
                var safeParseErr = parseError ?? "The AI returned an unreadable plan.";
                transcript.VerificationErrors.Add(safeParseErr);
                earlierSummaries.Add(new AiRepairAttemptSummary(attempt, string.Empty, [safeParseErr], []));
                continue;
            }

            transcript.AiSummary = maskSession.UnmaskPlain(aiSummary);
            plan.Summary = transcript.AiSummary;
            plan.Unresolved = unresolved.Select(u => new UnresolvedFinding
            {
                Finding = maskSession.UnmaskPlain(u.Finding),
                Reason = maskSession.UnmaskPlain(u.Reason)
            }).ToList();
            transcript.Unresolved = plan.Unresolved.ToList();

            // Deterministically remap any masked field/param/literal tokens back to real report values.
            var unmaskedEdits = new List<RdlEdit>();
            var unmaskErrors = new List<string>();
            foreach (var rawEdit in rawEdits)
            {
                var (unmasked, unmaskErr) = maskSession.UnmaskEdit(rawEdit);
                if (unmaskErr != null)
                {
                    unmaskErrors.Add(unmaskErr);
                }
                else
                {
                    unmaskedEdits.Add(unmasked);
                }
            }

            if (unmaskedEdits.Count == 0 && rawEdits.Count == 0)
            {
                transcript.VerificationErrors.Add("The model proposed 0 edits.");
                earlierSummaries.Add(new AiRepairAttemptSummary(attempt, transcript.AiSummary, ["No edits were proposed."], []));
                continue;
            }

            var applied = RdlEditApplier.Apply(rdl, unmaskedEdits, new RdlApplyOptions(request.AllowQueryEdits));
            lastApplied = applied;
            transcript.EditOutcomes = applied.Outcomes.ToList();

            var skippedReasons = applied.Outcomes.Where(o => !o.Applied).Select(o => $"{o.Target}: {o.Message}").Concat(unmaskErrors).ToList();

            if (applied.Rdl == null)
            {
                var applyErr = applied.Error ?? "No edit could be applied safely.";
                transcript.VerificationErrors.Add(applyErr);
                transcript.VerificationErrors.AddRange(skippedReasons.Take(5));
                earlierSummaries.Add(new AiRepairAttemptSummary(attempt, transcript.AiSummary, transcript.VerificationErrors, skippedReasons));
                continue;
            }

            lastCandidateBytes = applied.Rdl;

            // Verify against Bold Reports DOM & local execution when gate is present.
            if (_verificationGate != null)
            {
                var shouldExecute = request.AllowQueryEdits || request.AutoApplySafeFixes || runtimeErrors.Count > 0;
                var verification = await _verificationGate.VerifyAsync(run, report, applied.Rdl, request.Parameters, shouldExecute, ct);
                lastVerification = verification;
                transcript.DomValid = verification.DomValid;
                transcript.RenderVerified = verification.RenderVerified;
                transcript.VerificationPassed = verification.Passed;
                transcript.VerificationErrors.AddRange(verification.Errors);

                if (!verification.Passed)
                {
                    earlierSummaries.Add(new AiRepairAttemptSummary(attempt, transcript.AiSummary, verification.Errors, skippedReasons));
                    continue;
                }
            }
            else
            {
                transcript.DomValid = true;
                transcript.VerificationPassed = true;
            }

            // Success! Persist verified candidate and decide whether to auto-apply or hold for approval.
            plan.InputTokens = totalInTokens > 0 ? totalInTokens : null;
            plan.OutputTokens = totalOutTokens > 0 ? totalOutTokens : null;
            plan.DurationMs = totalSw.ElapsedMilliseconds;
            plan.Edits = applied.Outcomes.ToList();
            plan.Applied = applied.Applied;
            plan.Skipped = applied.Skipped;
            plan.ContainsQueryChanges = applied.AppliedQueryOrFieldEdit;
            plan.RequiresExplicitApproval = applied.AppliedQueryOrFieldEdit;
            plan.OriginalQuerySummary = applied.OriginalQuerySummary;
            plan.UpdatedQuerySummary = applied.UpdatedQuerySummary;
            plan.VerifiedDom = transcript.DomValid;
            plan.VerifiedRender = transcript.RenderVerified;

            Directory.CreateDirectory(Folder(run.Id));
            var candidatePath = CandidatePath(run.Id, report.Id);
            await File.WriteAllBytesAsync(candidatePath, applied.Rdl, ct);

            // Auto-apply verified non-query fixes when opt-in Auto-Fix & Verify requested it.
            ClearEscalationFile(run.Id, report.Id);
            if (request.AutoApplySafeFixes && !applied.AppliedQueryOrFieldEdit)
            {
                plan.Status = States.Ready;
                await SavePlanAsync(run.Id, plan, ct);
                var acceptResult = await AcceptAsync(run, report, ct);
                if (acceptResult.Ok && acceptResult.Plan != null)
                {
                    acceptResult.Plan.AutoApplied = true;
                    await SavePlanAsync(run.Id, acceptResult.Plan, ct);
                    return acceptResult.Plan;
                }
            }

            plan.Status = States.Ready;
            await SavePlanAsync(run.Id, plan, ct);

            _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructure, run.Id,
                $"AI repair for '{report.Name}' succeeded on attempt {attempt}/{maxAttempts} ({plan.Applied} applied, queryChanged={plan.ContainsQueryChanges}).",
                itemPath: report.SourcePath, durationMs: plan.DurationMs, outcome: States.Ready);

            return plan;
        }

        // All attempts failed (or provider returned an error).
        plan.InputTokens = totalInTokens > 0 ? totalInTokens : null;
        plan.OutputTokens = totalOutTokens > 0 ? totalOutTokens : null;
        plan.DurationMs = totalSw.ElapsedMilliseconds;

        if (providerFailureStopped)
        {
            return await FailAsync(run, report, plan, plan.ErrorMessage ?? "The AI provider could not answer.");
        }

        // If no edits applied at all and no errors occurred other than 0 edits, check if we should escalate.
        plan.Edits = lastApplied?.Outcomes.ToList() ?? [];
        plan.Applied = lastApplied?.Applied ?? 0;
        plan.Skipped = lastApplied?.Skipped ?? 0;
        plan.VerifiedDom = lastVerification?.DomValid ?? false;
        plan.VerifiedRender = lastVerification?.RenderVerified ?? false;
        plan.ErrorCode = ErrorCatalogue.Ai004;

        var finalErr = plan.Attempts.LastOrDefault()?.VerificationErrors.FirstOrDefault()
            ?? "AI could not produce a verified fix after " + maxAttempts + " attempt(s).";

        // Build redacted Escalation Package after exhausting all maxAttempts (3 tries).
        var escalationReason = $"All {maxAttempts} AI repair attempt(s) could not fix and verify '{report.Name}': {finalErr}";
        plan.EscalationReady = true;
        plan.EscalationReason = escalationReason;

        var origMask = new AiMaskSession(new AiMaskOptions(StrictMasking: false));
        var (redactedOrig, _) = origMask.PrepareRdl(doc);
        string? redactedLastCandidate = null;
        if (lastCandidateBytes != null)
        {
            var candDoc = RdlEditApplier.Load(lastCandidateBytes, out _);
            if (candDoc != null)
            {
                redactedLastCandidate = new AiMaskSession(new AiMaskOptions(StrictMasking: false)).PrepareRdl(candDoc).OutboundRdl;
            }
        }

        var escalation = new AiEscalationRecord
        {
            RunId = run.Id,
            ReportId = report.Id,
            ReportName = report.Name,
            ReportPath = report.SourcePath,
            SourceKind = run.SourceKind.ToString(),
            BlockReasonCode = record?.BlockReasonCode,
            ProviderId = provider.ProviderId,
            Model = provider.Model,
            IssueSummary = escalationReason,
            RuntimeErrors = runtimeErrors.Select(Redactor.RedactSecrets).ToList(),
            FidelityIssues = findings.Select(f => $"[{f.Status}] {f.Construct}: {Redactor.RedactSecrets(f.Detail ?? "")}").ToList(),
            Attempts = plan.Attempts,
            OriginalRdlRedacted = redactedOrig,
            LastCandidateRdlRedacted = redactedLastCandidate,
            CreatedUtc = DateTime.UtcNow
        };
        await SaveEscalationAsync(run.Id, escalation, CancellationToken.None);

        _logger.Log(LogLevel.Warning, EventCodes.ConvAiEscalated, run.Id,
            $"'{report.Name}' exhausted {maxAttempts} AI repair attempts; prepared Support escalation package.",
            itemPath: report.SourcePath, durationMs: plan.DurationMs, outcome: "EscalationReady");

        return await FailAsync(run, report, plan, escalationReason);
    }

    public async Task<ActionResult> AcceptAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default)
    {
        var plan = await GetPlanAsync(run.Id, report.Id, ct);
        var candidate = CandidatePath(run.Id, report.Id);
        if (plan == null || plan.Status != States.Ready || !File.Exists(candidate))
        {
            return new ActionResult(false, "There is no repair candidate ready to accept for this report.", plan);
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null) return new ActionResult(false, "The report's staged RDL is missing.", plan);

        var bytes = await File.ReadAllBytesAsync(candidate, ct);
        if (RdlEditApplier.Load(bytes, out var error) == null)
        {
            return new ActionResult(false, "The candidate no longer parses: " + error, plan);
        }

        var original = OriginalPath(run.Id, report.Id);
        if (!File.Exists(original)) File.Copy(rdlPath, original);

        await File.WriteAllBytesAsync(rdlPath, bytes, ct);
        await MarkEditedAsync(report, ct);

        plan.Status = States.Accepted;
        plan.RequiresExplicitApproval = false;
        plan.AcceptedUtc = DateTime.UtcNow;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureAccept, run.Id,
            $"Accepted AI repair for '{report.Name}' ({plan.Applied} edit(s)); original RDL kept for revert.",
            itemPath: report.SourcePath, outcome: States.Accepted);

        return new ActionResult(true, $"Accepted {plan.Applied} edit(s). Original RDL is kept for 1-click Revert.", plan);
    }

    public async Task<ActionResult> RevertAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default)
    {
        var plan = await GetPlanAsync(run.Id, report.Id, ct);
        var original = OriginalPath(run.Id, report.Id);
        if (plan == null || !File.Exists(original))
        {
            return new ActionResult(false, "There is no accepted AI repair to revert for this report.", plan);
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null) return new ActionResult(false, "The report's staged RDL is missing.", plan);

        await File.WriteAllBytesAsync(rdlPath, await File.ReadAllBytesAsync(original, ct), ct);
        File.Delete(original);
        await MarkEditedAsync(report, ct);

        plan.Status = States.Reverted;
        plan.AutoApplied = false;
        plan.RevertedUtc = DateTime.UtcNow;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureRevert, run.Id,
            $"Reverted '{report.Name}' to the prior RDL.", itemPath: report.SourcePath, outcome: States.Reverted);

        return new ActionResult(true, "Restored the original RDL.", plan);
    }

    private async Task MarkEditedAsync(CatalogItem report, CancellationToken ct)
    {
        var record = await _store.GetReportRecordAsync(report.Id, ct);
        if (record == null) return;
        record.LocalEditUtc = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(report.DestinationItemId)) record.LocalEditPendingUpload = true;
        await _store.UpdateReportRecordAsync(record, ct);
    }

    private Task<Plan> RefuseAsync(MigrationRun run, CatalogItem report, Plan plan, string reason)
    {
        plan.Status = States.Failed;
        plan.ErrorCode ??= ErrorCatalogue.Ai004;
        plan.ErrorMessage = reason;
        plan.Summary = reason;
        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureFail, run.Id,
            $"AI repair of '{report.Name}' did not start: {reason}", itemPath: report.SourcePath, outcome: States.Failed);
        return Task.FromResult(plan);
    }

    private async Task<Plan> FailAsync(MigrationRun run, CatalogItem report, Plan plan, string reason)
    {
        plan.Status = States.Failed;
        plan.ErrorMessage = reason;
        plan.Summary = reason;
        var candidate = CandidatePath(run.Id, report.Id);
        if (File.Exists(candidate)) File.Delete(candidate);
        await SavePlanAsync(run.Id, plan, CancellationToken.None);

        _logger.Log(LogLevel.Warning, EventCodes.ConvAiRestructureFail, run.Id,
            $"AI repair of '{report.Name}' failed ({plan.ErrorCode}): {reason}",
            itemPath: report.SourcePath, durationMs: plan.DurationMs, outcome: States.Failed);
        return plan;
    }

    private string? ResolveStagedRdl(MigrationRun run, CatalogItem report)
    {
        if (string.IsNullOrWhiteSpace(report.StagedFilePath)) return null;
        if (report.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) return null;

        var root = Path.GetFullPath(_staging.GetRunStagingPath(run.Id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(report.StagedFilePath);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    private async Task<IReadOnlyList<AiVisionImage>> ResolveImagesAsync(
        MigrationRun run,
        CatalogItem report,
        byte[] rdlBytes,
        bool singleImageLayoutAuditOnly,
        CancellationToken ct)
    {
        // When strict screenshot privacy is enabled (or explicitly requested), render synthetic sample
        // rows locally and send ONLY that zero-PII layout snapshot.
        if (singleImageLayoutAuditOnly || _settings.AiPrivacyMaskScreenshots)
        {
            if (_verificationGate == null) return [];
            var (ok, pngBytes, _) = await _verificationGate.RenderSampleLayoutPngAsync(run, report, rdlBytes, ct);
            if (!ok || pngBytes == null) return [];
            var prepared = AiImagePreparer.Prepare(pngBytes, _settings.AiMaxImageEdge);
            if (!AiImagePreparer.FitsBudget(prepared.Data)) return [];
            return
            [
                new AiVisionImage
                {
                    Label = AiRestructurePrompt.SampleAuditImageLabel,
                    MediaType = "image/png",
                    Data = prepared.Data
                }
            ];
        }

        var runDir = _staging.GetRunStagingPath(run.Id);
        var screenshots = Path.Combine(runDir, "screenshots");

        IReadOnlyList<ConversionArtifact> artifacts;
        try { artifacts = await _store.GetConversionArtifactsByReportAsync(report.Id, ct); }
        catch (Exception) { artifacts = []; }

        var source = FirstExisting(
            Path.Combine(screenshots, $"{report.Id}-source.png"),
            ArtifactPath(runDir, artifacts, "CrystalPreviewPng"),
            ArtifactPath(runDir, artifacts, "CrystalDesignPng"));
        var migrated = FirstExisting(
            Path.Combine(screenshots, $"{report.Id}.png"),
            ArtifactPath(runDir, artifacts, "BoldPreviewPng"),
            ArtifactPath(runDir, artifacts, "BoldDesignerPng"));

        if (source == null || migrated == null) return [];

        var edge = _settings.AiMaxImageEdge;
        var sourceImage = AiImagePreparer.Prepare(await File.ReadAllBytesAsync(source, ct), edge);
        var migratedImage = AiImagePreparer.Prepare(await File.ReadAllBytesAsync(migrated, ct), edge);
        if (!AiImagePreparer.FitsBudget(sourceImage.Data) || !AiImagePreparer.FitsBudget(migratedImage.Data)) return [];

        return
        [
            new AiVisionImage { Label = AiRestructurePrompt.SourceImageLabel, MediaType = "image/png", Data = sourceImage.Data },
            new AiVisionImage { Label = AiRestructurePrompt.MigratedImageLabel, MediaType = "image/png", Data = migratedImage.Data }
        ];
    }

    private static string? ArtifactPath(string runDir, IReadOnlyList<ConversionArtifact> artifacts, string kind)
    {
        var artifact = artifacts.FirstOrDefault(a => string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase));
        if (artifact == null) return null;

        var root = Path.GetFullPath(runDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(runDir, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string? FirstExisting(params string?[] paths) =>
        paths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
}
