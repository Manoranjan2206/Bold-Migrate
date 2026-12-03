using System;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Host-to-worker request serialized as a single JSON line on worker stdin.
    /// Properties use PascalCase and map cleanly under camelCase JSON policies.
    /// </summary>
    public sealed class CrystalWorkerRequest
    {
        public const int CurrentProtocolVersion = 1;

        public int Protocol { get; set; } = CurrentProtocolVersion;
        public string Command { get; set; } = "convert";
        public Guid RunId { get; set; }
        public Guid CatalogItemId { get; set; }
        public Guid CorrelationId { get; set; }
        public string InputPath { get; set; } = string.Empty;
        public string WorkRoot { get; set; } = string.Empty;
        public string OutputRoot { get; set; } = string.Empty;
        public string? RelativePath { get; set; }
        public int TimeoutSeconds { get; set; } = 600;
        public CrystalWorkerOptions Options { get; set; } = new CrystalWorkerOptions();
    }
}
