using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Logging;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Asks an AI provider to restructure the RDL of a converted report (Crystal, Word or PowerPoint)
/// whose conversion was not exact, and keeps the result as a candidate until the operator accepts it.
///
/// <para><b>On demand, never during a run (ADR-005).</b> Nothing in a conversion calls this. The
/// operator asks — for one report, or for every report below 100% in one click — and a provider
/// failure leaves the report exactly as the converter left it.</para>
///
/// <para><b>A candidate, not a replacement.</b> The staged RDL is the thing that gets published, so
/// it changes only on Accept. Accept keeps the converter's original beside it, and Revert puts it
/// back. The fidelity findings and conversion rate are the converter's measurements of its own
/// output and are left as they are: an AI's claim to have fixed something is not a measurement
/// (ADR-006), so the operator checks the accepted report in the viewer.</para>
///
/// <para>Each plan and its files live under the run's own staging directory, in
/// <c>ai-restructure/</c>, named by report id — never by a name from the report — and are removed
/// with the run.</para>
/// </summary>
public sealed class AiRdlRestructurer
{
    public const string FolderName = "ai-restructure";

    /// <summary>Ceiling for outbound RDL prompt text (after embedded image payloads are stripped).</summary>
    public const int MaxRdlBytes = 512 * 1024;

    /// <summary>Hard ceiling on raw staged RDL before XML load (guards memory when embedded images are large).</summary>
    public const int MaxRawRdlBytes = 4 * 1024 * 1024;

    /// <summary>Findings beyond this are a wall of text; the worst are sent first.</summary>
    public const int MaxFindings = 60;

    public static class States
    {
        public const string Running = "Running";
        public const string Ready = "Ready";
        public const string NoChanges = "NoChanges";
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

    /// <summary>Runs with a bulk restructure in flight, so a second click does not start a second loop.</summary>
    private static readonly ConcurrentDictionary<Guid, byte> BulkRuns = new();

    private readonly AiProviderFactory _providers;
    private readonly IMigrationStore _store;
    private readonly IStagingStore _staging;
    private readonly MigrationSettings _settings;
    private readonly MigrationLogger _logger;

    public AiRdlRestructurer(
        AiProviderFactory providers,
        IMigrationStore store,
        IStagingStore staging,
        MigrationSettings settings,
        MigrationLogger logger)
    {
        _providers = providers;
        _store = store;
        _staging = staging;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>The persisted record of one restructure attempt for one report.</summary>
    public sealed class Plan
    {
        public Guid ReportId { get; set; }
        public string ReportName { get; set; } = string.Empty;
        public string Status { get; set; } = States.Running;
        public string ProviderId { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public double? ConversionRate { get; set; }
        public int FindingsConsidered { get; set; }
        public List<RdlEditOutcome> Edits { get; set; } = [];
        public List<UnresolvedFinding> Unresolved { get; set; } = [];
        public int Applied { get; set; }
        public int Skipped { get; set; }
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

        /// <summary>True when every later report in a bulk restructure would be refused for the same reason.</summary>
        [JsonIgnore]
        public bool StopsBulk { get; set; }
    }

    public sealed class UnresolvedFinding
    {
        public string Finding { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }

    public sealed record ActionResult(bool Ok, string Message, Plan? Plan);

    public static bool IsBulkRunning(Guid runId) => BulkRuns.ContainsKey(runId);

    /// <summary>
    /// Marks a bulk restructure as started before the background work is scheduled, so a status
    /// poll straight after the click already sees it running. False when one is already running.
    /// </summary>
    public static bool TryBeginBulk(Guid runId) => BulkRuns.TryAdd(runId, 0);

    /// <summary>Releases a claim from <see cref="TryBeginBulk"/> when the work never got to start.</summary>
    public static void EndBulk(Guid runId) => BulkRuns.TryRemove(runId, out _);

    // --- paths -------------------------------------------------------------------------------

    private string Folder(Guid runId) => Path.Combine(_staging.GetRunStagingPath(runId), FolderName);
    private string PlanPath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.plan.json");
    public string CandidatePath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.candidate.rdl");
    private string OriginalPath(Guid runId, Guid reportId) => Path.Combine(Folder(runId), $"{reportId:N}.original.rdl");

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

    // --- selection -----------------------------------------------------------------------------

    /// <summary>
    /// The reports a "restructure everything below 100%" click means: converted reports with a
    /// staged RDL whose conversion rate was measured below 100, or that carry a finding the
    /// converter could not map exactly. Reports whose restructure was already accepted are left
    /// alone, so a second click does not re-edit an approved report.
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
            var belowFull = record?.ConversionRate is { } rate && rate < 100;
            if (!belowFull)
            {
                var findings = await _store.GetFidelityFindingsByReportAsync(report.Id, ct);
                belowFull = findings.Any(NeedsWork);
            }

            if (belowFull) selected.Add(report.Id);
        }
        return selected;
    }

    private static bool NeedsWork(FidelityFinding f) =>
        f.Status is MapStatus.Approximated or MapStatus.NoEquivalent or MapStatus.Unmapped;

    // --- restructure -----------------------------------------------------------------------------

    /// <summary>
    /// Restructures every listed report in turn. Sequential on purpose: one provider call at a
    /// time keeps a large run inside a provider's rate limits, and an operator watching the
    /// progress sees reports finish in order.
    /// </summary>
    /// <param name="begun">True when the caller already claimed the run with <see cref="TryBeginBulk"/>.</param>
    public async Task RestructureManyAsync(Guid runId, IReadOnlyCollection<Guid> reportIds, CancellationToken ct = default, bool begun = false)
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

                var plan = await RestructureAsync(run, report, ct);

                // No key, or the run's budget is spent: every later report would fail the same way.
                if (plan.StopsBulk) break;
            }
        }
        finally
        {
            EndBulk(runId);
        }
    }

    public async Task<Plan> RestructureAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);

        var record = await _store.GetReportRecordAsync(report.Id, ct);
        var previous = await GetPlanAsync(run.Id, report.Id, ct);

        var plan = new Plan
        {
            ReportId = report.Id,
            ReportName = report.Name,
            ConversionRate = record?.ConversionRate,
            Status = States.Running
        };

        // An accepted restructure keeps its original, so a second one can still be reverted to the
        // converter's own output rather than to the first AI's.
        if (previous?.Status == States.Accepted)
        {
            return await RefuseAsync(run, report, plan,
                "This report's last restructure was accepted. Revert it first to restructure from the converter's output again.");
        }

        if (!run.SourceKind.IsConverted())
        {
            return await RefuseAsync(run, report, plan,
                "AI restructure applies to reports converted from Crystal Reports, Word or PowerPoint. An SSRS report is migrated as written.");
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null)
        {
            return await RefuseAsync(run, report, plan, "This report has no converted RDL in staging. Convert it first.");
        }

        var rdl = await File.ReadAllBytesAsync(rdlPath, ct);
        if (rdl.Length > MaxRawRdlBytes)
        {
            return await RefuseAsync(run, report, plan,
                $"The staged RDL is {rdl.Length / 1024} KB (over the {MaxRawRdlBytes / 1024} KB parse limit). Edit it in the designer instead.");
        }

        var doc = RdlEditApplier.Load(rdl, out var loadError);
        if (doc == null)
        {
            return await RefuseAsync(run, report, plan, loadError ?? "The RDL could not be read.");
        }

        var outbound = Redactor.RedactSecrets(RdlEditApplier.ToOutboundText(doc));
        var outboundBytes = System.Text.Encoding.UTF8.GetByteCount(outbound);
        if (outboundBytes > MaxRdlBytes)
        {
            return await RefuseAsync(run, report, plan,
                $"The RDL structure is {outboundBytes / 1024} KB; AI restructure sends at most {MaxRdlBytes / 1024} KB, and half a report would produce wrong edits. Edit it in the designer instead.");
        }

        var findings = (await _store.GetFidelityFindingsByReportAsync(report.Id, ct))
            .Where(NeedsWork)
            // Worst first, so the cap drops the gentlest findings.
            .OrderBy(f => f.Status switch { MapStatus.Unmapped => 0, MapStatus.NoEquivalent => 1, _ => 2 })
            .Take(MaxFindings)
            .ToList();

        if (findings.Count == 0)
        {
            plan.Status = States.NoChanges;
            plan.Summary = "Every construct in this report mapped exactly, so there is nothing for the AI to restructure.";
            await SavePlanAsync(run.Id, plan, ct);
            return plan;
        }

        plan.FindingsConsidered = findings.Count;

        var resolution = _providers.Resolve();
        if (!resolution.Ok)
        {
            plan.ErrorCode = resolution.ErrorCode;
            plan.StopsBulk = true;
            return await RefuseAsync(run, report, plan, resolution.ErrorMessage ?? "No AI provider is configured.");
        }

        // A runaway guard shared with visual review: on-demand calls per run, whatever they are for.
        var used = (await GetPlansAsync(run.Id, ct)).Count(p => p.ReportId != report.Id && !string.IsNullOrEmpty(p.Model));
        var reviews = (await _store.GetAiVisualVerdictsByRunAsync(run.Id, ct)).Count;
        if (used + reviews >= _settings.AiVisualMaxPerRun)
        {
            plan.StopsBulk = true;
            return await RefuseAsync(run, report, plan,
                $"This run has used its {_settings.AiVisualMaxPerRun} AI calls. Raise Ai.Visual.MaxPerRun in Settings, AI Review, to restructure more.");
        }

        var provider = resolution.Provider!;
        plan.ProviderId = provider.ProviderId;
        plan.Model = provider.Model;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructure, run.Id,
            $"Asked {provider.ProviderId} ({provider.Model}) to restructure '{report.Name}' for {findings.Count} finding(s).",
            itemPath: report.SourcePath);

        var request = new AiVisionRequest
        {
            Model = provider.Model,
            SystemPrompt = AiRestructurePrompt.System(run.SourceKind),
            UserText = AiRestructurePrompt.Context(report, record, run.SourceKind, findings, RdlEditApplier.DataSetFields(doc), outbound),
            Images = await ResolveImagesAsync(run, report, ct),
            Schema = AiRestructurePrompt.Schema,
            // Replacement elements can be long; keep 8k output budget unless the prompt is very dense.
            MaxOutputTokens = outboundBytes > 240_000 ? 4096 : 8192
        };

        var result = await provider.CompleteAsync(request, ct);
        plan.InputTokens = result.InputTokens;
        plan.OutputTokens = result.OutputTokens;
        plan.DurationMs = result.DurationMs;

        if (!result.Success)
        {
            plan.ErrorCode = result.ErrorCode;
            return await FailAsync(run, report, plan, Redactor.RedactSecrets(result.ErrorMessage ?? "The provider could not answer."));
        }

        if (!AiRestructurePrompt.TryParsePlan(result.Json, out var summary, out var edits, out var unresolved, out var parseError))
        {
            plan.ErrorCode = ErrorCatalogue.Ai002;
            return await FailAsync(run, report, plan, parseError ?? "The plan could not be read.");
        }

        plan.Summary = summary;
        plan.Unresolved = unresolved.Select(u => new UnresolvedFinding { Finding = u.Finding, Reason = u.Reason }).ToList();

        var applied = RdlEditApplier.Apply(rdl, edits);
        plan.Edits = applied.Outcomes.ToList();
        plan.Applied = applied.Applied;
        plan.Skipped = applied.Skipped;

        var candidate = CandidatePath(run.Id, report.Id);
        if (applied.Rdl == null)
        {
            if (File.Exists(candidate)) File.Delete(candidate);
            plan.Status = States.NoChanges;
            plan.ErrorCode = edits.Count == 0 ? null : ErrorCatalogue.Ai004;
            plan.ErrorMessage = applied.Error;
            await SavePlanAsync(run.Id, plan, ct);

            _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructure, run.Id,
                $"AI restructure of '{report.Name}' produced no applicable edit ({edits.Count} proposed, {unresolved.Count} unresolved).",
                itemPath: report.SourcePath, durationMs: result.DurationMs, outcome: States.NoChanges);
            return plan;
        }

        Directory.CreateDirectory(Folder(run.Id));
        await File.WriteAllBytesAsync(candidate, applied.Rdl, ct);
        plan.Status = States.Ready;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructure, run.Id,
            $"AI restructure of '{report.Name}' is ready for review: {applied.Applied} edit(s) applied, {applied.Skipped} skipped, "
            + $"{unresolved.Count} unresolved; {provider.ProviderId}/{provider.Model}, "
            + $"{result.InputTokens?.ToString() ?? "?"} in / {result.OutputTokens?.ToString() ?? "?"} out tokens.",
            itemPath: report.SourcePath, durationMs: result.DurationMs, outcome: States.Ready);

        return plan;
    }

    // --- accept / revert -------------------------------------------------------------------------

    public async Task<ActionResult> AcceptAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default)
    {
        var plan = await GetPlanAsync(run.Id, report.Id, ct);
        var candidate = CandidatePath(run.Id, report.Id);
        if (plan == null || plan.Status != States.Ready || !File.Exists(candidate))
        {
            return new ActionResult(false, "There is no restructure ready to accept for this report.", plan);
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null) return new ActionResult(false, "The report's staged RDL is missing.", plan);

        var bytes = await File.ReadAllBytesAsync(candidate, ct);
        if (RdlEditApplier.Load(bytes, out var error) == null)
        {
            return new ActionResult(false, "The candidate no longer parses: " + error, plan);
        }

        // Keep the converter's own output the first time only, so Revert always returns to it.
        var original = OriginalPath(run.Id, report.Id);
        if (!File.Exists(original)) File.Copy(rdlPath, original);

        await File.WriteAllBytesAsync(rdlPath, bytes, ct);
        await MarkEditedAsync(report, ct);

        plan.Status = States.Accepted;
        plan.AcceptedUtc = DateTime.UtcNow;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureAccept, run.Id,
            $"Accepted the AI restructure of '{report.Name}' ({plan.Applied} edit(s)); the converter's RDL is kept for revert.",
            itemPath: report.SourcePath, outcome: States.Accepted);

        return new ActionResult(true, $"Accepted {plan.Applied} edit(s). The staged RDL now has them; Revert restores the converter's output.", plan);
    }

    public async Task<ActionResult> RevertAsync(MigrationRun run, CatalogItem report, CancellationToken ct = default)
    {
        var plan = await GetPlanAsync(run.Id, report.Id, ct);
        var original = OriginalPath(run.Id, report.Id);
        if (plan == null || !File.Exists(original))
        {
            return new ActionResult(false, "There is no accepted restructure to revert for this report.", plan);
        }

        var rdlPath = ResolveStagedRdl(run, report);
        if (rdlPath == null) return new ActionResult(false, "The report's staged RDL is missing.", plan);

        await File.WriteAllBytesAsync(rdlPath, await File.ReadAllBytesAsync(original, ct), ct);
        File.Delete(original);
        await MarkEditedAsync(report, ct);

        plan.Status = States.Reverted;
        plan.RevertedUtc = DateTime.UtcNow;
        await SavePlanAsync(run.Id, plan, ct);

        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureRevert, run.Id,
            $"Reverted '{report.Name}' to the converter's RDL.", itemPath: report.SourcePath, outcome: States.Reverted);

        return new ActionResult(true, "Restored the converter's RDL.", plan);
    }

    /// <summary>Marks the report edited the way a designer save or a reference rebind does.</summary>
    private async Task MarkEditedAsync(CatalogItem report, CancellationToken ct)
    {
        var record = await _store.GetReportRecordAsync(report.Id, ct);
        if (record == null) return;
        record.LocalEditUtc = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(report.DestinationItemId)) record.LocalEditPendingUpload = true;
        await _store.UpdateReportRecordAsync(record, ct);
    }

    // --- helpers -----------------------------------------------------------------------------

    private Task<Plan> RefuseAsync(MigrationRun run, CatalogItem report, Plan plan, string reason)
    {
        // A refusal costs nothing and changes nothing, so it is returned but not stored over a
        // plan the operator may still want to read.
        plan.Status = States.Failed;
        plan.ErrorCode ??= ErrorCatalogue.Ai004;
        plan.ErrorMessage = reason;
        plan.Summary = reason;
        _logger.Log(LogLevel.Information, EventCodes.ConvAiRestructureFail, run.Id,
            $"AI restructure of '{report.Name}' did not start: {reason}", itemPath: report.SourcePath, outcome: States.Failed);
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
            $"AI restructure of '{report.Name}' failed ({plan.ErrorCode}): {reason}",
            itemPath: report.SourcePath, durationMs: plan.DurationMs, outcome: States.Failed);
        return plan;
    }

    /// <summary>The staged RDL, only if it lies inside this run's staging directory.</summary>
    private string? ResolveStagedRdl(MigrationRun run, CatalogItem report)
    {
        if (string.IsNullOrWhiteSpace(report.StagedFilePath)) return null;
        if (report.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) return null;

        var root = Path.GetFullPath(_staging.GetRunStagingPath(run.Id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(report.StagedFilePath);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    /// <summary>
    /// Both renders when they exist: the source as its own application drew it and the converted
    /// report in Bold Reports. They are context that shows the model what a finding means; the
    /// restructure works without them.
    /// </summary>
    private async Task<IReadOnlyList<AiVisionImage>> ResolveImagesAsync(MigrationRun run, CatalogItem report, CancellationToken ct)
    {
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
