using System.Collections.Generic;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Machine-readable readiness report produced before starting a Crystal Reports migration run.
    /// </summary>
    public sealed class CrystalPreflightReport
    {
        public bool Ready { get; set; }
        public bool IsWindows { get; set; }
        public bool CrystalRuntimeInstalled { get; set; }
        public string? CrystalRuntimeBitness { get; set; }
        public bool Crpe32Loadable { get; set; }
        public bool BoldLicenseConfigured { get; set; }
        public string? BoldLicenseSource { get; set; }
        public bool BoldLicenseValid { get; set; }
        public bool LocalDbInstalled { get; set; }
        public bool BrowserInstalled { get; set; }
        public string? BrowserPath { get; set; }
        public bool WorkerAvailable { get; set; }
        public bool DesignerHostAvailable { get; set; }
        public bool AiAssistantAvailable { get; set; }
        public bool AiKeyConfigured { get; set; }
        public List<CrystalPreflightProbe> Probes { get; set; } = new List<CrystalPreflightProbe>();
    }

    /// <summary>
    /// Individual probe result in a Crystal preflight check.
    /// Status values: "Pass" | "Warn" | "Fail".
    /// </summary>
    public sealed class CrystalPreflightProbe
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Status { get; set; } = "Pass";
        public string? Detail { get; set; }
        public string? Remedy { get; set; }
        public string? ArticleUrl { get; set; }
    }
}
