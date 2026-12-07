using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Workers.Protocol;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

/// <summary>
/// Outcome of one out-of-process Office document conversion.
/// </summary>
public sealed class OfficeWorkerExecutionResult
{
    public required OfficeWorkerResultDto Result { get; init; }
    public List<OfficeWorkerFindingDto> Findings { get; } = new();
    public List<string> Logs { get; } = new();
    public bool TimedOut { get; init; }
}

public interface IOfficeWorkerClient
{
    Task<OfficeWorkerExecutionResult> ConvertAsync(
        OfficeWorkerRequest request,
        SourceKind sourceKind,
        Func<OfficeWorkerEvent, Task>? onEvent = null,
        CancellationToken ct = default);
}

/// <summary>
/// Executes out-of-process Word and PowerPoint conversions via the <c>--worker</c> stdin/stdout
/// JSON protocol, streaming stdout events and draining stderr concurrently to prevent pipe deadlocks.
/// The workers run in their own processes because each converter ships a different, mutually
/// incompatible Syncfusion assembly version.
/// </summary>
public class OfficeWorkerClient : IOfficeWorkerClient
{
    internal static readonly JsonSerializerOptions ProtocolJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly OfficeWorkerLocator _locator;
    private readonly ILogger<OfficeWorkerClient> _logger;

    public OfficeWorkerClient(OfficeWorkerLocator locator, ILogger<OfficeWorkerClient> logger)
    {
        _locator = locator;
        _logger = logger;
    }

    public async Task<OfficeWorkerExecutionResult> ConvertAsync(
        OfficeWorkerRequest request,
        SourceKind sourceKind,
        Func<OfficeWorkerEvent, Task>? onEvent = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sw = Stopwatch.StartNew();

        var paths = _locator.Locate();
        var workerExe = OfficeWorkerLocator.ResolveExecutable(paths, sourceKind);
        if (string.IsNullOrEmpty(workerExe) || !File.Exists(workerExe))
        {
            return BuildAbortResult(
                ErrorCatalogue.Ofc004,
                ErrorCatalogue.FormatMessage(ErrorCatalogue.Ofc004),
                sw.ElapsedMilliseconds);
        }

        var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 30, 3600) + 30;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var token = linkedCts.Token;

        var requestJson = JsonSerializer.Serialize(request, ProtocolJsonOptions);

        var isManagedDll = workerExe.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(isManagedDll ? ResolveDotNetHost() : workerExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(workerExe) ?? AppContext.BaseDirectory
        };
        if (isManagedDll)
        {
            psi.ArgumentList.Add(workerExe);
        }
        psi.ArgumentList.Add("--worker");

        using var process = new Process { StartInfo = psi };
        var findings = new List<OfficeWorkerFindingDto>();
        var logs = new List<string>();
        OfficeWorkerResultDto? finalResult = null;
        string? lastError = null;
        string? lastErrorCode = null;

        try
        {
            process.Start();

            await process.StandardInput.WriteAsync(requestJson);
            await process.StandardInput.FlushAsync(token);
            process.StandardInput.Close();

            var stderrTask = Task.Run(async () =>
            {
                var sb = new StringBuilder();
                while (!token.IsCancellationRequested)
                {
                    var errLine = await process.StandardError.ReadLineAsync(token);
                    if (errLine == null) break;
                    sb.AppendLine(Redactor.RedactSecrets(errLine));
                }
                return sb.ToString();
            }, token);

            var stdoutTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    var line = await process.StandardOutput.ReadLineAsync(token);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    OfficeWorkerEvent? ev;
                    try
                    {
                        ev = JsonSerializer.Deserialize<OfficeWorkerEvent>(line, ProtocolJsonOptions);
                    }
                    catch (JsonException jex)
                    {
                        _logger.LogDebug(jex, "Ignoring non-protocol line from Office worker stdout.");
                        continue;
                    }

                    if (ev == null) continue;

                    if (ev.Message != null) ev.Message = Redactor.RedactSecrets(ev.Message);
                    if (ev.Detail != null) ev.Detail = Redactor.RedactSecrets(ev.Detail);

                    switch (ev.Type)
                    {
                        case "finding" when ev.Finding != null:
                            if (ev.Finding.Detail != null)
                                ev.Finding.Detail = Redactor.RedactSecrets(ev.Finding.Detail);
                            if (ev.Finding.SourceExcerpt != null)
                                ev.Finding.SourceExcerpt = Redactor.RedactSecrets(ev.Finding.SourceExcerpt);
                            findings.Add(ev.Finding);
                            break;

                        case "log" when !string.IsNullOrWhiteSpace(ev.Message):
                            logs.Add($"[{ev.Level ?? "Info"}] {ev.Message}");
                            break;

                        case "error":
                            lastErrorCode = ev.Code;
                            lastError = ev.Message;
                            if (!string.IsNullOrWhiteSpace(ev.Message))
                            {
                                logs.Add($"[Error:{ev.Code}] {ev.Message}");
                            }
                            break;

                        case "result" when ev.Result != null:
                            finalResult = ev.Result;
                            break;
                    }

                    if (onEvent != null)
                    {
                        await onEvent(ev);
                    }
                }
            }, token);

            await Task.WhenAll(stdoutTask, stderrTask);
            await process.WaitForExitAsync(token);

            var stderrText = (await stderrTask).Trim();
            if (!string.IsNullOrWhiteSpace(stderrText))
            {
                logs.Add("[stderr] " + stderrText);
            }

            if (finalResult != null)
            {
                if (finalResult.Summary != null)
                {
                    finalResult.Summary = Redactor.RedactSecrets(finalResult.Summary);
                }

                var outcome = new OfficeWorkerExecutionResult { Result = finalResult };
                outcome.Findings.AddRange(findings);
                outcome.Logs.AddRange(logs);
                return outcome;
            }

            var crashMsg = lastError ?? (string.IsNullOrWhiteSpace(stderrText)
                ? $"Office converter worker exited with code {process.ExitCode} without emitting a final result."
                : stderrText);
            var aborted = BuildAbortResult(
                lastErrorCode ?? ErrorCatalogue.Ofc003,
                Redactor.RedactSecrets(crashMsg),
                sw.ElapsedMilliseconds);
            aborted.Findings.AddRange(findings);
            aborted.Logs.AddRange(logs);
            return aborted;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            var timedOut = BuildAbortResult(
                ErrorCatalogue.Ofc003,
                $"Office conversion worker timed out after {request.TimeoutSeconds}s.",
                sw.ElapsedMilliseconds,
                timedOut: true);
            timedOut.Findings.AddRange(findings);
            timedOut.Logs.AddRange(logs);
            return timedOut;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch (Exception ex)
        {
            TryKill(process);
            var safe = Redactor.RedactSecrets(ex.Message);
            _logger.LogError(ex, "Office worker conversion error: {Message}", safe);
            var errRes = BuildAbortResult(ErrorCatalogue.Ofc003, safe, sw.ElapsedMilliseconds);
            errRes.Findings.AddRange(findings);
            errRes.Logs.AddRange(logs);
            return errRes;
        }
    }

    private static string ResolveDotNetHost()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath) &&
            string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }
        return "dotnet";
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            // The worker may already have exited; nothing further to do.
        }
    }

    private static OfficeWorkerExecutionResult BuildAbortResult(
        string blockReasonCode,
        string message,
        long durationMs,
        bool timedOut = false) => new()
        {
            TimedOut = timedOut,
            Result = new OfficeWorkerResultDto
            {
                Outcome = "Failed",
                Verdict = "FAILED",
                ConversionRate = 0,
                Summary = message,
                BlockReasonCode = blockReasonCode,
                Reasons = [message],
                DurationMs = durationMs
            }
        };
}
