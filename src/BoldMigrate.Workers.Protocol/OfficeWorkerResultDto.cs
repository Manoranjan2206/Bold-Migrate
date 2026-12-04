using System.Collections.Generic;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Final Office conversion summary emitted by the worker on completion.
    /// Outcome values: "Converted" | "ConvertedWithGaps" | "Blocked" | "Failed".
    /// Verdict values: "CONVERTED 100%" | "ACCEPTED" | "NEEDS REVIEW" | "FAILED".
    /// </summary>
    public sealed class OfficeWorkerResultDto
    {
        public string Outcome { get; set; } = "Failed";

        public string Verdict { get; set; } = "FAILED";

        /// <summary>Share of inspected source constructs that mapped or approximated cleanly (0-100).</summary>
        public double? ConversionRate { get; set; }

        /// <summary>Share of inspected source constructs that mapped exactly (0-100).</summary>
        public double? MappingRate { get; set; }

        public string? Summary { get; set; }

        /// <summary>Relative paths (under OutputRoot) of generated .rdl files.</summary>
        public List<string> Outputs { get; set; } = new List<string>();

        public List<string> Reasons { get; set; } = new List<string>();

        public string? BlockReasonCode { get; set; }

        public long DurationMs { get; set; }
    }
}
