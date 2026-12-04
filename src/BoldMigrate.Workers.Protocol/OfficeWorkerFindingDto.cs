namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// One fidelity ledger entry describing how a source Office construct was carried into RDL.
    /// Status values mirror <c>BoldMigrate.Core.Enums.MapStatus</c>:
    /// "Mapped" | "Approximated" | "NoEquivalent" | "Unmapped" | "NotApplicable".
    /// </summary>
    public sealed class OfficeWorkerFindingDto
    {
        /// <summary>Location inside the source document, e.g. "Slide 3" or "Section 1 / Table 2".</summary>
        public string? Path { get; set; }

        /// <summary>Source construct name, e.g. "Chart", "SmartArt", "Footnote".</summary>
        public string Construct { get; set; } = string.Empty;

        public string Status { get; set; } = "Mapped";

        public string? Detail { get; set; }

        public string? ArticleUrl { get; set; }

        public string? SourceExcerpt { get; set; }
    }
}
