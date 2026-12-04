using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Validation;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Asks a vision model whether a migrated report is still the same report, on demand, for one
/// report at a time.
///
/// Nothing calls this during a migration run. A review costs money and takes seconds, and the
/// operator is the one who decides a report is worth asking about — so it happens from the compare
/// view and nowhere else. It also never changes a report's state: a verdict is evidence shown
/// beside the validation result, not a replacement for it, and a provider failure leaves a passing
/// report passing.
///
/// SSRS and Crystal need no separate code paths here. Both end up with the same pair of PNGs in
/// the run's screenshots directory, so the only thing that differs is how the images are labelled.
/// </summary>
public sealed class AiVisualValidator
{
    private readonly AiProviderFactory _providers;
    private readonly IMigrationStore _store;
    private readonly IStagingStore _staging;
    private readonly MigrationSettings _settings;
    private readonly MigrationLogger _logger;

    public AiVisualValidator(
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

    /// <summary>
    /// <paramref name="Available"/> false means the review could not even be attempted — no key,
    /// no renders, budget spent. A verdict with Status "Failed" means it was attempted and the
    /// provider could not answer; that is stored, so the operator sees why without re-running it.
    /// </summary>
    public sealed record Outcome(bool Available, string? Reason, string? ErrorCode, AiVisualVerdict? Verdict);

    public async Task<AiVisualVerdict?> GetCachedAsync(Guid reportId, CancellationToken ct) =>
        await _store.GetAiVisualVerdictAsync(reportId, ct);

    public async Task<Outcome> JudgeAsync(MigrationRun run, CatalogItem report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);

        var resolution = _providers.Resolve();
        if (!resolution.Ok)
        {
            return new Outcome(false, resolution.ErrorMessage, resolution.ErrorCode, null);
        }

        // Reviews are on demand, so this is a runaway guard rather than a budget: it stops a
        // script, or a stuck button, from spending a provider account on one run.
        var existingForRun = await _store.GetAiVisualVerdictsByRunAsync(run.Id, ct);
        if (existingForRun.Count >= _settings.AiVisualMaxPerRun
            && !existingForRun.Any(v => v.CatalogItemId == report.Id))
        {
            return new Outcome(
                false,
                $"This run has already used its {_settings.AiVisualMaxPerRun} AI reviews. Raise Ai.Visual.MaxPerRun in Settings, AI Review, to review more.",
                ErrorCatalogue.Ai002,
                null);
        }

        var images = await ResolveImagesAsync(run, report, ct);
        if (images == null)
        {
            return new Outcome(
                false,
                "Both renders are needed before a report can be reviewed. Run validation for this report, or prove it, so the source and Bold Reports snapshots exist.",
                null,
                null);
        }

        var provider = resolution.Provider!;
        _logger.Log(LogLevel.Information, EventCodes.ValdAiStart, run.Id,
            $"Requested an AI visual review of '{report.Name}' from {provider.ProviderId} ({provider.Model}).",
            itemPath: report.SourcePath);

        var request = BuildRequest(run, report, images, await KnownFindingsAsync(report.Id, ct),
            await LatestValidationAsync(report.Id, ct), provider.Model);

        var result = await provider.CompleteAsync(request, ct);

        var verdict = new AiVisualVerdict
        {
            RunId = run.Id,
            CatalogItemId = report.Id,
            ProviderId = provider.ProviderId,
            Model = provider.Model,
            DeterministicScore = images.Score?.Similarity,
            DeterministicDrift = images.Score?.Drift,
            InputTokens = result.InputTokens,
            OutputTokens = result.OutputTokens,
            DurationMs = result.DurationMs
        };

        if (!result.Success)
        {
            verdict.Status = "Failed";
            verdict.Verdict = "Unusable";
            verdict.RecommendedAction = "review";
            verdict.ErrorCode = result.ErrorCode;
            verdict.ErrorMessage = Redactor.RedactSecrets(result.ErrorMessage);
            verdict.Summary = verdict.ErrorMessage ?? "The provider could not answer.";

            await _store.UpsertAiVisualVerdictAsync(verdict, ct);
            _logger.Log(LogLevel.Warning, EventCodes.ValdAiFail, run.Id,
                $"AI visual review of '{report.Name}' failed ({result.ErrorCode}): {verdict.ErrorMessage}",
                itemPath: report.SourcePath, durationMs: result.DurationMs, outcome: "Failed");

            return new Outcome(true, verdict.ErrorMessage, result.ErrorCode, verdict);
        }

        if (!AiVerdictParser.TryParse(result.Json, out var parsed, out var parseError))
        {
            verdict.Status = "Failed";
            verdict.Verdict = "Unusable";
            verdict.ErrorCode = ErrorCatalogue.Ai002;
            verdict.ErrorMessage = parseError;
            verdict.Summary = parseError ?? "The verdict could not be read.";

            await _store.UpsertAiVisualVerdictAsync(verdict, ct);
            _logger.Log(LogLevel.Warning, EventCodes.ValdAiFail, run.Id,
                $"AI visual review of '{report.Name}' returned an unreadable verdict: {parseError}",
                itemPath: report.SourcePath, outcome: "Failed");

            return new Outcome(true, parseError, ErrorCatalogue.Ai002, verdict);
        }

        verdict.Verdict = parsed.Verdict;
        verdict.Confidence = parsed.Confidence;
        verdict.SimilarityScore = parsed.SimilarityScore;
        verdict.LayoutOnly = parsed.LayoutOnly;
        verdict.Summary = parsed.Summary;
        verdict.RecommendedAction = parsed.RecommendedAction;
        verdict.DifferencesJson = parsed.DifferencesJson;
        verdict.LayoutSimilarity = parsed.LayoutSimilarity;
        verdict.ContentSimilarity = parsed.ContentSimilarity;
        verdict.SourceDataPoints = parsed.SourceDataPoints;
        verdict.MatchedDataPoints = parsed.MatchedDataPoints;
        verdict.DataComplete = parsed.DataComplete;
        verdict.MissingDataJson = parsed.MissingDataJson;
        verdict.Status = "Ok";

        if (!images.DiffAttached && verdict.Summary.Length > 0)
        {
            verdict.Summary += " (Judged without an ink diff image.)";
        }

        await _store.UpsertAiVisualVerdictAsync(verdict, ct);

        _logger.Log(LogLevel.Information, EventCodes.ValdAiVerdict, run.Id,
            $"AI visual review of '{report.Name}': {verdict.Verdict}, layout-only {verdict.LayoutOnly}, "
            + $"model score {verdict.SimilarityScore:0}, data {verdict.MatchedDataPoints?.ToString() ?? "?"}/{verdict.SourceDataPoints?.ToString() ?? "?"} matched, "
            + $"{provider.ProviderId}/{provider.Model}, "
            + $"{verdict.InputTokens?.ToString() ?? "?"} in / {verdict.OutputTokens?.ToString() ?? "?"} out tokens.",
            itemPath: report.SourcePath, durationMs: result.DurationMs, outcome: verdict.Verdict);

        return new Outcome(true, null, null, verdict);
    }

    private AiVisionRequest BuildRequest(
        MigrationRun run,
        CatalogItem report,
        ResolvedImages images,
        IReadOnlyList<FidelityFinding> findings,
        ValidationResult? validation,
        string model)
    {
        var attachments = new List<AiVisionImage>
        {
            new() { Label = AiVisualPrompt.SourceLabel(run.SourceKind), MediaType = "image/png", Data = images.Source },
            new() { Label = AiVisualPrompt.MigratedLabel, MediaType = "image/png", Data = images.Migrated }
        };

        if (images.Diff != null)
        {
            attachments.Add(new AiVisionImage { Label = AiVisualPrompt.DiffLabel, MediaType = "image/png", Data = images.Diff });
        }

        var facts = new AiVisualPrompt.VisualFacts(
            images.Score?.Similarity,
            images.Score?.Drift ?? 0,
            images.Score?.SourceFound ?? 0,
            images.Score?.DestinationFound ?? 0,
            images.SourceSize,
            images.MigratedSize);

        return new AiVisionRequest
        {
            Model = model,
            SystemPrompt = AiVisualPrompt.System(),
            UserText = AiVisualPrompt.Context(report, run.SourceKind, validation, facts, findings, images.DiffAttached),
            Images = attachments,
            // The missing-data inventory lists items one by one; 2048 cut it short on dense reports.
            MaxOutputTokens = 4096
        };
    }

    private async Task<IReadOnlyList<FidelityFinding>> KnownFindingsAsync(Guid reportId, CancellationToken ct)
    {
        try { return await _store.GetFidelityFindingsByReportAsync(reportId, ct); }
        catch (Exception) { return []; }
    }

    private async Task<ValidationResult?> LatestValidationAsync(Guid reportId, CancellationToken ct)
    {
        try
        {
            var results = await _store.GetValidationResultsAsync(reportId, ct);
            return results.Count == 0 ? null : results[0];
        }
        catch (Exception) { return null; }
    }

    private sealed record ResolvedImages(
        byte[] Source,
        byte[] Migrated,
        byte[]? Diff,
        bool DiffAttached,
        (int Width, int Height)? SourceSize,
        (int Width, int Height)? MigratedSize,
        VisualSimilarityScore? Score);

    /// <summary>
    /// Loads and downsizes the pair of renders, plus the deterministic diff. Returns null when
    /// either render is missing: asking a model to judge one image produces a confident answer
    /// about nothing.
    /// </summary>
    private async Task<ResolvedImages?> ResolveImagesAsync(MigrationRun run, CatalogItem report, CancellationToken ct)
    {
        var runDir = _staging.GetRunStagingPath(run.Id);
        var screenshots = Path.Combine(runDir, "screenshots");

        var migratedPath = Path.Combine(screenshots, $"{report.Id}.png");
        var sourcePath = Path.Combine(screenshots, $"{report.Id}-source.png");

        if (!File.Exists(sourcePath))
        {
            sourcePath = await ResolveCrystalSourceAsync(run, report, runDir, ct) ?? sourcePath;
        }

        if (!File.Exists(sourcePath) || !File.Exists(migratedPath)) return null;

        var diffPath = Path.Combine(screenshots, $"{report.Id}-diff.png");
        var score = VisualSimilarityScorer.Score(sourcePath, migratedPath, diffPath, _settings.ValidationPixelTolerance);

        var edge = _settings.AiMaxImageEdge;
        var source = AiImagePreparer.Prepare(await File.ReadAllBytesAsync(sourcePath, ct), edge);
        var migrated = AiImagePreparer.Prepare(await File.ReadAllBytesAsync(migratedPath, ct), edge);

        if (!AiImagePreparer.FitsBudget(source.Data) || !AiImagePreparer.FitsBudget(migrated.Data))
        {
            // Downscaling further would start destroying the text the model has to read, so a
            // render this large is better refused than silently judged on a blur.
            return null;
        }

        byte[]? diff = null;
        if (File.Exists(diffPath))
        {
            var prepared = AiImagePreparer.Prepare(await File.ReadAllBytesAsync(diffPath, ct), edge);
            // Over budget: the diff is the first thing dropped. It is a navigation aid, where the
            // two renders are the evidence.
            if (AiImagePreparer.FitsBudget(prepared.Data)) diff = prepared.Data;
        }

        return new ResolvedImages(
            source.Data,
            migrated.Data,
            diff,
            diff != null,
            Size(source),
            Size(migrated),
            score);

        static (int Width, int Height)? Size(AiImagePreparer.Prepared prepared) =>
            prepared.Width > 0 ? (prepared.Width, prepared.Height) : null;
    }

    /// <summary>
    /// A Crystal run's source render is the preview PNG captured while proving the report, which
    /// lives among the conversion artifacts rather than in the screenshots directory.
    /// </summary>
    private async Task<string?> ResolveCrystalSourceAsync(MigrationRun run, CatalogItem report, string runDir, CancellationToken ct)
    {
        if (run.SourceKind is not (SourceKind.CrystalFolder or SourceKind.CrystalUpload)) return null;

        IReadOnlyList<ConversionArtifact> artifacts;
        try { artifacts = await _store.GetConversionArtifactsByReportAsync(report.Id, ct); }
        catch (Exception) { return null; }

        var artifact = artifacts.FirstOrDefault(a => string.Equals(a.Kind, "CrystalPreviewPng", StringComparison.OrdinalIgnoreCase))
                       ?? artifacts.FirstOrDefault(a => string.Equals(a.Kind, "CrystalDesignPng", StringComparison.OrdinalIgnoreCase));
        if (artifact == null) return null;

        var root = Path.GetFullPath(runDir);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar)));

        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    /// <summary>Reads a PNG's dimensions without decoding the whole image.</summary>
    public static (int Width, int Height)? PeekSize(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            return codec == null ? null : (codec.Info.Width, codec.Info.Height);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
