using BoldMigrate.Workers.Protocol;

namespace BoldMigrate.Workers.Office;

/// <summary>
/// Conversion-scoped sink handed to an Office converter. Collects fidelity findings and
/// generated outputs while streaming progress events back to the host.
/// </summary>
internal sealed class OfficeWorkerContext
{
    private readonly Action<OfficeWorkerEvent> _emit;

    public OfficeWorkerContext(Action<OfficeWorkerEvent> emit) => _emit = emit;

    /// <summary>Fidelity ledger entries recorded while walking the source document.</summary>
    public List<OfficeWorkerFindingDto> Findings { get; } = new();

    /// <summary>Relative paths (under the request's OutputRoot) of generated .rdl files.</summary>
    public List<string> Outputs { get; } = new();

    public void Phase(string phase, string? detail = null, int? percent = null) =>
        _emit(new OfficeWorkerEvent
        {
            Type = "phase",
            Phase = phase,
            Detail = OfficeSecretRedactor.RedactSecrets(detail),
            Percent = percent
        });

    public void Log(string level, string message) =>
        _emit(new OfficeWorkerEvent
        {
            Type = "log",
            Level = level,
            Message = OfficeSecretRedactor.RedactSecrets(message)
        });

    public void AddFinding(
        string construct,
        string status,
        string? path = null,
        string? detail = null,
        string? articleUrl = null,
        string? sourceExcerpt = null)
    {
        var finding = new OfficeWorkerFindingDto
        {
            Construct = construct,
            Status = status,
            Path = path,
            Detail = OfficeSecretRedactor.RedactSecrets(detail),
            ArticleUrl = articleUrl,
            SourceExcerpt = OfficeSecretRedactor.RedactSecrets(sourceExcerpt)
        };

        Findings.Add(finding);
        _emit(new OfficeWorkerEvent { Type = "finding", Finding = finding });
    }

    public void AddOutput(string relativePath)
    {
        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            Outputs.Add(relativePath.Replace('\\', '/').TrimStart('/'));
        }
    }
}
