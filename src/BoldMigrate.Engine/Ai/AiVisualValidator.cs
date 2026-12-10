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
    private readonly IRdlVerificationGate? _verificationGate;

    public AiVisualValidator(
        AiProviderFactory providers,
        IMigrationStore store,
        IStagingStore staging,
        MigrationSettings settings,
        MigrationLogger logger,
        IRdlVerificationGate? verificationGate = null)
    {
        _providers = providers;
        _store = store;
        _staging = staging;
        _settings = settings;
        _logger = logger;
        _verificationGate = verificationGate;
    }

    /// <summary>
    /// <paramref name="Available"/> false means the review could not even be attempted — no key,
    /// no renders, budget spent. A verdict with Status "Failed" means it was attempted and the
    /// provider could not answer; that is stored, so the operator sees why without re-running it.
    /// </summary>
    public sealed record Outcome(bool Available, string? Reason, string? ErrorCode, AiVisualVerdict? Verdict);

    public async Task<AiVisualVerdict?> GetCachedAsync(Guid reportId, CancellationToken ct) =>
        await _store.GetAiVisualVerdictAsync(reportId, ct);

    public async Task<bool> HasRenderPairAsync(
        MigrationRun run,
        CatalogItem report,
        CancellationToken ct,
        string? pairId = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);
        var (sourcePath, migratedPath, _, _, _) = await ResolveImagePathsAsync(run, report, ct, pairId);
        return sourcePath != null && migratedPath != null;
    }

    public async Task<Outcome> JudgeAsync(
        MigrationRun run,
        CatalogItem report,
        CancellationToken ct,
        string? pairId = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);

        if (run.SourceKind.IsOffice() && !await HasRenderPairAsync(run, report, ct, pairId))
        {
            return new Outcome(
                false,
                "AI visual comparison requires both a source render and a Bold Reports render. Word and PowerPoint sources do not produce a source server render.",
                null,
                null);
        }

        var resolution = _providers.Resolve();
        if (!resolution.Ok)
        {
            return new Outcome(false, resolution.ErrorMessage, resolution.ErrorCode, null);
        }

        if (_settings.AiPrivacyMaskScreenshots)
        {
            // When screenshot privacy is enabled, do not transmit live-DB screenshots externally;
            // fall back cleanly to Zero-PII synthetic sample-data layout audit.
            return await AuditSampleLayoutAsync(run, report, null, ct);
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

        var images = await ResolveImagesAsync(run, report, ct, pairId);
        if (images == null)
        {
            return new Outcome(
                false,
                run.SourceKind.IsCrystal()
                    ? "Both a Crystal render (Preview or Design PNG) and a Bold Reports render are needed for AI visual comparison. Run Step 2 visual verification or Crystal Full/Essential evidence conversion first."
                    : "Both renders are needed before a report can be reviewed. Run validation for this report, or prove it, so the source and Bold Reports snapshots exist.",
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

    /// <summary>
    /// Zero-PII Single-Image Layout Audit: renders the staged report (or candidate override)
    /// locally with synthetic sample rows and asks Vision AI strictly about layout health
    /// (overlapping boxes, clipped columns, page width splits, broken charts, #Error indicators).
    /// Zero live database records leave Windows.
    /// </summary>
    public async Task<Outcome> AuditSampleLayoutAsync(
        MigrationRun run,
        CatalogItem report,
        byte[]? rdlOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);

        var resolution = _providers.Resolve();
        if (!resolution.Ok)
        {
            return new Outcome(false, resolution.ErrorMessage, resolution.ErrorCode, null);
        }

        if (_verificationGate == null)
        {
            return new Outcome(false, "Sample-data layout rendering gate is unavailable in this host.", null, null);
        }

        var (ok, pngBytes, err) = await _verificationGate.RenderSampleLayoutPngAsync(run, report, rdlOverride, ct);
        if (!ok || pngBytes == null)
        {
            return new Outcome(false, err ?? "Could not render synthetic sample-data layout preview.", null, null);
        }

        var prepared = AiImagePreparer.Prepare(pngBytes, _settings.AiMaxImageEdge);
        if (!AiImagePreparer.FitsBudget(prepared.Data))
        {
            return new Outcome(false, "The rendered layout snapshot exceeds the image payload budget.", null, null);
        }

        var provider = resolution.Provider!;
        _logger.Log(LogLevel.Information, EventCodes.ValdAiLayoutAudit, run.Id,
            $"Running Zero-PII Single-Image Layout Audit on '{report.Name}' via {provider.ProviderId}/{provider.Model}.",
            itemPath: report.SourcePath);

        var sysPrompt = """
            You are auditing a single Bold Reports screenshot rendered with synthetic dummy data to protect privacy.
            Your ONLY job is to inspect layout quality and rendering health — ignore the dummy data values themselves.
            Look closely for:
            - Overlapping textboxes, headers, tables, or labels
            - Truncated or clipped text/columns, or content pushed off the right margin
            - Unwanted blank horizontal page splits or broken alignment
            - Error banners, "#Error", "#N/A", or broken image placeholders
            Set layoutSimilarity (0-100) for overall layout cleanliness, contentSimilarity=100,
            sourceDataPoints=0, matchedDataPoints=0, dataComplete=true, missingData=[],
            and list every layout or rendering defect in differences[].
            """;

        var userText = $"Report: {report.Name}\nPath: {report.SourcePath}\nMode: Single-Image Zero-PII Synthetic Layout Audit.\nInspect Image 1 and report any layout or rendering defects using the required schema.";

        var req = new AiVisionRequest
        {
            Model = provider.Model,
            SystemPrompt = sysPrompt,
            UserText = userText,
            Images = [new AiVisionImage { Label = AiRestructurePrompt.SampleAuditImageLabel, MediaType = "image/png", Data = prepared.Data }],
            MaxOutputTokens = 4096
        };

        var result = await provider.CompleteAsync(req, ct);
        var verdict = new AiVisualVerdict
        {
            RunId = run.Id,
            CatalogItemId = report.Id,
            ProviderId = provider.ProviderId,
            Model = provider.Model,
            InputTokens = result.InputTokens,
            OutputTokens = result.OutputTokens,
            DurationMs = result.DurationMs
        };

        AiVisualVerdict? parsed = null;
        string? parseErr = null;
        if (!result.Success || !AiVerdictParser.TryParse(result.Json, out parsed, out parseErr) || parsed == null)
        {
            verdict.Status = "Failed";
            verdict.Verdict = "Unusable";
            verdict.ErrorCode = result.Success ? ErrorCatalogue.Ai002 : result.ErrorCode;
            verdict.ErrorMessage = Redactor.RedactSecrets(result.Success ? parseErr : result.ErrorMessage);
            verdict.Summary = verdict.ErrorMessage ?? "Layout audit failed.";
            await _store.UpsertAiVisualVerdictAsync(verdict, ct);
            return new Outcome(true, verdict.ErrorMessage, verdict.ErrorCode, verdict);
        }

        verdict.Status = "Ok";
        verdict.Verdict = parsed.Verdict;
        verdict.Confidence = parsed.Confidence;
        verdict.SimilarityScore = parsed.LayoutSimilarity ?? parsed.SimilarityScore;
        verdict.LayoutSimilarity = parsed.LayoutSimilarity ?? parsed.SimilarityScore;
        verdict.ContentSimilarity = 100;
        verdict.LayoutOnly = true;
        verdict.Summary = parsed.Summary + " (Zero-PII synthetic sample-data layout audit.)";
        verdict.RecommendedAction = parsed.RecommendedAction;
        verdict.DifferencesJson = parsed.DifferencesJson;
        verdict.SourceDataPoints = 0;
        verdict.MatchedDataPoints = 0;
        verdict.DataComplete = true;
        verdict.MissingDataJson = "[]";

        await _store.UpsertAiVisualVerdictAsync(verdict, ct);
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
            new() { Label = AiVisualPrompt.SourceLabel(run.SourceKind, images.IsDesignPair), MediaType = "image/png", Data = images.Source },
            new() { Label = AiVisualPrompt.MigratedLabelFor(images.IsDesignPair), MediaType = "image/png", Data = images.Migrated }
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
            UserText = AiVisualPrompt.Context(report, run.SourceKind, validation, facts, findings, images.DiffAttached, images.IsDesignPair),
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
        VisualSimilarityScore? Score,
        bool IsDesignPair = false);

    private async Task<(string? SourcePath, string? MigratedPath, string? DiffPath, string? GeneratedDiffPath, bool IsDesignPair)>
        ResolveImagePathsAsync(MigrationRun run, CatalogItem report, CancellationToken ct, string? pairId = null)
    {
        var runDir = _staging.GetRunStagingPath(run.Id);
        var stagingRoot = Path.GetFullPath(runDir);
        var stagingPrefix = stagingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var screenshots = Path.Combine(runDir, "screenshots");

        string? SafeArtifactPath(IReadOnlyList<ConversionArtifact> arts, params string[] kinds)
        {
            foreach (var kind in kinds)
            {
                var art = arts.FirstOrDefault(a => string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase));
                if (art == null || string.IsNullOrWhiteSpace(art.RelativePath)) continue;
                var full = Path.GetFullPath(Path.Combine(stagingRoot, art.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (full.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                    return full;
            }
            return null;
        }

        var screenshotMigrated = Path.Combine(screenshots, $"{report.Id}.png");
        var screenshotSource = Path.Combine(screenshots, $"{report.Id}-source.png");
        var screenshotDiff = Path.Combine(screenshots, $"{report.Id}-diff.png");

        if (run.SourceKind.IsCrystal())
        {
            var arts = await _store.GetConversionArtifactsByReportAsync(report.Id, ct);
            var normalizedPair = (pairId ?? string.Empty).Trim().ToLowerInvariant();

            if (normalizedPair is "bold-designer" or "crystal-design")
            {
                var cDes = SafeArtifactPath(arts, "CrystalDesignPng");
                var bDes = normalizedPair == "crystal-design"
                    ? SafeArtifactPath(arts, "RdlDesignPng", "BoldDesignerPng")
                    : SafeArtifactPath(arts, "BoldDesignerPng", "RdlDesignPng");
                var desDiff = SafeArtifactPath(arts, "DesignDiffPng");
                if (cDes != null && bDes != null)
                {
                    var genDiff = desDiff ?? Path.Combine(screenshots, $"{report.Id}-design-diff.png");
                    return (cDes, bDes, desDiff, genDiff, true);
                }
            }

            if (normalizedPair == "crystal-preview")
            {
                var cPrev = SafeArtifactPath(arts, "CrystalPreviewPng");
                var bPrev = SafeArtifactPath(arts, "BoldPreviewPng")
                    ?? (File.Exists(screenshotMigrated) ? screenshotMigrated : null);
                var prevDiff = SafeArtifactPath(arts, "PreviewDiffPng")
                    ?? (File.Exists(screenshotDiff) ? screenshotDiff : null);
                if (cPrev != null && bPrev != null)
                {
                    var genDiff = prevDiff ?? Path.Combine(screenshots, $"{report.Id}-preview-diff.png");
                    return (cPrev, bPrev, prevDiff, genDiff, false);
                }
            }

            // Default or "playwright" for Crystal: prefer captured screenshots if both exist, else preview/design artifacts.
            if (File.Exists(screenshotSource) && File.Exists(screenshotMigrated))
                return (screenshotSource, screenshotMigrated, File.Exists(screenshotDiff) ? screenshotDiff : null, screenshotDiff, false);

            var fallbackCPrev = SafeArtifactPath(arts, "CrystalPreviewPng");
            var fallbackBPrev = SafeArtifactPath(arts, "BoldPreviewPng")
                ?? (File.Exists(screenshotMigrated) ? screenshotMigrated : null);
            if (fallbackCPrev != null && fallbackBPrev != null)
            {
                var prevDiff = SafeArtifactPath(arts, "PreviewDiffPng");
                return (fallbackCPrev, fallbackBPrev, prevDiff, prevDiff ?? screenshotDiff, false);
            }

            var fallbackCDes = SafeArtifactPath(arts, "CrystalDesignPng");
            var fallbackBDes = SafeArtifactPath(arts, "BoldDesignerPng", "RdlDesignPng");
            if (fallbackCDes != null && fallbackBDes != null)
            {
                var desDiff = SafeArtifactPath(arts, "DesignDiffPng");
                return (fallbackCDes, fallbackBDes, desDiff, desDiff ?? Path.Combine(screenshots, $"{report.Id}-design-diff.png"), true);
            }

            return (null, null, null, null, false);
        }

        if (File.Exists(screenshotSource) && File.Exists(screenshotMigrated))
            return (screenshotSource, screenshotMigrated, File.Exists(screenshotDiff) ? screenshotDiff : null, screenshotDiff, false);

        return (null, null, null, null, false);
    }

    /// <summary>
    /// Loads and downsizes the pair of renders, plus the deterministic diff. Returns null when
    /// either render is missing: asking a model to judge one image produces a confident answer
    /// about nothing.
    /// </summary>
    private async Task<ResolvedImages?> ResolveImagesAsync(
        MigrationRun run,
        CatalogItem report,
        CancellationToken ct,
        string? pairId = null)
    {
        var (sourcePath, migratedPath, existingDiffPath, diffWritePath, isDesignPair) =
            await ResolveImagePathsAsync(run, report, ct, pairId);

        if (sourcePath == null || migratedPath == null || !File.Exists(sourcePath) || !File.Exists(migratedPath))
            return null;

        if (!string.IsNullOrEmpty(diffWritePath))
        {
            var diffDir = Path.GetDirectoryName(diffWritePath);
            if (!string.IsNullOrEmpty(diffDir)) Directory.CreateDirectory(diffDir);
        }

        var diffPath = existingDiffPath ?? diffWritePath;

        var score = VisualSimilarityScorer.Score(
            sourcePath,
            migratedPath,
            diffPath,
            _settings.ValidationPixelTolerance);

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
        if (!string.IsNullOrEmpty(diffPath) && File.Exists(diffPath))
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
            score,
            isDesignPair);

        static (int Width, int Height)? Size(AiImagePreparer.Prepared prepared) =>
            prepared.Width > 0 ? (prepared.Width, prepared.Height) : null;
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
