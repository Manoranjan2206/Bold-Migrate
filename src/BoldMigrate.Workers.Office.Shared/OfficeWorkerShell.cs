using System.Diagnostics;
using BoldMigrate.Workers.Protocol;

namespace BoldMigrate.Workers.Office;

/// <summary>
/// Shared execution shell for the Word and PowerPoint RDL converter plugins.
/// Validates requests, drives fidelity inspection and conversion, computes rate/verdict metrics,
/// and streams <see cref="OfficeWorkerEvent"/> notifications without mutating process-wide console streams.
/// </summary>
internal static class OfficeWorkerShell
{
    internal static OfficeWorkerResultDto Execute(
        OfficeWorkerRequest request,
        string workerName,
        string[] supportedExtensions,
        Action<OfficeWorkerRequest, OfficeWorkerContext> convert,
        Action<OfficeWorkerEvent>? onEvent = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(convert);

        var sw = Stopwatch.StartNew();

        void Emit(OfficeWorkerEvent ev) => onEvent?.Invoke(ev);

        if (string.Equals(request.Command, "probe", StringComparison.OrdinalIgnoreCase))
        {
            var probeResult = new OfficeWorkerResultDto
            {
                Outcome = "Converted",
                Verdict = "ACCEPTED",
                Summary = $"{workerName} is available. Supported source formats: {string.Join(", ", supportedExtensions)}.",
                DurationMs = sw.ElapsedMilliseconds
            };
            Emit(new OfficeWorkerEvent { Type = "result", Result = probeResult });
            return probeResult;
        }

        var validationError = ValidateRequest(request, supportedExtensions);
        if (validationError != null)
        {
            return EmitFailure(Emit, OfficeErrorCodes.UnreadableSource, validationError, sw);
        }

        var context = new OfficeWorkerContext(Emit);

        try
        {
            Directory.CreateDirectory(request.OutputRoot);
            context.Phase("Reading source document", Path.GetFileName(request.InputPath), 10);
            convert(request, context);
        }
        catch (Exception ex)
        {
            return EmitFailure(
                Emit,
                OfficeErrorCodes.WorkerFault,
                $"{workerName} failed: " + OfficeSecretRedactor.RedactSecrets(ex.Message),
                sw,
                context);
        }

        var confirmedOutputs = context.Outputs
            .Where(rel => File.Exists(Path.Combine(request.OutputRoot, rel.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();

        if (confirmedOutputs.Count == 0)
        {
            return EmitFailure(
                Emit,
                OfficeErrorCodes.NoOutput,
                "The converter did not produce an RDL definition for this document.",
                sw,
                context);
        }

        var result = BuildResult(context, confirmedOutputs, sw);
        Emit(new OfficeWorkerEvent { Type = "result", Result = result });
        return result;
    }

    private static string? ValidateRequest(OfficeWorkerRequest request, string[] supportedExtensions)
    {
        if (string.IsNullOrWhiteSpace(request.InputPath) || !File.Exists(request.InputPath))
        {
            return "Source document was not found on disk.";
        }

        var ext = Path.GetExtension(request.InputPath);
        if (!supportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return $"'{ext}' is not a source format this converter handles ({string.Join(", ", supportedExtensions)}).";
        }

        if (string.IsNullOrWhiteSpace(request.OutputRoot) || !Path.IsPathRooted(request.OutputRoot))
        {
            return "OutputRoot must be an absolute directory path.";
        }

        var outputName = request.OutputFileName;
        if (string.IsNullOrWhiteSpace(outputName)
            || outputName.IndexOfAny(new[] { '/', '\\' }) >= 0
            || outputName.Contains("..", StringComparison.Ordinal)
            || !outputName.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
        {
            return "OutputFileName must be a bare RDL file name with no directory component.";
        }

        return null;
    }

    private static OfficeWorkerResultDto BuildResult(
        OfficeWorkerContext context,
        List<string> outputs,
        Stopwatch sw)
    {
        var inspected = context.Findings.Count(f =>
            !string.Equals(f.Status, OfficeMapStatus.NotApplicable, StringComparison.OrdinalIgnoreCase));
        var mapped = context.Findings.Count(f =>
            string.Equals(f.Status, OfficeMapStatus.Mapped, StringComparison.OrdinalIgnoreCase));
        var approximated = context.Findings.Count(f =>
            string.Equals(f.Status, OfficeMapStatus.Approximated, StringComparison.OrdinalIgnoreCase));
        var noEquivalent = context.Findings.Count(f =>
            string.Equals(f.Status, OfficeMapStatus.NoEquivalent, StringComparison.OrdinalIgnoreCase));
        var unmapped = context.Findings.Count(f =>
            string.Equals(f.Status, OfficeMapStatus.Unmapped, StringComparison.OrdinalIgnoreCase));

        double conversionRate = inspected > 0 ? Math.Round((mapped + approximated) * 100.0 / inspected, 2) : 100d;
        double mappingRate = inspected > 0 ? Math.Round(mapped * 100.0 / inspected, 2) : 100d;

        string outcome;
        string verdict;
        string? blockReason = null;

        if (noEquivalent > 0 || unmapped > 0)
        {
            outcome = "ConvertedWithGaps";
            verdict = "NEEDS REVIEW";
            blockReason = unmapped > 0 ? "OFC-UNMAPPED" : "OFC-NO-EQUIV";
        }
        else if (approximated > 0)
        {
            outcome = "Converted";
            verdict = "ACCEPTED";
        }
        else
        {
            outcome = "Converted";
            verdict = "CONVERTED 100%";
        }

        var summary = inspected > 0
            ? $"Converted to RDL 2016. {mapped} construct(s) mapped exactly, {approximated} approximated, "
              + $"{noEquivalent} without an RDL equivalent, {unmapped} unmapped."
            : "Converted to RDL 2016.";

        return new OfficeWorkerResultDto
        {
            Outcome = outcome,
            Verdict = verdict,
            ConversionRate = conversionRate,
            MappingRate = mappingRate,
            Summary = summary,
            Outputs = outputs,
            BlockReasonCode = blockReason,
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    private static OfficeWorkerResultDto EmitFailure(
        Action<OfficeWorkerEvent> emit,
        string code,
        string message,
        Stopwatch sw,
        OfficeWorkerContext? context = null)
    {
        var safe = OfficeSecretRedactor.RedactSecrets(message);
        emit(new OfficeWorkerEvent { Type = "error", Code = code, Level = "Error", Message = safe });

        var result = new OfficeWorkerResultDto
        {
            Outcome = "Failed",
            Verdict = "FAILED",
            Summary = safe,
            BlockReasonCode = code,
            Reasons = new List<string> { safe },
            Outputs = context?.Outputs ?? new List<string>(),
            DurationMs = sw.ElapsedMilliseconds
        };
        emit(new OfficeWorkerEvent { Type = "result", Result = result });
        return result;
    }
}
