using System.Collections.Generic;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Final conversion summary emitted by the worker on completion.
    /// Outcome values: "Converted" | "ConvertedWithGaps" | "Blocked" | "Failed".
    /// Verdict values: "CONVERTED 100%" | "ACCEPTED" | "NEEDS REVIEW" | "FAILED".
    /// </summary>
    public sealed class CrystalWorkerResultDto
    {
        public string Outcome { get; set; } = "Failed";
        public string Verdict { get; set; } = "FAILED";
        public double? ConversionRate { get; set; }
        public double? MappingRate { get; set; }
        public double? ExpressionRate { get; set; }
        public double? DesignRate { get; set; }
        public double? PreviewRate { get; set; }
        public string? Summary { get; set; }
        public List<string> Outputs { get; set; } = new List<string>();
        public List<string> Reasons { get; set; } = new List<string>();
        public string? BlockReasonCode { get; set; }
        public long DurationMs { get; set; }
    }
}
