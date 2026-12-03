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
        public int DesignerSeconds { get; set; } = 90;
        public string ComparePreview { get; set; } = "auto";
        public int PreviewPages { get; set; } = 2;
        public double DesignImageMatch { get; set; } = 0.96;
        public double PreviewMatch { get; set; } = 0.75;
        public int PreviewRadius { get; set; } = 4;
        public double AcceptRate { get; set; } = 95;
        public double DesignTarget { get; set; } = 98;
        public int ExpressionLoops { get; set; } = 5;
        public string MarkerStyle { get; set; } = "Visible";
        public bool RepairExpressions { get; set; } = true;
        public List<string> DataFolders { get; set; } = new List<string>();
        public bool AiEnabled { get; set; }
        public string AiModel { get; set; } = "claude-opus-5-5";
        public int AiAttempts { get; set; }
        public int AiStall { get; set; } = 3;
        public bool AiImages { get; set; } = true;
    }
}
