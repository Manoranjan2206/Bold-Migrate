namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Worker-to-host newline-delimited JSON event emitted on the Office worker's stdout.
    /// Type values: "phase" | "log" | "finding" | "result" | "error".
    /// </summary>
    public sealed class OfficeWorkerEvent
    {
        public string Type { get; set; } = string.Empty;

        public string? Phase { get; set; }

        public int? Percent { get; set; }

        public string? Detail { get; set; }

        public string? Level { get; set; }

        public string? Code { get; set; }

        public string? Message { get; set; }

        public OfficeWorkerFindingDto? Finding { get; set; }

        public OfficeWorkerResultDto? Result { get; set; }
    }
}
