using System.Collections.Generic;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Conversion options forwarded from host settings to the out-of-process Crystal worker.
    /// Secrets (license keys, API keys, DB logons) are never placed here; they travel via ephemeral environment variables.
    /// </summary>
    public sealed class CrystalWorkerOptions
    {
        public bool KeepEvidence { get; set; } = true;
        public string DesignerMode { get; set; } = "auto";

        /// <summary>
        /// How much proof to produce: "full", "essential" or "none". The cheaper tiers skip the
        /// external proving tools, which is where most of a report's wall-clock time goes. What a
        /// tier drops is reported as absent, never as a zero score.
        /// </summary>
        public string Evidence { get; set; } = "full";
        public int DesignerSeconds { get; set; } = 90;
        public string ComparePreview { get; set; } = "auto";
        public int PreviewPages { get; set; } = 2;
        public double DesignImageMatch { get; set; } = 0.96;
        public double PreviewMatch { get; set; } = 0.75;
        public int PreviewRadius { get; set; } = 4;
        public double AcceptRate { get; set; } = 95;
        public double DesignTarget { get; set; } = 98;
        public int ExpressionLoops { get; set; } = 5;

        /// <summary>
        /// BoldRender.exe launches one report's expression bisection may spend. Each is a cold WPF start,
        /// and the bisector used to be the single largest hidden cost of a slow report. 0 means no limit.
        /// </summary>
        public int ExpressionBisectBudget { get; set; } = 20;
        public string MarkerStyle { get; set; } = "Visible";
        public bool RepairExpressions { get; set; } = true;
        public List<string> DataFolders { get; set; } = new List<string>();
        public bool AiEnabled { get; set; }
        public string AiProvider { get; set; } = "anthropic";
        public string AiModel { get; set; } = "claude-opus-5-5";
        public string? AiEndpoint { get; set; }
        public string? AiDeployment { get; set; }
        public int AiAttempts { get; set; }
        public int AiStall { get; set; } = 3;

        /// <summary>
        /// Wall-clock ceiling, in seconds, on the whole AI repair loop for one report. The loop
        /// stops cleanly between attempts when it is spent and keeps its best result, rather than
        /// being killed mid-attempt by the host's worker timeout.
        /// </summary>
        public int AiBudgetSeconds { get; set; } = 900;
        public bool AiImages { get; set; } = false;
    }
}
