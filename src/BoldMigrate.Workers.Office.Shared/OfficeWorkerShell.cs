using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldMigrate.Workers.Protocol;

namespace BoldMigrate.Workers.Office;

/// <summary>
/// Shared stdin/stdout JSON protocol host for the Word and PowerPoint converter workers.
/// Stdout carries newline-delimited <see cref="OfficeWorkerEvent"/> frames and nothing else;
/// every other console write is redirected to stderr so the protocol stream stays parseable.
/// </summary>
internal static class OfficeWorkerShell
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    /// <summary>
    /// Runs the worker. Returns 0 whenever a protocol result frame was emitted (including
    /// failures, which are reported in the frame rather than through the exit code).
    /// </summary>
    internal static int Run(
        string[] args,
        string workerName,
        string[] supportedExtensions,
        Action<OfficeWorkerRequest, OfficeWorkerContext> convert)
    {
        if (args is { Length: > 0 } && !args.Contains("--worker", StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"{workerName}: this executable is driven over the --worker stdin/stdout JSON protocol.");
            return 2;
        }

        var protocolOut = Console.Out;
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.SetOut(Console.Error);

        var writeGate = new object();
        void Emit(OfficeWorkerEvent ev)
        {
            var line = JsonSerializer.Serialize(ev, JsonOptions);
            lock (writeGate)
            {
                protocolOut.WriteLine(line);
                protocolOut.Flush();
            }
        }

        var sw = Stopwatch.StartNew();

        OfficeWorkerRequest? request;
        try
        {
            var inputJson = Console.In.ReadToEnd().TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(inputJson))
            {
                EmitFailure(Emit, OfficeErrorCodes.WorkerFault, "Empty worker request payload.", sw);
                return 0;
            }

            request = JsonSerializer.Deserialize<OfficeWorkerRequest>(inputJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            EmitFailure(Emit, OfficeErrorCodes.WorkerFault,
                "Invalid worker request JSON: " + OfficeSecretRedactor.RedactSecrets(ex.Message), sw);
            return 0;
        }

        if (request == null)
        {
            EmitFailure(Emit, OfficeErrorCodes.WorkerFault, "Worker request deserialized to null.", sw);
            return 0;
        }

        if (string.Equals(request.Command, "probe", StringComparison.OrdinalIgnoreCase))
        {
            Emit(new OfficeWorkerEvent
            {
                Type = "result",
                Result = new OfficeWorkerResultDto
                {
                    Outcome = "Converted",
                    Verdict = "ACCEPTED",
                    Summary = $"{workerName} is available. Supported source formats: {string.Join(", ", supportedExtensions)}.",
                    DurationMs = sw.ElapsedMilliseconds
                }
            });
            return 0;
        }

        var validationError = ValidateRequest(request, supportedExtensions);
        if (validationError != null)
        {
            EmitFailure(Emit, OfficeErrorCodes.UnreadableSource, validationError, sw);
            return 0;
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
            EmitFailure(Emit, OfficeErrorCodes.WorkerFault,
                $"{workerName} failed: " + OfficeSecretRedactor.RedactSecrets(ex.Message), sw, context);
            return 0;
        }

        var confirmedOutputs = context.Outputs
            .Where(rel => File.Exists(Path.Combine(request.OutputRoot, rel.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();

        if (confirmedOutputs.Count == 0)
        {
            EmitFailure(Emit, OfficeErrorCodes.NoOutput,
                "The converter did not produce an RDL definition for this document.", sw, context);
            return 0;
        }

        Emit(new OfficeWorkerEvent { Type = "result", Result = BuildResult(context, confirmedOutputs, sw) });
        return 0;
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
            return $"'{ext}' is not a source format this worker converts ({string.Join(", ", supportedExtensions)}).";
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

    private static void EmitFailure(
        Action<OfficeWorkerEvent> emit,
        string code,
        string message,
        Stopwatch sw,
        OfficeWorkerContext? context = null)
    {
        var safe = OfficeSecretRedactor.RedactSecrets(message);
        emit(new OfficeWorkerEvent { Type = "error", Code = code, Level = "Error", Message = safe });
        emit(new OfficeWorkerEvent
        {
            Type = "result",
            Result = new OfficeWorkerResultDto
            {
                Outcome = "Failed",
                Verdict = "FAILED",
                Summary = safe,
                BlockReasonCode = code,
                Reasons = new List<string> { safe },
                Outputs = context?.Outputs ?? new List<string>(),
                DurationMs = sw.ElapsedMilliseconds
            }
        });
    }
}
