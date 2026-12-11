using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Configuration;

/// <summary>
/// Configuration settings for the Bold Reports Migrate module with defaults matching the specification.
/// </summary>
public class MigrationSettings
{
    /// <summary>
    /// The configuration section the product reads: <c>BoldReportsMigrate:*</c> in appsettings.json,
    /// <c>BoldReportsMigrate__*</c> as environment variables.
    /// </summary>
    public const string SectionName = "BoldReportsMigrate";

    /// <summary>
    /// The section name used before the product was renamed to Bold Reports Migrate. It is still
    /// bound — first, so a key in <see cref="SectionName"/> wins — so that an existing
    /// appsettings.json or an existing set of <c>BoldMigrate__*</c> environment variables keeps
    /// working untouched. Do not remove it without a migration note.
    /// </summary>
    public const string LegacySectionName = "BoldMigrate";

    /// <summary>
    /// BoldReportsMigrate.Enabled: Hides the module entirely when false.
    /// Default: true
    /// </summary>
    [JsonPropertyName("BoldReportsMigrate.Enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Staging.RootPath: Where downloaded files are held on disk.
    /// Default: Server data directory, "/migrations"
    /// </summary>
    [JsonPropertyName("Staging.RootPath")]
    public string StagingRootPath { get; set; } = "/migrations";

    /// <summary>
    /// Staging.DeleteOnClose: Whether staging files are deleted when the run closes.
    /// MUST NOT default to false.
    /// Default: true
    /// </summary>
    [JsonPropertyName("Staging.DeleteOnClose")]
    public bool StagingDeleteOnClose { get; set; } = true;

    /// <summary>
    /// Extraction.PreferredApi: Auto, RestV2, or Soap2010.
    /// Default: "Auto"
    /// </summary>
    [JsonPropertyName("Extraction.PreferredApi")]
    public string ExtractionPreferredApi { get; set; } = "Auto";

    /// <summary>
    /// Extraction.TimeoutSeconds: Per-request timeout against the source server (30 to 600).
    /// Default: 100
    /// </summary>
    [JsonPropertyName("Extraction.TimeoutSeconds")]
    public int ExtractionTimeoutSeconds { get; set; } = 100;

    /// <summary>
    /// Extraction.MaxParallel: Concurrent downloads (1 to 16).
    /// Default: 4
    /// </summary>
    [JsonPropertyName("Extraction.MaxParallel")]
    public int ExtractionMaxParallel { get; set; } = 4;

    /// <summary>
    /// Transform.MaxAutoFixAttempts: Attempts before a report goes to review (1 to 5).
    /// Default: 3
    /// </summary>
    [JsonPropertyName("Transform.MaxAutoFixAttempts")]
    public int TransformMaxAutoFixAttempts { get; set; } = 3;

    /// <summary>
    /// Transform.RulesUrl: URL or file path where compatibility rules are loaded from.
    /// Default: bundled file ("rules.json")
    /// </summary>
    [JsonPropertyName("Transform.RulesUrl")]
    public string TransformRulesUrl { get; set; } = "rules.json";

    /// <summary>
    /// Transform.RulesRefreshHours: How often rules are refreshed (1 to 720).
    /// Default: 24
    /// </summary>
    [JsonPropertyName("Transform.RulesRefreshHours")]
    public int TransformRulesRefreshHours { get; set; } = 24;

    /// <summary>
    /// Upload.MaxParallel: Concurrent uploads (1 to 16).
    /// Default: 4
    /// </summary>
    [JsonPropertyName("Upload.MaxParallel")]
    public int UploadMaxParallel { get; set; } = 4;

    /// <summary>
    /// Upload.MaxAttempts: Before a report is marked failed (1 to 10).
    /// Default: 3
    /// </summary>
    [JsonPropertyName("Upload.MaxAttempts")]
    public int UploadMaxAttempts { get; set; } = 3;

    /// <summary>
    /// Upload.ConflictPolicy: How destination conflicts are handled during upload: Skip, Overwrite, or Rename.
    /// Default: "Skip"
    /// </summary>
    [JsonPropertyName("Upload.ConflictPolicy")]
    public string UploadConflictPolicy { get; set; } = "Skip";

    /// <summary>
    /// Upload.RetryBackoffSeconds: Fixed schedule, not exponential, so a run's duration is predictable.
    /// Default: [2, 8, 30]
    /// </summary>
    [JsonPropertyName("Upload.RetryBackoffSeconds")]
    public int[] UploadRetryBackoffSeconds { get; set; } = [2, 8, 30];

    /// <summary>
    /// Validation.DataAccuracyThreshold: Percentage at or above which a report passes automatically (90.0 to 100.0).
    /// Default: 99.5
    /// </summary>
    [JsonPropertyName("Validation.DataAccuracyThreshold")]
    public decimal ValidationDataAccuracyThreshold { get; set; } = 99.5m;

    /// <summary>
    /// Validation.VisualSimilarityThreshold: Percentage at or above which visual check passes (80.0 to 100.0).
    /// Default: 95.0
    /// </summary>
    [JsonPropertyName("Validation.VisualSimilarityThreshold")]
    public decimal ValidationVisualSimilarityThreshold { get; set; } = 95.0m;

    /// <summary>
    /// Validation.PixelTolerance: Per-channel tolerance before a pixel counts as different (0 to 10).
    /// Default: 2
    /// </summary>
    [JsonPropertyName("Validation.PixelTolerance")]
    public int ValidationPixelTolerance { get; set; } = 2;

    /// <summary>
    /// Validation.SampleRowLimit: Rows compared per report before sampling begins (1000 to 1000000).
    /// Default: 10000
    /// </summary>
    [JsonPropertyName("Validation.SampleRowLimit")]
    public int ValidationSampleRowLimit { get; set; } = 10000;

    /// <summary>
    /// How long a single staged report may take to render during Step 3 validation.
    /// Raised from the old hard-coded 30s: real reports with live queries routinely needed longer
    /// and were reported as timeouts rather than as slow.
    /// </summary>
    public int ValidationRenderTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Validation.MaxParallel: Concurrent renders (1 to 8). Deliberately lower than upload.
    /// Default: 2
    /// </summary>
    [JsonPropertyName("Validation.MaxParallel")]
    public int ValidationMaxParallel { get; set; } = 2;

    /// <summary>
    /// Validation.RenderDpi: MUST be identical on both servers (96 or 150).
    /// Default: 96
    /// </summary>
    [JsonPropertyName("Validation.RenderDpi")]
    public int ValidationRenderDpi { get; set; } = 96;

    /// <summary>
    /// Ai.Visual.Provider: which bring-your-own-key vision provider judges the two renders —
    /// "anthropic", "openai", "gemini" or "azure-openai". The key itself never lives here; it is
    /// held in the credential vault.
    /// Default: "anthropic"
    /// </summary>
    [JsonPropertyName("Ai.Visual.Provider")]
    public string AiVisualProvider { get; set; } = "anthropic";

    /// <summary>
    /// Ai.Visual.Model: the model id to call. Empty means "use the provider's shipped default",
    /// which is how a model id can change without an operator having to edit anything.
    /// Default: null
    /// </summary>
    [JsonPropertyName("Ai.Visual.Model")]
    public string? AiVisualModel { get; set; }

    /// <summary>
    /// Ai.Visual.Endpoint: Azure OpenAI resource endpoint. The only operator-supplied host in this
    /// feature, so it is the only one checked by OutboundUrlGuard.
    /// Default: null
    /// </summary>
    [JsonPropertyName("Ai.Visual.Endpoint")]
    public string? AiVisualEndpoint { get; set; }

    /// <summary>
    /// Ai.Visual.Deployment: Azure OpenAI deployment name, which is what Azure treats as the model.
    /// Default: null
    /// </summary>
    [JsonPropertyName("Ai.Visual.Deployment")]
    public string? AiVisualDeployment { get; set; }

    /// <summary>
    /// Ai.Visual.TimeoutSeconds: how long one verdict may take (10 to 600).
    /// Default: 90
    /// </summary>
    [JsonPropertyName("Ai.Visual.TimeoutSeconds")]
    public int AiVisualTimeoutSeconds { get; set; } = 90;

    /// <summary>
    /// Ai.Visual.MaxPerRun: runaway guard on how many reports in one run may be judged (1 to 500).
    /// Reviews are on demand, so this is a ceiling rather than a budget to plan around.
    /// Default: 25
    /// </summary>
    [JsonPropertyName("Ai.Visual.MaxPerRun")]
    public int AiVisualMaxPerRun { get; set; } = 25;

    /// <summary>
    /// Ai.MaxImageEdge: longest edge, in pixels, that a render is downscaled to before it is sent
    /// (256 to 4096). Past roughly 1568 the extra pixels are paid for and not used.
    /// Default: 1568
    /// </summary>
    [JsonPropertyName("Ai.MaxImageEdge")]
    public int AiMaxImageEdge { get; set; } = 1568;

    /// <summary>
    /// Ai.AllowLocalClaudeKey: when true, an Anthropic key this machine already holds — the
    /// ANTHROPIC_API_KEY environment variable, or env.ANTHROPIC_API_KEY in the operator's own
    /// ~/.claude/settings.json — is used without being pasted again. A key saved in the vault
    /// always wins. The Claude sign-in token is never read: it is a subscription credential, not
    /// an API key.
    /// Default: true
    /// </summary>
    [JsonPropertyName("Ai.AllowLocalClaudeKey")]
    public bool AiAllowLocalClaudeKey { get; set; } = true;

    /// <summary>
    /// Ai.AllowLocalClaudeHelper: whether the apiKeyHelper command named in ~/.claude/settings.json
    /// may be executed to obtain that key. Separate from Ai.AllowLocalClaudeKey because this one
    /// runs a command rather than reading a value. Ignored when Ai.AllowLocalClaudeKey is false.
    /// Default: true
    /// </summary>
    [JsonPropertyName("Ai.AllowLocalClaudeHelper")]
    public bool AiAllowLocalClaudeHelper { get; set; } = true;

    /// <summary>
    /// Ai.Privacy.StrictMasking: when true, applies Tier 2 reversible masking (pseudonymizing
    /// dataset fields, parameter names, SQL identifiers, and sensitive static literals) on top of
    /// Tier 1 secret/connection-string withholding before calling external AI providers, and
    /// deterministically remaps AI edits back onto the real report.
    /// Default: true
    /// </summary>
    [JsonPropertyName("Ai.Privacy.StrictMasking")]
    public bool AiPrivacyStrictMasking { get; set; } = true;

    /// <summary>
    /// Ai.Privacy.MaskScreenshots: when true, avoids sending real-data source/destination PNGs
    /// to external vision models and uses synthetic sample-data layout audits or local-only visual
    /// scoring instead.
    /// Default: false
    /// </summary>
    [JsonPropertyName("Ai.Privacy.MaskScreenshots")]
    public bool AiPrivacyMaskScreenshots { get; set; } = false;

    /// <summary>
    /// Ai.AutoFix.Enabled: opt-in automated 3-attempt AI repair &amp; verification pass for reports
    /// with compatibility gaps, render errors, or visual issues.
    /// Default: false
    /// </summary>
    [JsonPropertyName("Ai.AutoFix.Enabled")]
    public bool AiAutoFixEnabled { get; set; } = false;

    /// <summary>
    /// Ai.AutoFix.AutoApplySafeFixes: when opt-in Auto-Fix &amp; Verify is run and passes
    /// verification, layout/style/expression fixes auto-apply to staging (keeping .original.rdl
    /// for 1-click Revert). Query/field edits ALWAYS pause for explicit operator Accept.
    /// Default: true
    /// </summary>
    [JsonPropertyName("Ai.AutoFix.AutoApplySafeFixes")]
    public bool AiAutoFixAutoApplySafeFixes { get; set; } = true;

    /// <summary>
    /// Ai.AutoFix.MaxAttempts: maximum number of AI repair + verification retries per report
    /// before escalating to Bold Reports Support (1 to 3).
    /// Default: 3
    /// </summary>
    [JsonPropertyName("Ai.AutoFix.MaxAttempts")]
    public int AiAutoFixMaxAttempts { get; set; } = 3;

    /// <summary>
    /// Run.ScheduledWindow: Cron expression when heavy stages run, or null.
    /// Default: null (not set)
    /// </summary>
    [JsonPropertyName("Run.ScheduledWindow")]
    public string? RunScheduledWindow { get; set; }

    /// <summary>
    /// Logging.Level: Trace to Error.
    /// Default: "Information"
    /// </summary>
    [JsonPropertyName("Logging.Level")]
    public string LoggingLevel { get; set; } = "Information";

    /// <summary>
    /// Logging.RetentionDays: Retention period for system logs (7 to 365).
    /// Default: 90
    /// </summary>
    [JsonPropertyName("Logging.RetentionDays")]
    public int LoggingRetentionDays { get; set; } = 90;

    /// <summary>
    /// UrlShim.Enabled: Switched on explicitly at cutover.
    /// Default: false
    /// </summary>
    [JsonPropertyName("UrlShim.Enabled")]
    public bool UrlShimEnabled { get; set; } = false;

    /// <summary>
    /// UrlShim.ListenPath: Must match the old SSRS path.
    /// Default: "/ReportServer"
    /// </summary>
    [JsonPropertyName("UrlShim.ListenPath")]
    public string UrlShimListenPath { get; set; } = "/ReportServer";

    /// <summary>
    /// Optional explicit CORS allowed origins. Empty = same-origin only (no wildcard AllowAll).
    /// </summary>
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>
    /// Optional allowlisted parent directories for Local Folder Migration.
    ///
    /// When empty, the folder browser and local-folder import still reject relative traversal
    /// segments, UNC and device paths, and operating system directories (the Windows and Program
    /// Files trees; /etc, /proc, /sys, /dev, /boot and /root) — see
    /// <see cref="Common.LocalFolderGuard"/>. Setting a root here narrows that further to exactly
    /// the directories named, and an explicit root also overrides the operating-system deny list.
    /// </summary>
    public string[] AllowedLocalFolderRoots { get; set; } = [];

    /// <summary>
    /// Optional allowlist of hosts Bold Reports Migrate may make server-side requests to (source SSRS/PBIRS
    /// and destination Bold Reports servers). Empty = any host except link-local / cloud metadata
    /// endpoints, which <see cref="Common.OutboundUrlGuard"/> always blocks.
    /// </summary>
    public string[] AllowedSourceHosts { get; set; } = [];

    /// <summary>
    /// Origin of the Bold Reports destination server the operator is currently connected to.
    /// Runtime state rather than configuration: it is set when a destination is connected and
    /// hydrated at startup from the active run. SecurityMiddleware needs it to widen the CSP so
    /// the embedded Viewer/Designer can reach that server, which `connect-src 'self'` would block.
    /// </summary>
    [JsonIgnore]
    public string? DestinationServerUrl { get; set; }

    /// <summary>
    /// Optional static operator access token. When set, all /api requests require Bearer/session auth.
    /// </summary>
    [JsonIgnore]
    public string? ApiAccessToken { get; set; }

    /// <summary>
    /// Optional SQLite database file path override (defaults to /app/data/boldmigrate.db in containers).
    /// </summary>
    public string? DatabasePath { get; set; }

    /// <summary>
    /// When true, local preview injects TrustServerCertificate=True for SQL Server connections.
    /// Default: false (only injected for loopback hosts unless explicitly enabled).
    /// </summary>
    [JsonPropertyName("Preview.AllowUntrustedSqlCert")]
    public bool PreviewAllowUntrustedSqlCert { get; set; } = false;

    [JsonPropertyName("Conversion.KeepEvidence")]
    public bool ConversionKeepEvidence { get; set; } = true;

    /// <summary>
    /// How many reports convert at once. 0 means "work it out from this machine", which is the
    /// honest default: the ceiling is memory, not CPU, and a hard 4 held a 64 GB box at the same
    /// throughput as a laptop. See <c>CrystalConversionService.ResolveParallelism</c>.
    /// </summary>
    [JsonPropertyName("Conversion.MaxParallel")]
    public int ConversionMaxParallel { get; set; }

    /// <summary>
    /// Memory to allow per concurrent report, in MB. A full-evidence conversion holds a net48
    /// worker, a headless browser and up to two renderers at once, which measures at roughly
    /// 1.2-2.3 GB; a leaner evidence tier holds no browser at all.
    /// </summary>
    [JsonPropertyName("Conversion.PerReportBudgetMb")]
    public int ConversionPerReportBudgetMb { get; set; } = 1600;

    [JsonPropertyName("Conversion.TimeoutSeconds")]
    public int ConversionTimeoutSeconds { get; set; } = 600;

    [JsonPropertyName("Conversion.DesignerMode")]
    public string ConversionDesignerMode { get; set; } = "auto";

    [JsonPropertyName("Conversion.DesignerSeconds")]
    public int ConversionDesignerSeconds { get; set; } = 90;

    [JsonPropertyName("Conversion.ComparePreview")]
    public string ConversionComparePreview { get; set; } = "auto";

    [JsonPropertyName("Conversion.PreviewPages")]
    public int ConversionPreviewPages { get; set; } = 2;

    [JsonPropertyName("Conversion.DesignImageMatch")]
    public decimal ConversionDesignImageMatch { get; set; } = 0.96m;

    [JsonPropertyName("Conversion.PreviewMatch")]
    public decimal ConversionPreviewMatch { get; set; } = 0.75m;

    [JsonPropertyName("Conversion.PreviewRadius")]
    public int ConversionPreviewRadius { get; set; } = 4;

    [JsonPropertyName("Conversion.AcceptRate")]
    public int ConversionAcceptRate { get; set; } = 95;

    [JsonPropertyName("Conversion.DesignTarget")]
    public int ConversionDesignTarget { get; set; } = 98;

    [JsonPropertyName("Conversion.ExpressionLoops")]
    public int ConversionExpressionLoops { get; set; } = 5;

    /// <summary>
    /// How many renders one report's expression bisection may spend. Each render is a cold WPF start of
    /// BoldRender.exe; with the loop limit at 5 and a hundred candidate expressions, the bisector could
    /// cost minutes of pure process startup on a single report, invisibly, inside "phase 5".
    /// </summary>
    [JsonPropertyName("Conversion.ExpressionBisectBudget")]
    public int ConversionExpressionBisectBudget { get; set; } = 20;

    [JsonPropertyName("Conversion.MarkerStyle")]
    public string ConversionMarkerStyle { get; set; } = "Visible";

    [JsonPropertyName("Conversion.RepairExpressions")]
    public bool ConversionRepairExpressions { get; set; } = true;

    /// <summary>
    /// Conversion.Evidence: how much proof a conversion pass produces.
    /// "full" runs every phase. "essential" keeps the conversion, the mapping, the expressions,
    /// the RDL confirmation and the in-process design comparison, and skips the Crystal preview,
    /// the Bold designer host, the headless browser and the preview diff &#8212; which is where most
    /// of a report's wall-clock time goes. "none" also leaves the design drawings uncompared.
    /// What a tier drops is recorded as absent, never as a zero score, and a report converted
    /// cheaply can be proved afterwards from its compare view.
    /// Default: "full"
    /// </summary>
    [JsonPropertyName("Conversion.Evidence")]
    public string ConversionEvidence { get; set; } = "full";

    [JsonPropertyName("Conversion.AiEnabled")]
    public bool ConversionAiEnabled { get; set; } = false;

    [JsonPropertyName("Conversion.AiModel")]
    public string ConversionAiModel { get; set; } = "claude-opus-5-5";

    /// <summary>
    /// Conversion.AiAttempts: how many times the Crystal AI repair loop may propose fixes and
    /// re-run phases 4&#8211;8 (1 to 10). Each attempt re-runs those phases from scratch, including a
    /// fresh browser, so an unbounded loop is a multi-minute tail on one report that the host's
    /// own worker timeout then cuts off, losing the best attempt with it.
    /// 0 is read as the default rather than as "unlimited", which is what it used to mean.
    /// Default: 3
    /// </summary>
    [JsonPropertyName("Conversion.AiAttempts")]
    public int ConversionAiAttempts { get; set; } = 3;

    /// <summary>
    /// Conversion.AiBudgetSeconds: wall-clock ceiling on the whole AI repair loop for one report
    /// (60 to 3600). When it is spent the loop stops <em>cleanly</em> between attempts and keeps
    /// its best result, rather than being killed mid-attempt by the worker timeout.
    /// Default: 900
    /// </summary>
    [JsonPropertyName("Conversion.AiBudgetSeconds")]
    public int ConversionAiBudgetSeconds { get; set; } = 900;

    [JsonPropertyName("Conversion.AiStall")]
    public int ConversionAiStall { get; set; } = 3;

    [JsonPropertyName("Conversion.AiImages")]
    public bool ConversionAiImages { get; set; } = true;

    [JsonPropertyName("Conversion.DataFolders")]
    public string? ConversionDataFolders { get; set; }

    /// <summary>
    /// Clamps and validates mutable settings to safe operational bounds.
    /// </summary>
    public (bool Valid, string? Error) ValidateAndNormalize()
    {
        ExtractionTimeoutSeconds = Math.Clamp(ExtractionTimeoutSeconds, 30, 600);
        ExtractionMaxParallel = Math.Clamp(ExtractionMaxParallel, 1, 16);
        TransformMaxAutoFixAttempts = Math.Clamp(TransformMaxAutoFixAttempts, 1, 5);
        TransformRulesRefreshHours = Math.Clamp(TransformRulesRefreshHours, 1, 720);
        UploadMaxParallel = Math.Clamp(UploadMaxParallel, 1, 16);
        UploadMaxAttempts = Math.Clamp(UploadMaxAttempts, 1, 10);
        ValidationDataAccuracyThreshold = Math.Clamp(ValidationDataAccuracyThreshold, 90.0m, 100.0m);
        ValidationVisualSimilarityThreshold = Math.Clamp(ValidationVisualSimilarityThreshold, 80.0m, 100.0m);
        ValidationPixelTolerance = Math.Clamp(ValidationPixelTolerance, 0, 10);
        ValidationSampleRowLimit = Math.Clamp(ValidationSampleRowLimit, 100, 1_000_000);
        ValidationRenderTimeoutSeconds = Math.Clamp(ValidationRenderTimeoutSeconds, 15, 600);
        ValidationMaxParallel = Math.Clamp(ValidationMaxParallel, 1, 8);
        LoggingRetentionDays = Math.Clamp(LoggingRetentionDays, 7, 365);

        AiVisualProvider = NormalizeAiProvider(AiVisualProvider);
        AiVisualModel = Blank(AiVisualModel);
        AiVisualEndpoint = Blank(AiVisualEndpoint)?.TrimEnd('/');
        AiVisualDeployment = Blank(AiVisualDeployment);
        AiVisualTimeoutSeconds = Math.Clamp(AiVisualTimeoutSeconds, 10, 600);
        AiVisualMaxPerRun = Math.Clamp(AiVisualMaxPerRun, 1, 500);
        AiMaxImageEdge = Math.Clamp(AiMaxImageEdge, 256, 4096);
        AiAutoFixMaxAttempts = Math.Clamp(AiAutoFixMaxAttempts, 1, 3);

        // 0 is kept, because it means "work it out from this machine"; anything else is the
        // operator's explicit ceiling, up to the 16 that no estate has yet been shown to beat.
        ConversionMaxParallel = ConversionMaxParallel <= 0 ? 0 : Math.Clamp(ConversionMaxParallel, 1, 16);
        ConversionPerReportBudgetMb = Math.Clamp(ConversionPerReportBudgetMb, 256, 8192);
        ConversionTimeoutSeconds = Math.Clamp(ConversionTimeoutSeconds, 60, 3600);
        ConversionDesignerMode = NormalizeDesignerMode(ConversionDesignerMode);
        ConversionDesignerSeconds = Math.Clamp(ConversionDesignerSeconds, 15, 600);
        ConversionComparePreview = NormalizeComparePreview(ConversionComparePreview);
        ConversionPreviewPages = Math.Clamp(ConversionPreviewPages, 1, 20);
        ConversionDesignImageMatch = Math.Clamp(ConversionDesignImageMatch, 0.50m, 1.00m);
        ConversionPreviewMatch = Math.Clamp(ConversionPreviewMatch, 0.10m, 1.00m);
        ConversionPreviewRadius = Math.Clamp(ConversionPreviewRadius, 0, 12);
        ConversionAcceptRate = Math.Clamp(ConversionAcceptRate, 50, 100);
        ConversionDesignTarget = Math.Clamp(ConversionDesignTarget, 50, 100);
        ConversionExpressionLoops = Math.Clamp(ConversionExpressionLoops, 0, 10);
        // 0 means "no limit", which is what it meant before the budget existed.
        ConversionExpressionBisectBudget = ConversionExpressionBisectBudget <= 0 ? 0 : Math.Clamp(ConversionExpressionBisectBudget, 4, 200);
        ConversionMarkerStyle = NormalizeMarkerStyle(ConversionMarkerStyle);
        ConversionEvidence = NormalizeEvidence(ConversionEvidence);
        ConversionAiModel = string.IsNullOrWhiteSpace(ConversionAiModel) ? "claude-opus-5-5" : ConversionAiModel.Trim();
        // 0 used to mean "no limit". It now means "use the default", so an existing settings file
        // carrying the old sentinel gets a bounded loop instead of the unbounded one.
        ConversionAiAttempts = ConversionAiAttempts <= 0 ? 3 : Math.Clamp(ConversionAiAttempts, 1, 10);
        ConversionAiBudgetSeconds = Math.Clamp(ConversionAiBudgetSeconds, 60, 3600);
        ConversionAiStall = Math.Clamp(ConversionAiStall, 1, 10);
        ConversionDataFolders = string.IsNullOrWhiteSpace(ConversionDataFolders) ? null : ConversionDataFolders.Trim();

        if (ValidationRenderDpi is not (96 or 150))
            ValidationRenderDpi = 96;

        if (UploadRetryBackoffSeconds == null || UploadRetryBackoffSeconds.Length == 0)
            UploadRetryBackoffSeconds = [2, 8, 30];

        UploadConflictPolicy = NormalizeConflictPolicy(UploadConflictPolicy);

        var listen = string.IsNullOrWhiteSpace(UrlShimListenPath) ? "/ReportServer" : UrlShimListenPath.Trim();
        if (!listen.StartsWith('/')) listen = "/" + listen;
        listen = listen.TrimEnd('/');
        if (string.IsNullOrEmpty(listen) ||
            listen.Equals("/api", StringComparison.OrdinalIgnoreCase) ||
            listen.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
            listen.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "UrlShim.ListenPath cannot be '/', '/api', or '/health'.");
        }

        UrlShimListenPath = listen;
        return (true, null);
    }

    public static string NormalizeConflictPolicy(string? policy)
    {
        return policy?.Trim().ToLowerInvariant() switch
        {
            "overwrite" => "Overwrite",
            "rename" => "Rename",
            _ => "Skip"
        };
    }

    public static string NormalizeDesignerMode(string? mode)
    {
        // "online" is deliberately excluded so RDL definitions are never uploaded to external demo hosts.
        return mode?.Trim().ToLowerInvariant() switch
        {
            "host" => "host",
            "desktop" => "desktop",
            "none" => "none",
            _ => "auto"
        };
    }

    public static string NormalizeComparePreview(string? mode)
    {
        return mode?.Trim().ToLowerInvariant() switch
        {
            "true" or "always" => "true",
            "false" or "never" => "false",
            _ => "auto"
        };
    }

    /// <summary>
    /// Keeps the provider id to the four this build has clients for. An unrecognised value falls
    /// back to the default rather than failing startup, since the id is also typed into
    /// appsettings.json by hand.
    /// </summary>
    public static string NormalizeAiProvider(string? provider)
    {
        return provider?.Trim().ToLowerInvariant() switch
        {
            "openai" => "openai",
            "gemini" or "google" => "gemini",
            "azure-openai" or "azure" or "azureopenai" => "azure-openai",
            _ => "anthropic"
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Anything unrecognised falls back to "full", so a typo never silently drops evidence.</summary>
    public static string NormalizeEvidence(string? evidence)
    {
        return evidence?.Trim().ToLowerInvariant() switch
        {
            "essential" => "essential",
            "none" => "none",
            _ => "full"
        };
    }

    public static string NormalizeMarkerStyle(string? style)
    {
        return style?.Trim().ToLowerInvariant() switch
        {
            "annotation" => "Annotation",
            "none" => "None",
            _ => "Visible"
        };
    }
}
