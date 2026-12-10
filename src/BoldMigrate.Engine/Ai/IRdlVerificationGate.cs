using BoldMigrate.Core.Models;

namespace BoldMigrate.Engine.Ai;

/// <summary>A report parameter discovered in RDL that lacks a default value and requires operator input to execute.</summary>
public sealed record RdlParameterPrompt(
    string Name,
    string Prompt,
    string DataType,
    bool MultiValue,
    bool AllowBlank,
    bool Nullable);

/// <summary>
/// Deterministic Bold Reports verification result for an AI-edited candidate RDL.
/// Runs local DOM deserialization and (when available) actual ReportWriter execution/rendering
/// without touching the destination server or exposing database credentials.
/// </summary>
public sealed record RdlVerificationResult(
    bool DomValid,
    bool RenderVerified,
    bool ExecutedWithLiveData,
    decimal? VisualSimilarity,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<RdlParameterPrompt> MissingParameters)
{
    public bool Passed => DomValid && Errors.Count == 0 && MissingParameters.Count == 0;
}

/// <summary>
/// Verifies an AI-generated candidate RDL against Bold Reports DOM and local report execution.
/// Implemented in <c>BoldMigrate.Api</c> using <c>BoldReports.RDL.DOM</c> and <c>StagedReportServer</c>.
/// </summary>
public interface IRdlVerificationGate
{
    IReadOnlyList<RdlParameterPrompt> InspectMissingParameters(
        byte[] rdlBytes,
        IReadOnlyDictionary<string, string>? suppliedParameters);

    Task<RdlVerificationResult> VerifyAsync(
        MigrationRun run,
        CatalogItem report,
        byte[] candidateRdl,
        IReadOnlyDictionary<string, string>? parameters,
        bool executeReport,
        CancellationToken ct);

    /// <summary>
    /// Renders a staged or candidate RDL locally using deterministic synthetic sample data
    /// (zero real DB rows / PII) and returns PNG bytes for Single-Image AI Layout Audit.
    /// </summary>
    Task<(bool Success, byte[]? PngBytes, string? Error)> RenderSampleLayoutPngAsync(
        MigrationRun run,
        CatalogItem report,
        byte[]? rdlOverride,
        CancellationToken ct);
}
