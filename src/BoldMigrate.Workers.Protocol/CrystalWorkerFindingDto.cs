namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// One construct-level fidelity finding reported by the conversion worker.
    /// </summary>
    public sealed class CrystalWorkerFindingDto
    {
        public string Path { get; set; } = string.Empty;
        public string Construct { get; set; } = string.Empty;
        public string Status { get; set; } = "Unmapped";
        public string? Detail { get; set; }
        public string? ArticleUrl { get; set; }
        public string? SourceExcerpt { get; set; }
    }
}
