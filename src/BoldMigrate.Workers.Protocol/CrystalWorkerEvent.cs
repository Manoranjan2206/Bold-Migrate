namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Worker-to-host newline-delimited JSON event emitted on worker stdout.
    /// Type values: "progress" | "phase" | "finding" | "log" | "artifact" | "result" | "error".
    /// </summary>
    public sealed class CrystalWorkerEvent
    {
        public string Type { get; set; } = string.Empty;
        public string? Phase { get; set; }
        public int? Percent { get; set; }
        public string? Detail { get; set; }
        public string? Level { get; set; }
        public string? Code { get; set; }
        public string? Message { get; set; }
        public CrystalWorkerFindingDto? Finding { get; set; }
        public CrystalWorkerArtifactDto? Artifact { get; set; }
        public CrystalWorkerResultDto? Result { get; set; }

        /// <summary>
        /// Milliseconds from the start of this worker's convert request to the moment the event was emitted.
        /// Lets the host build a timeline from the event stream alone, without parsing the evidence folder.
        /// </summary>
        public long? ElapsedMs { get; set; }

        /// <summary>
        /// On a "phase" event, the milliseconds the preceding phase took. Null on every other event type.
        /// </summary>
        public long? PhaseMs { get; set; }
    }
}
