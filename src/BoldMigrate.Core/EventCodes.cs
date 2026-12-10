namespace BoldMigrate.Core;

/// <summary>
/// Record describing an event code from the system logging specification.
/// </summary>
public record EventDefinition(string Code, string Level, string Description);

/// <summary>
/// Public contract event codes used across logging and telemetry per the Bold Reports Migrate specification.
/// A code MUST NOT change meaning between releases. A code that becomes obsolete is retired, not reused.
/// </summary>
public static class EventCodes
{
    // Run Lifecycle
    public const string RunStart = "RUN-START";
    public const string RunResume = "RUN-RESUME";
    public const string RunStep = "RUN-STEP";
    public const string RunAbandon = "RUN-ABANDON";
    public const string RunComplete = "RUN-COMPLETE";

    // Connection & Discovery
    public const string ConnProbe = "CONN-PROBE";
    public const string ConnOk = "CONN-OK";
    public const string ConnFail = "CONN-FAIL";
    public const string ConnFallback = "CONN-FALLBACK";
    public const string DiscStart = "DISC-START";
    public const string DiscComplete = "DISC-COMPLETE";
    public const string DiscItem = "DISC-ITEM";
    public const string DiscDownload = "DISC-DOWNLOAD";
    public const string DiscSkip = "DISC-SKIP";
    public const string DiscThrottle = "DISC-THROTTLE";

    // Transform
    public const string XfrmStart = "XFRM-START";
    public const string XfrmComplete = "XFRM-COMPLETE";
    public const string XfrmRule = "XFRM-RULE";
    public const string XfrmAttempt = "XFRM-ATTEMPT";
    public const string XfrmGiveup = "XFRM-GIVEUP";
    public const string XfrmBlock = "XFRM-BLOCK";
    public const string XfrmRulesLoad = "XFRM-RULES-LOAD";
    public const string XfrmRulesStale = "XFRM-RULES-STALE";

    // Upload
    public const string UpldStage = "UPLD-STAGE";
    public const string UpldItem = "UPLD-ITEM";
    public const string UpldRetry = "UPLD-RETRY";
    public const string UpldFail = "UPLD-FAIL";
    public const string UpldDuplicate = "UPLD-DUPLICATE";
    public const string UpldPause = "UPLD-PAUSE";
    public const string UpldResume = "UPLD-RESUME";

    // Validation
    public const string ValdCalibrate = "VALD-CALIBRATE";
    public const string ValdFontGap = "VALD-FONT-GAP";
    public const string ValdRender = "VALD-RENDER";
    public const string ValdResult = "VALD-RESULT";
    public const string ValdPageCount = "VALD-PAGECOUNT";
    public const string ValdFail = "VALD-FAIL";
    public const string ValdApprove = "VALD-APPROVE";
    public const string ValdFlag = "VALD-FLAG";

    // Permissions
    public const string PermRead = "PERM-READ";
    public const string PermUnmatched = "PERM-UNMATCHED";
    public const string PermApply = "PERM-APPLY";

    // Cutover
    public const string CutDelta = "CUT-DELTA";
    public const string CutGateWaive = "CUT-GATE-WAIVE";
    public const string CutReport = "CUT-REPORT";
    public const string ShimEnable = "SHIM-ENABLE";
    public const string ShimHit = "SHIM-HIT";
    public const string ShimMiss = "SHIM-MISS";

    // Security
    public const string SecRedact = "SEC-REDACT";
    public const string SecCredClear = "SEC-CRED-CLEAR";

    // Conversion & Fidelity
    public const string ConvStart = "CONV-START";
    public const string ConvDone = "CONV-DONE";
    public const string ConvPassthrough = "CONV-PASSTHROUGH";
    public const string ConvGaps = "CONV-GAPS";
    public const string ConvFail = "CONV-FAIL";
    public const string ConvTimeout = "CONV-TIMEOUT";
    public const string ConvPreflight = "CONV-PREFLIGHT";
    public const string ConvAiAttempt = "CONV-AI-ATTEMPT";
    public const string ConvAiRestructure = "CONV-AI-RESTRUCTURE";
    public const string ConvAiRestructureFail = "CONV-AI-RESTRUCTURE-FAIL";
    public const string ConvAiRestructureAccept = "CONV-AI-RESTRUCTURE-ACCEPT";
    public const string ConvAiRestructureRevert = "CONV-AI-RESTRUCTURE-REVERT";
    public const string ConvAiAutoFix = "CONV-AI-AUTOFIX";
    public const string ConvAiEscalated = "CONV-AI-ESCALATED";
    public const string FidRecorded = "FID-RECORDED";

    // Operational Stage Diagnostics & Errors
    public const string DiscPartial = "DISC-PARTIAL";
    public const string DiscError = "DISC-ERROR";
    public const string XfrmError = "XFRM-ERROR";
    public const string UpldPaused = "UPLD-PAUSED";
    public const string UpldGateSkip = "UPLD-GATE-SKIP";
    public const string UpldError = "UPLD-ERROR";
    public const string ValdStart = "VALD-START";
    public const string ValdNoStagedFile = "VALD-NO-STAGED-FILE";
    public const string ValdNoSourceRender = "VALD-NO-SOURCE-RENDER";
    public const string ValdNoDestRender = "VALD-NO-DEST-RENDER";
    public const string ValdStagedRenderErr = "VALD-STAGED-RENDER-ERR";
    public const string ValdError = "VALD-ERROR";
    public const string ValdAiStart = "VALD-AI-START";
    public const string ValdAiVerdict = "VALD-AI-VERDICT";
    public const string ValdAiFail = "VALD-AI-FAIL";
    public const string ValdAiLayoutAudit = "VALD-AI-LAYOUT-AUDIT";
    public const string CutDeltaEdit = "CUT-DELTA-EDIT";
    public const string RetryError = "RETRY-ERROR";

    private static readonly Dictionary<string, EventDefinition> Definitions = new(StringComparer.OrdinalIgnoreCase)
    {
        [RunStart] = new(RunStart, "Information", "A migration run is created"),
        [RunResume] = new(RunResume, "Information", "The orchestrator resumes a run after a restart"),
        [RunStep] = new(RunStep, "Information", "The run moves to a new step"),
        [RunAbandon] = new(RunAbandon, "Warning", "A user abandons a run"),
        [RunComplete] = new(RunComplete, "Information", "Cutover is confirmed"),
        [ConnProbe] = new(ConnProbe, "Information", "API detection runs, with the result"),
        [ConnOk] = new(ConnOk, "Information", "A connection test passes"),
        [ConnFail] = new(ConnFail, "Error", "A connection test fails, with the error code from the catalogue"),
        [ConnFallback] = new(ConnFallback, "Warning", "REST detection fails and SOAP is used"),
        [DiscStart] = new(DiscStart, "Information", "Discovery started"),
        [DiscComplete] = new(DiscComplete, "Information", "Discovery completed"),
        [DiscItem] = new(DiscItem, "Debug", "One item enumerated"),
        [DiscDownload] = new(DiscDownload, "Debug", "One definition staged, with size and hash"),
        [DiscSkip] = new(DiscSkip, "Warning", "An item could not be retrieved after three attempts"),
        [DiscThrottle] = new(DiscThrottle, "Warning", "The source server returned 429 or 503 and parallelism was reduced"),
        [XfrmStart] = new(XfrmStart, "Information", "Analysis started"),
        [XfrmComplete] = new(XfrmComplete, "Information", "Analysis completed, with bucket counts"),
        [XfrmRule] = new(XfrmRule, "Debug", "A rewrite rule fired, with before and after"),
        [XfrmAttempt] = new(XfrmAttempt, "Information", "An auto-fix attempt began, with the attempt number"),
        [XfrmGiveup] = new(XfrmGiveup, "Warning", "Auto-fix exhausted its attempts, with the final error"),
        [XfrmBlock] = new(XfrmBlock, "Warning", "A report was classified as blocked, with the rule code"),
        [XfrmRulesLoad] = new(XfrmRulesLoad, "Information", "The compatibility rules file loaded, with its version"),
        [XfrmRulesStale] = new(XfrmRulesStale, "Warning", "The rules file could not be refreshed and the cached copy is in use"),
        [UpldStage] = new(UpldStage, "Information", "An upload stage began or finished, with counts"),
        [UpldItem] = new(UpldItem, "Debug", "One item uploaded, with the destination identifier"),
        [UpldRetry] = new(UpldRetry, "Warning", "An upload attempt failed and will be retried, with the status code"),
        [UpldFail] = new(UpldFail, "Error", "An item failed after its final attempt"),
        [UpldDuplicate] = new(UpldDuplicate, "Information", "An idempotency key matched and the item was skipped"),
        [UpldPause] = new(UpldPause, "Information", "The user paused"),
        [UpldResume] = new(UpldResume, "Information", "The user resumed"),
        [ValdCalibrate] = new(ValdCalibrate, "Information", "The font calibration pass ran, with its baseline score"),
        [ValdFontGap] = new(ValdFontGap, "Warning", "Calibration fell below 99 percent, naming the unresolved fonts"),
        [ValdRender] = new(ValdRender, "Debug", "A render completed on one server, with format and duration"),
        [ValdResult] = new(ValdResult, "Information", "A comparison completed, with both scores"),
        [ValdPageCount] = new(ValdPageCount, "Warning", "Page counts differed and visual comparison was abandoned"),
        [ValdFail] = new(ValdFail, "Error", "Rendering raised an error on either server"),
        [ValdApprove] = new(ValdApprove, "Information", "A person approved a report"),
        [ValdFlag] = new(ValdFlag, "Information", "A person flagged a report"),
        [PermRead] = new(PermRead, "Information", "Role assignments were read, with counts"),
        [PermUnmatched] = new(PermUnmatched, "Warning", "A principal could not be resolved"),
        [PermApply] = new(PermApply, "Information", "Mappings were applied"),
        [CutDelta] = new(CutDelta, "Information", "A delta sync ran, with items checked and changed"),
        [CutGateWaive] = new(CutGateWaive, "Warning", "A gate was waived, with the reason and the user"),
        [CutReport] = new(CutReport, "Information", "The migration report was generated"),
        [ShimEnable] = new(ShimEnable, "Information", "The URL shim was switched on, with the mapping count"),
        [ShimHit] = new(ShimHit, "Debug", "A request resolved, with source path and destination"),
        [ShimMiss] = new(ShimMiss, "Warning", "A request did not resolve, with the path requested"),
        [SecRedact] = new(SecRedact, "Debug", "A value was redacted before writing"),
        [SecCredClear] = new(SecCredClear, "Information", "Credentials were cleared from memory at run close"),

        // Conversion & Fidelity
        [ConvStart] = new(ConvStart, "Information", "Conversion started for a source report"),
        [ConvDone] = new(ConvDone, "Information", "Conversion completed cleanly"),
        [ConvPassthrough] = new(ConvPassthrough, "Information", "Source RDL definition passed through conversion unchanged"),
        [ConvGaps] = new(ConvGaps, "Warning", "Conversion completed with fidelity gaps recorded in the ledger"),
        [ConvFail] = new(ConvFail, "Error", "Conversion failed or worker exited unexpectedly"),
        [ConvTimeout] = new(ConvTimeout, "Error", "Conversion worker exceeded the configured timeout"),
        [ConvPreflight] = new(ConvPreflight, "Information", "Crystal Reports conversion preflight check executed"),
        [ConvAiAttempt] = new(ConvAiAttempt, "Information", "An AI-assisted conversion repair attempt executed"),
        [ConvAiRestructure] = new(ConvAiRestructure, "Information", "An on-demand AI RDL repair plan ran for a report"),
        [ConvAiRestructureFail] = new(ConvAiRestructureFail, "Warning", "An AI RDL repair attempt could not be applied"),
        [ConvAiRestructureAccept] = new(ConvAiRestructureAccept, "Information", "An operator accepted a verified AI RDL repair candidate"),
        [ConvAiRestructureRevert] = new(ConvAiRestructureRevert, "Information", "An operator reverted an AI RDL repair back to the prior definition"),
        [ConvAiAutoFix] = new(ConvAiAutoFix, "Information", "An opt-in AI Auto-Fix and Verify pass executed for a report"),
        [ConvAiEscalated] = new(ConvAiEscalated, "Warning", "A report failed all AI repair attempts and prepared a Support escalation bundle"),
        [FidRecorded] = new(FidRecorded, "Information", "Fidelity ledger findings were recorded for a converted report"),

        // Operational Stage Diagnostics & Errors
        [DiscPartial] = new(DiscPartial, "Warning", "Discovery completed with unreadable or skipped items"),
        [DiscError] = new(DiscError, "Error", "Background discovery failed with an unhandled error"),
        [XfrmError] = new(XfrmError, "Error", "Background compatibility check failed with an unhandled error"),
        [UpldPaused] = new(UpldPaused, "Warning", "Upload paused before all eligible items finished"),
        [UpldGateSkip] = new(UpldGateSkip, "Information", "Report upload skipped because it has not passed validation or approval"),
        [UpldError] = new(UpldError, "Error", "Background upload failed with an unhandled error"),
        [ValdStart] = new(ValdStart, "Information", "Validation pass started on staged and source reports"),
        [ValdNoStagedFile] = new(ValdNoStagedFile, "Warning", "Staged report definition was missing during validation"),
        [ValdNoSourceRender] = new(ValdNoSourceRender, "Warning", "Source server could not render the report for comparison"),
        [ValdNoDestRender] = new(ValdNoDestRender, "Warning", "Destination server could not render the report for comparison"),
        [ValdStagedRenderErr] = new(ValdStagedRenderErr, "Warning", "Local staged preview render failed during validation"),
        [ValdError] = new(ValdError, "Error", "Background validation failed with an unhandled error"),
        [ValdAiStart] = new(ValdAiStart, "Information", "An on-demand AI visual review was requested for one report"),
        [ValdAiVerdict] = new(ValdAiVerdict, "Information", "An AI visual review returned a verdict, with provider, model and token counts"),
        [ValdAiFail] = new(ValdAiFail, "Warning", "An AI visual review failed; the report's own validation result is unchanged"),
        [ValdAiLayoutAudit] = new(ValdAiLayoutAudit, "Information", "An AI single-image layout audit ran against synthetic sample data"),
        [CutDeltaEdit] = new(CutDeltaEdit, "Warning", "Delta sync preserved an unsynced local designer edit"),
        [RetryError] = new(RetryError, "Error", "Background retry of failed items encountered an unhandled error")
    };

    /// <summary>
    /// Gets the EventDefinition for the specified event code.
    /// </summary>
    public static EventDefinition? GetDefinition(string code) =>
        Definitions.TryGetValue(code, out var def) ? def : null;
}
