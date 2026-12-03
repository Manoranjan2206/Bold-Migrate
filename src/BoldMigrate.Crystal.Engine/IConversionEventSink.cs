using BoldReports.Convertor.CrystalReportToSSRS.Model;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Structured telemetry sink for worker mode so conversion phases, logs, findings, and artifacts
    /// can be streamed as protocol events without polling stdout text.
    /// </summary>
    public interface IConversionEventSink
    {
        void OnProgress(string phase, int percent, string detail = null);
        void OnPhase(string phase, string detail = null);
        void OnLog(string level, string code, string message);
        void OnFinding(string path, string construct, MapStatus status, string detail, string articleUrl, string sourceExcerpt);
        void OnArtifact(string kind, string relativePath, long sizeBytes);
    }
}
