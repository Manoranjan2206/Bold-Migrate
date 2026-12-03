namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Metadata for an evidence or output artifact produced by the conversion worker.
    /// </summary>
    public sealed class CrystalWorkerArtifactDto
    {
        public string Kind { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
    }
}
