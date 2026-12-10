using System.Text.Json;
using System.Text.Json.Serialization;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Transform;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

[ApiController]
[Route("api/settings")]
public class SettingsController : ControllerBase
{
    private readonly MigrationSettings _settings;
    private readonly CompatibilityRulesLoader _rulesLoader;

    public SettingsController(MigrationSettings settings, CompatibilityRulesLoader rulesLoader)
    {
        _settings = settings;
        _rulesLoader = rulesLoader;
    }

    [HttpGet]
    public IActionResult GetSettings()
    {
        return Ok(_settings);
    }

    [HttpGet("rules")]
    public IActionResult GetRules()
    {
        return Ok(_rulesLoader.LoadRules());
    }

    [HttpPut]
    public IActionResult UpdateSettings([FromBody] MigrationSettings newSettings)
    {
        if (newSettings == null)
        {
            return BadRequest(new { message = "Settings payload is required." });
        }

        var candidate = new MigrationSettings
        {
            StagingRootPath = _settings.StagingRootPath,
            StagingDeleteOnClose = newSettings.StagingDeleteOnClose,
            ExtractionPreferredApi = string.IsNullOrWhiteSpace(newSettings.ExtractionPreferredApi)
                ? _settings.ExtractionPreferredApi
                : newSettings.ExtractionPreferredApi.Trim(),
            ExtractionTimeoutSeconds = _settings.ExtractionTimeoutSeconds,
            ExtractionMaxParallel = newSettings.ExtractionMaxParallel,
            TransformMaxAutoFixAttempts = _settings.TransformMaxAutoFixAttempts,
            TransformRulesUrl = _settings.TransformRulesUrl,
            TransformRulesRefreshHours = _settings.TransformRulesRefreshHours,
            UploadMaxParallel = newSettings.UploadMaxParallel,
            UploadMaxAttempts = _settings.UploadMaxAttempts,
            UploadConflictPolicy = string.IsNullOrWhiteSpace(newSettings.UploadConflictPolicy)
                ? _settings.UploadConflictPolicy
                : newSettings.UploadConflictPolicy.Trim(),
            UploadRetryBackoffSeconds = _settings.UploadRetryBackoffSeconds,
            ValidationDataAccuracyThreshold = newSettings.ValidationDataAccuracyThreshold,
            ValidationVisualSimilarityThreshold = newSettings.ValidationVisualSimilarityThreshold,
            ValidationPixelTolerance = newSettings.ValidationPixelTolerance,
            ValidationSampleRowLimit = newSettings.ValidationSampleRowLimit,
            ValidationMaxParallel = _settings.ValidationMaxParallel,
            ValidationRenderDpi = _settings.ValidationRenderDpi,
            UrlShimEnabled = newSettings.UrlShimEnabled,
            UrlShimListenPath = newSettings.UrlShimListenPath,
            PreviewAllowUntrustedSqlCert = newSettings.PreviewAllowUntrustedSqlCert,
            ConversionKeepEvidence = newSettings.ConversionKeepEvidence,
            ConversionMaxParallel = newSettings.ConversionMaxParallel,
            ConversionPerReportBudgetMb = newSettings.ConversionPerReportBudgetMb,
            ConversionTimeoutSeconds = newSettings.ConversionTimeoutSeconds,
            ConversionDesignerMode = string.IsNullOrWhiteSpace(newSettings.ConversionDesignerMode)
                ? _settings.ConversionDesignerMode
                : newSettings.ConversionDesignerMode.Trim(),
            ConversionDesignerSeconds = newSettings.ConversionDesignerSeconds,
            ConversionComparePreview = string.IsNullOrWhiteSpace(newSettings.ConversionComparePreview)
                ? _settings.ConversionComparePreview
                : newSettings.ConversionComparePreview.Trim(),
            ConversionPreviewPages = newSettings.ConversionPreviewPages,
            ConversionDesignImageMatch = newSettings.ConversionDesignImageMatch,
            ConversionPreviewMatch = newSettings.ConversionPreviewMatch,
            ConversionPreviewRadius = newSettings.ConversionPreviewRadius,
            ConversionAcceptRate = newSettings.ConversionAcceptRate,
            ConversionDesignTarget = newSettings.ConversionDesignTarget,
            ConversionExpressionLoops = newSettings.ConversionExpressionLoops,
            ConversionExpressionBisectBudget = newSettings.ConversionExpressionBisectBudget,
            ConversionMarkerStyle = string.IsNullOrWhiteSpace(newSettings.ConversionMarkerStyle)
                ? _settings.ConversionMarkerStyle
                : newSettings.ConversionMarkerStyle.Trim(),
            ConversionRepairExpressions = newSettings.ConversionRepairExpressions,
            ConversionEvidence = MigrationSettings.NormalizeEvidence(
                string.IsNullOrWhiteSpace(newSettings.ConversionEvidence) ? _settings.ConversionEvidence : newSettings.ConversionEvidence),
            ConversionAiEnabled = newSettings.ConversionAiEnabled,
            ConversionAiModel = string.IsNullOrWhiteSpace(newSettings.ConversionAiModel)
                ? _settings.ConversionAiModel
                : newSettings.ConversionAiModel.Trim(),
            ConversionAiAttempts = newSettings.ConversionAiAttempts,
            ConversionAiStall = newSettings.ConversionAiStall,
            ConversionAiBudgetSeconds = newSettings.ConversionAiBudgetSeconds,
            ConversionAiImages = newSettings.ConversionAiImages,
            ConversionDataFolders = newSettings.ConversionDataFolders,
            AiVisualProvider = newSettings.AiVisualProvider,
            AiVisualModel = newSettings.AiVisualModel,
            AiVisualEndpoint = newSettings.AiVisualEndpoint,
            AiVisualDeployment = newSettings.AiVisualDeployment,
            AiVisualTimeoutSeconds = newSettings.AiVisualTimeoutSeconds,
            AiVisualMaxPerRun = newSettings.AiVisualMaxPerRun,
            AiMaxImageEdge = newSettings.AiMaxImageEdge,
            AiAllowLocalClaudeKey = newSettings.AiAllowLocalClaudeKey,
            AiAllowLocalClaudeHelper = newSettings.AiAllowLocalClaudeHelper,
            AiPrivacyStrictMasking = newSettings.AiPrivacyStrictMasking,
            AiPrivacyMaskScreenshots = newSettings.AiPrivacyMaskScreenshots,
            AiAutoFixEnabled = newSettings.AiAutoFixEnabled,
            AiAutoFixAutoApplySafeFixes = newSettings.AiAutoFixAutoApplySafeFixes,
            AiAutoFixMaxAttempts = newSettings.AiAutoFixMaxAttempts
        };

        var (valid, error) = candidate.ValidateAndNormalize();
        if (!valid)
        {
            return BadRequest(new { message = error ?? "Invalid settings." });
        }

        ApplyMutableSettings(candidate, _settings);
        SavePersistedSettings(_settings);
        return Ok(_settings);
    }

    public static string ResolveDataDirectory(MigrationSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.DatabasePath))
        {
            return Path.GetDirectoryName(Path.GetFullPath(settings.DatabasePath)) ?? AppContext.BaseDirectory;
        }

        if (Directory.Exists("/app/data"))
        {
            return "/app/data";
        }

        return AppContext.BaseDirectory;
    }

    public static string ResolveSettingsFilePath(MigrationSettings settings) =>
        Path.Combine(ResolveDataDirectory(settings), "settings.json");

    public static void LoadPersistedSettings(MigrationSettings settings)
    {
        var path = ResolveSettingsFilePath(settings);
        if (!System.IO.File.Exists(path)) return;

        try
        {
            var json = System.IO.File.ReadAllText(path);
            var persisted = JsonSerializer.Deserialize<PersistedSettingsDto>(json);
            if (persisted == null) return;

            if (persisted.ValidationDataAccuracyThreshold.HasValue)
                settings.ValidationDataAccuracyThreshold = persisted.ValidationDataAccuracyThreshold.Value;
            if (persisted.ValidationVisualSimilarityThreshold.HasValue)
                settings.ValidationVisualSimilarityThreshold = persisted.ValidationVisualSimilarityThreshold.Value;
            if (persisted.ValidationPixelTolerance.HasValue)
                settings.ValidationPixelTolerance = persisted.ValidationPixelTolerance.Value;
            if (persisted.ValidationSampleRowLimit.HasValue)
                settings.ValidationSampleRowLimit = persisted.ValidationSampleRowLimit.Value;
            if (persisted.ExtractionMaxParallel.HasValue)
                settings.ExtractionMaxParallel = persisted.ExtractionMaxParallel.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ExtractionPreferredApi))
                settings.ExtractionPreferredApi = persisted.ExtractionPreferredApi;
            if (persisted.UploadMaxParallel.HasValue)
                settings.UploadMaxParallel = persisted.UploadMaxParallel.Value;
            if (!string.IsNullOrWhiteSpace(persisted.UploadConflictPolicy))
                settings.UploadConflictPolicy = persisted.UploadConflictPolicy;
            if (persisted.StagingDeleteOnClose.HasValue)
                settings.StagingDeleteOnClose = persisted.StagingDeleteOnClose.Value;
            if (persisted.UrlShimEnabled.HasValue)
                settings.UrlShimEnabled = persisted.UrlShimEnabled.Value;
            if (!string.IsNullOrWhiteSpace(persisted.UrlShimListenPath))
                settings.UrlShimListenPath = persisted.UrlShimListenPath;
            if (persisted.PreviewAllowUntrustedSqlCert.HasValue)
                settings.PreviewAllowUntrustedSqlCert = persisted.PreviewAllowUntrustedSqlCert.Value;
            if (persisted.ConversionKeepEvidence.HasValue)
                settings.ConversionKeepEvidence = persisted.ConversionKeepEvidence.Value;
            if (persisted.ConversionMaxParallel.HasValue)
                settings.ConversionMaxParallel = persisted.ConversionMaxParallel.Value;
            if (persisted.ConversionPerReportBudgetMb.HasValue)
                settings.ConversionPerReportBudgetMb = persisted.ConversionPerReportBudgetMb.Value;
            if (persisted.ConversionTimeoutSeconds.HasValue)
                settings.ConversionTimeoutSeconds = persisted.ConversionTimeoutSeconds.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ConversionDesignerMode))
                settings.ConversionDesignerMode = persisted.ConversionDesignerMode;
            if (persisted.ConversionDesignerSeconds.HasValue)
                settings.ConversionDesignerSeconds = persisted.ConversionDesignerSeconds.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ConversionComparePreview))
                settings.ConversionComparePreview = persisted.ConversionComparePreview;
            if (persisted.ConversionPreviewPages.HasValue)
                settings.ConversionPreviewPages = persisted.ConversionPreviewPages.Value;
            if (persisted.ConversionDesignImageMatch.HasValue)
                settings.ConversionDesignImageMatch = persisted.ConversionDesignImageMatch.Value;
            if (persisted.ConversionPreviewMatch.HasValue)
                settings.ConversionPreviewMatch = persisted.ConversionPreviewMatch.Value;
            if (persisted.ConversionPreviewRadius.HasValue)
                settings.ConversionPreviewRadius = persisted.ConversionPreviewRadius.Value;
            if (persisted.ConversionAcceptRate.HasValue)
                settings.ConversionAcceptRate = persisted.ConversionAcceptRate.Value;
            if (persisted.ConversionDesignTarget.HasValue)
                settings.ConversionDesignTarget = persisted.ConversionDesignTarget.Value;
            if (persisted.ConversionExpressionLoops.HasValue)
                settings.ConversionExpressionLoops = persisted.ConversionExpressionLoops.Value;
            if (persisted.ConversionExpressionBisectBudget.HasValue)
                settings.ConversionExpressionBisectBudget = persisted.ConversionExpressionBisectBudget.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ConversionMarkerStyle))
                settings.ConversionMarkerStyle = persisted.ConversionMarkerStyle;
            if (persisted.ConversionRepairExpressions.HasValue)
                settings.ConversionRepairExpressions = persisted.ConversionRepairExpressions.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ConversionEvidence))
                settings.ConversionEvidence = persisted.ConversionEvidence;
            if (persisted.ConversionAiEnabled.HasValue)
                settings.ConversionAiEnabled = persisted.ConversionAiEnabled.Value;
            if (!string.IsNullOrWhiteSpace(persisted.ConversionAiModel))
                settings.ConversionAiModel = persisted.ConversionAiModel;
            if (persisted.ConversionAiAttempts.HasValue)
                settings.ConversionAiAttempts = persisted.ConversionAiAttempts.Value;
            if (persisted.ConversionAiStall.HasValue)
                settings.ConversionAiStall = persisted.ConversionAiStall.Value;
            if (persisted.ConversionAiBudgetSeconds.HasValue)
                settings.ConversionAiBudgetSeconds = persisted.ConversionAiBudgetSeconds.Value;
            if (persisted.ConversionAiImages.HasValue)
                settings.ConversionAiImages = persisted.ConversionAiImages.Value;
            if (persisted.ConversionDataFolders != null)
                settings.ConversionDataFolders = persisted.ConversionDataFolders;
            if (!string.IsNullOrWhiteSpace(persisted.AiVisualProvider))
                settings.AiVisualProvider = persisted.AiVisualProvider;
            if (persisted.AiVisualModel != null)
                settings.AiVisualModel = persisted.AiVisualModel;
            if (persisted.AiVisualEndpoint != null)
                settings.AiVisualEndpoint = persisted.AiVisualEndpoint;
            if (persisted.AiVisualDeployment != null)
                settings.AiVisualDeployment = persisted.AiVisualDeployment;
            if (persisted.AiVisualTimeoutSeconds.HasValue)
                settings.AiVisualTimeoutSeconds = persisted.AiVisualTimeoutSeconds.Value;
            if (persisted.AiVisualMaxPerRun.HasValue)
                settings.AiVisualMaxPerRun = persisted.AiVisualMaxPerRun.Value;
            if (persisted.AiMaxImageEdge.HasValue)
                settings.AiMaxImageEdge = persisted.AiMaxImageEdge.Value;
            if (persisted.AiAllowLocalClaudeKey.HasValue)
                settings.AiAllowLocalClaudeKey = persisted.AiAllowLocalClaudeKey.Value;
            if (persisted.AiAllowLocalClaudeHelper.HasValue)
                settings.AiAllowLocalClaudeHelper = persisted.AiAllowLocalClaudeHelper.Value;
            if (persisted.AiPrivacyStrictMasking.HasValue)
                settings.AiPrivacyStrictMasking = persisted.AiPrivacyStrictMasking.Value;
            if (persisted.AiPrivacyMaskScreenshots.HasValue)
                settings.AiPrivacyMaskScreenshots = persisted.AiPrivacyMaskScreenshots.Value;
            if (persisted.AiAutoFixEnabled.HasValue)
                settings.AiAutoFixEnabled = persisted.AiAutoFixEnabled.Value;
            if (persisted.AiAutoFixAutoApplySafeFixes.HasValue)
                settings.AiAutoFixAutoApplySafeFixes = persisted.AiAutoFixAutoApplySafeFixes.Value;
            if (persisted.AiAutoFixMaxAttempts.HasValue)
                settings.AiAutoFixMaxAttempts = persisted.AiAutoFixMaxAttempts.Value;

            settings.ValidateAndNormalize();
        }
        catch
        {
            // Ignore malformed persisted settings file so startup stays resilient
        }
    }

    private static void SavePersistedSettings(MigrationSettings settings)
    {
        try
        {
            var path = ResolveSettingsFilePath(settings);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var dto = new PersistedSettingsDto
            {
                ValidationDataAccuracyThreshold = settings.ValidationDataAccuracyThreshold,
                ValidationVisualSimilarityThreshold = settings.ValidationVisualSimilarityThreshold,
                ValidationPixelTolerance = settings.ValidationPixelTolerance,
                ValidationSampleRowLimit = settings.ValidationSampleRowLimit,
                ExtractionMaxParallel = settings.ExtractionMaxParallel,
                ExtractionPreferredApi = settings.ExtractionPreferredApi,
                UploadMaxParallel = settings.UploadMaxParallel,
                UploadConflictPolicy = settings.UploadConflictPolicy,
                StagingDeleteOnClose = settings.StagingDeleteOnClose,
                UrlShimEnabled = settings.UrlShimEnabled,
                UrlShimListenPath = settings.UrlShimListenPath,
                PreviewAllowUntrustedSqlCert = settings.PreviewAllowUntrustedSqlCert,
                ConversionKeepEvidence = settings.ConversionKeepEvidence,
                ConversionMaxParallel = settings.ConversionMaxParallel,
                ConversionPerReportBudgetMb = settings.ConversionPerReportBudgetMb,
                ConversionTimeoutSeconds = settings.ConversionTimeoutSeconds,
                ConversionDesignerMode = settings.ConversionDesignerMode,
                ConversionDesignerSeconds = settings.ConversionDesignerSeconds,
                ConversionComparePreview = settings.ConversionComparePreview,
                ConversionPreviewPages = settings.ConversionPreviewPages,
                ConversionDesignImageMatch = settings.ConversionDesignImageMatch,
                ConversionPreviewMatch = settings.ConversionPreviewMatch,
                ConversionPreviewRadius = settings.ConversionPreviewRadius,
                ConversionAcceptRate = settings.ConversionAcceptRate,
                ConversionDesignTarget = settings.ConversionDesignTarget,
                ConversionExpressionLoops = settings.ConversionExpressionLoops,
                ConversionExpressionBisectBudget = settings.ConversionExpressionBisectBudget,
                ConversionMarkerStyle = settings.ConversionMarkerStyle,
                ConversionRepairExpressions = settings.ConversionRepairExpressions,
                ConversionEvidence = settings.ConversionEvidence,
                ConversionAiEnabled = settings.ConversionAiEnabled,
                ConversionAiModel = settings.ConversionAiModel,
                ConversionAiAttempts = settings.ConversionAiAttempts,
                ConversionAiStall = settings.ConversionAiStall,
                ConversionAiBudgetSeconds = settings.ConversionAiBudgetSeconds,
                ConversionAiImages = settings.ConversionAiImages,
                ConversionDataFolders = settings.ConversionDataFolders,
                AiVisualProvider = settings.AiVisualProvider,
                AiVisualModel = settings.AiVisualModel,
                AiVisualEndpoint = settings.AiVisualEndpoint,
                AiVisualDeployment = settings.AiVisualDeployment,
                AiVisualTimeoutSeconds = settings.AiVisualTimeoutSeconds,
                AiVisualMaxPerRun = settings.AiVisualMaxPerRun,
                AiMaxImageEdge = settings.AiMaxImageEdge,
                AiAllowLocalClaudeKey = settings.AiAllowLocalClaudeKey,
                AiAllowLocalClaudeHelper = settings.AiAllowLocalClaudeHelper,
                AiPrivacyStrictMasking = settings.AiPrivacyStrictMasking,
                AiPrivacyMaskScreenshots = settings.AiPrivacyMaskScreenshots,
                AiAutoFixEnabled = settings.AiAutoFixEnabled,
                AiAutoFixAutoApplySafeFixes = settings.AiAutoFixAutoApplySafeFixes,
                AiAutoFixMaxAttempts = settings.AiAutoFixMaxAttempts
            };
            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            System.IO.File.WriteAllText(path, json);
        }
        catch
        {
            // Keep running even if read-only volume prevents persistence
        }
    }

    private static void ApplyMutableSettings(MigrationSettings src, MigrationSettings dst)
    {
        dst.ValidationDataAccuracyThreshold = src.ValidationDataAccuracyThreshold;
        dst.ValidationVisualSimilarityThreshold = src.ValidationVisualSimilarityThreshold;
        dst.ValidationPixelTolerance = src.ValidationPixelTolerance;
        dst.ValidationSampleRowLimit = src.ValidationSampleRowLimit;
        dst.ExtractionMaxParallel = src.ExtractionMaxParallel;
        dst.ExtractionPreferredApi = src.ExtractionPreferredApi;
        dst.UploadMaxParallel = src.UploadMaxParallel;
        dst.UploadConflictPolicy = src.UploadConflictPolicy;
        dst.StagingDeleteOnClose = src.StagingDeleteOnClose;
        dst.UrlShimEnabled = src.UrlShimEnabled;
        dst.UrlShimListenPath = src.UrlShimListenPath;
        dst.PreviewAllowUntrustedSqlCert = src.PreviewAllowUntrustedSqlCert;
        dst.ConversionKeepEvidence = src.ConversionKeepEvidence;
        dst.ConversionMaxParallel = src.ConversionMaxParallel;
        dst.ConversionPerReportBudgetMb = src.ConversionPerReportBudgetMb;
        dst.ConversionTimeoutSeconds = src.ConversionTimeoutSeconds;
        dst.ConversionDesignerMode = src.ConversionDesignerMode;
        dst.ConversionDesignerSeconds = src.ConversionDesignerSeconds;
        dst.ConversionComparePreview = src.ConversionComparePreview;
        dst.ConversionPreviewPages = src.ConversionPreviewPages;
        dst.ConversionDesignImageMatch = src.ConversionDesignImageMatch;
        dst.ConversionPreviewMatch = src.ConversionPreviewMatch;
        dst.ConversionPreviewRadius = src.ConversionPreviewRadius;
        dst.ConversionAcceptRate = src.ConversionAcceptRate;
        dst.ConversionDesignTarget = src.ConversionDesignTarget;
        dst.ConversionExpressionLoops = src.ConversionExpressionLoops;
        dst.ConversionExpressionBisectBudget = src.ConversionExpressionBisectBudget;
        dst.ConversionMarkerStyle = src.ConversionMarkerStyle;
        dst.ConversionRepairExpressions = src.ConversionRepairExpressions;
        dst.ConversionEvidence = src.ConversionEvidence;
        dst.ConversionAiEnabled = src.ConversionAiEnabled;
        dst.ConversionAiModel = src.ConversionAiModel;
        dst.ConversionAiAttempts = src.ConversionAiAttempts;
        dst.ConversionAiStall = src.ConversionAiStall;
        dst.ConversionAiBudgetSeconds = src.ConversionAiBudgetSeconds;
        dst.ConversionAiImages = src.ConversionAiImages;
        dst.ConversionDataFolders = src.ConversionDataFolders;
        dst.AiVisualProvider = src.AiVisualProvider;
        dst.AiVisualModel = src.AiVisualModel;
        dst.AiVisualEndpoint = src.AiVisualEndpoint;
        dst.AiVisualDeployment = src.AiVisualDeployment;
        dst.AiVisualTimeoutSeconds = src.AiVisualTimeoutSeconds;
        dst.AiVisualMaxPerRun = src.AiVisualMaxPerRun;
        dst.AiMaxImageEdge = src.AiMaxImageEdge;
        dst.AiAllowLocalClaudeKey = src.AiAllowLocalClaudeKey;
        dst.AiAllowLocalClaudeHelper = src.AiAllowLocalClaudeHelper;
        dst.AiPrivacyStrictMasking = src.AiPrivacyStrictMasking;
        dst.AiPrivacyMaskScreenshots = src.AiPrivacyMaskScreenshots;
        dst.AiAutoFixEnabled = src.AiAutoFixEnabled;
        dst.AiAutoFixAutoApplySafeFixes = src.AiAutoFixAutoApplySafeFixes;
        dst.AiAutoFixMaxAttempts = src.AiAutoFixMaxAttempts;
    }

    private sealed class PersistedSettingsDto
    {
        [JsonPropertyName("Validation.DataAccuracyThreshold")]
        public decimal? ValidationDataAccuracyThreshold { get; set; }
        [JsonPropertyName("Validation.VisualSimilarityThreshold")]
        public decimal? ValidationVisualSimilarityThreshold { get; set; }
        [JsonPropertyName("Validation.PixelTolerance")]
        public int? ValidationPixelTolerance { get; set; }
        [JsonPropertyName("Validation.SampleRowLimit")]
        public int? ValidationSampleRowLimit { get; set; }
        [JsonPropertyName("Extraction.MaxParallel")]
        public int? ExtractionMaxParallel { get; set; }
        [JsonPropertyName("Extraction.PreferredApi")]
        public string? ExtractionPreferredApi { get; set; }
        [JsonPropertyName("Upload.MaxParallel")]
        public int? UploadMaxParallel { get; set; }
        [JsonPropertyName("Upload.ConflictPolicy")]
        public string? UploadConflictPolicy { get; set; }
        [JsonPropertyName("Staging.DeleteOnClose")]
        public bool? StagingDeleteOnClose { get; set; }
        [JsonPropertyName("UrlShim.Enabled")]
        public bool? UrlShimEnabled { get; set; }
        [JsonPropertyName("UrlShim.ListenPath")]
        public string? UrlShimListenPath { get; set; }
        [JsonPropertyName("Preview.AllowUntrustedSqlCert")]
        public bool? PreviewAllowUntrustedSqlCert { get; set; }
        [JsonPropertyName("Conversion.KeepEvidence")]
        public bool? ConversionKeepEvidence { get; set; }
        [JsonPropertyName("Conversion.MaxParallel")]
        public int? ConversionMaxParallel { get; set; }
        [JsonPropertyName("Conversion.PerReportBudgetMb")]
        public int? ConversionPerReportBudgetMb { get; set; }
        [JsonPropertyName("Conversion.TimeoutSeconds")]
        public int? ConversionTimeoutSeconds { get; set; }
        [JsonPropertyName("Conversion.DesignerMode")]
        public string? ConversionDesignerMode { get; set; }
        [JsonPropertyName("Conversion.DesignerSeconds")]
        public int? ConversionDesignerSeconds { get; set; }
        [JsonPropertyName("Conversion.ComparePreview")]
        public string? ConversionComparePreview { get; set; }
        [JsonPropertyName("Conversion.PreviewPages")]
        public int? ConversionPreviewPages { get; set; }
        [JsonPropertyName("Conversion.DesignImageMatch")]
        public decimal? ConversionDesignImageMatch { get; set; }
        [JsonPropertyName("Conversion.PreviewMatch")]
        public decimal? ConversionPreviewMatch { get; set; }
        [JsonPropertyName("Conversion.PreviewRadius")]
        public int? ConversionPreviewRadius { get; set; }
        [JsonPropertyName("Conversion.AcceptRate")]
        public int? ConversionAcceptRate { get; set; }
        [JsonPropertyName("Conversion.DesignTarget")]
        public int? ConversionDesignTarget { get; set; }
        [JsonPropertyName("Conversion.ExpressionLoops")]
        public int? ConversionExpressionLoops { get; set; }
        [JsonPropertyName("Conversion.ExpressionBisectBudget")]
        public int? ConversionExpressionBisectBudget { get; set; }
        [JsonPropertyName("Conversion.MarkerStyle")]
        public string? ConversionMarkerStyle { get; set; }
        [JsonPropertyName("Conversion.RepairExpressions")]
        public bool? ConversionRepairExpressions { get; set; }
        [JsonPropertyName("Conversion.Evidence")]
        public string? ConversionEvidence { get; set; }
        [JsonPropertyName("Conversion.AiEnabled")]
        public bool? ConversionAiEnabled { get; set; }
        [JsonPropertyName("Conversion.AiModel")]
        public string? ConversionAiModel { get; set; }
        [JsonPropertyName("Conversion.AiAttempts")]
        public int? ConversionAiAttempts { get; set; }
        [JsonPropertyName("Conversion.AiStall")]
        public int? ConversionAiStall { get; set; }
        [JsonPropertyName("Conversion.AiBudgetSeconds")]
        public int? ConversionAiBudgetSeconds { get; set; }
        [JsonPropertyName("Conversion.AiImages")]
        public bool? ConversionAiImages { get; set; }
        [JsonPropertyName("Conversion.DataFolders")]
        public string? ConversionDataFolders { get; set; }

        // AI review. Provider choice and model only — the key itself is never written here, or
        // anywhere else on disk outside the encrypted credential vault.
        [JsonPropertyName("Ai.Visual.Provider")]
        public string? AiVisualProvider { get; set; }
        [JsonPropertyName("Ai.Visual.Model")]
        public string? AiVisualModel { get; set; }
        [JsonPropertyName("Ai.Visual.Endpoint")]
        public string? AiVisualEndpoint { get; set; }
        [JsonPropertyName("Ai.Visual.Deployment")]
        public string? AiVisualDeployment { get; set; }
        [JsonPropertyName("Ai.Visual.TimeoutSeconds")]
        public int? AiVisualTimeoutSeconds { get; set; }
        [JsonPropertyName("Ai.Visual.MaxPerRun")]
        public int? AiVisualMaxPerRun { get; set; }
        [JsonPropertyName("Ai.MaxImageEdge")]
        public int? AiMaxImageEdge { get; set; }

        public bool? AiAllowLocalClaudeKey { get; set; }

        public bool? AiAllowLocalClaudeHelper { get; set; }

        [JsonPropertyName("Ai.Privacy.StrictMasking")]
        public bool? AiPrivacyStrictMasking { get; set; }

        [JsonPropertyName("Ai.Privacy.MaskScreenshots")]
        public bool? AiPrivacyMaskScreenshots { get; set; }

        [JsonPropertyName("Ai.AutoFix.Enabled")]
        public bool? AiAutoFixEnabled { get; set; }

        [JsonPropertyName("Ai.AutoFix.AutoApplySafeFixes")]
        public bool? AiAutoFixAutoApplySafeFixes { get; set; }

        [JsonPropertyName("Ai.AutoFix.MaxAttempts")]
        public int? AiAutoFixMaxAttempts { get; set; }
    }
}
