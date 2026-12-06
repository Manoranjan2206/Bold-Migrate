using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Workers.Protocol;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

public sealed class CrystalWorkerExecutionResult
{
    public required CrystalWorkerResultDto Result { get; init; }
    public List<CrystalWorkerFindingDto> Findings { get; } = new();
    public List<CrystalWorkerArtifactDto> Artifacts { get; } = new();
    public List<string> Logs { get; } = new();
    public bool TimedOut { get; init; }
}

public interface ICrystalWorkerClient
{
    Task<CrystalWorkerExecutionResult> ConvertAsync(
        CrystalWorkerRequest request,
        string? preferredBitness = null,
        Func<CrystalWorkerEvent, Task>? onEvent = null,
        CancellationToken ct = default);
}

/// <summary>
/// Executes out-of-process Crystal `.rpt` conversions via <c>BoldMigrate.Workers.Crystal[--worker]</c>,
/// streaming stdout JSON-line events and draining stderr concurrently to prevent pipe deadlocks.
/// </summary>
public class CrystalWorkerClient : ICrystalWorkerClient
{
    private readonly CrystalWorkerLocator _locator;
    private readonly ICredentialStore _credStore;
    private readonly ILogger<CrystalWorkerClient> _logger;
    private readonly MigrationSettings? _settings;
    private readonly LocalClaudeKeyLocator? _localClaude;

    public CrystalWorkerClient(
        CrystalWorkerLocator locator,
        ICredentialStore credStore,
        ILogger<CrystalWorkerClient> logger,
        MigrationSettings? settings = null,
        LocalClaudeKeyLocator? localClaude = null)
    {
        _locator = locator;
        _credStore = credStore;
        _logger = logger;
        _settings = settings;
        _localClaude = localClaude;
    }

    public async Task<CrystalWorkerExecutionResult> ConvertAsync(
        CrystalWorkerRequest request,
        string? preferredBitness = null,
        Func<CrystalWorkerEvent, Task>? onEvent = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sw = Stopwatch.StartNew();

        if (!OperatingSystem.IsWindows())
        {
            return BuildAbortResult("Blocked", "FAILED", ErrorCatalogue.Cry001,
                ErrorCatalogue.FormatMessage(ErrorCatalogue.Cry001), sw.ElapsedMilliseconds);
        }

        var paths = _locator.Locate();
        var workerExe = CrystalWorkerLocator.ResolveExecutable(paths, preferredBitness);
        if (string.IsNullOrEmpty(workerExe) || !File.Exists(workerExe))
        {
            return BuildAbortResult("Blocked", "FAILED", ErrorCatalogue.Cry003,
                ErrorCatalogue.FormatMessage(ErrorCatalogue.Cry003), sw.ElapsedMilliseconds);
        }

        var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 60, 3600) + 30;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var token = linkedCts.Token;

        var requestJson = JsonSerializer.Serialize(request, CrystalWorkerEnvHelper.ProtocolJsonOptions);

        var psi = new ProcessStartInfo(workerExe, "--worker")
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
        CrystalWorkerEnvHelper.ApplyCredentials(psi, _credStore, _settings, request.Options, _localClaude);

        using var process = new Process { StartInfo = psi };
        var findings = new List<CrystalWorkerFindingDto>();
        var artifacts = new List<CrystalWorkerArtifactDto>();
        var logs = new List<string>();
        CrystalWorkerResultDto? finalResult = null;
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
                    var safe = Redactor.RedactSecrets(errLine);
                    sb.AppendLine(safe);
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

                    CrystalWorkerEvent? ev;
                    try
                    {
                        ev = JsonSerializer.Deserialize<CrystalWorkerEvent>(line, CrystalWorkerEnvHelper.ProtocolJsonOptions);
                    }
                    catch (JsonException jex)
                    {
                        _logger.LogDebug(jex, "Ignoring non-protocol line from Crystal worker stdout.");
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

                        case "artifact" when ev.Artifact != null:
                            artifacts.Add(ev.Artifact);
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
                var outcome = new CrystalWorkerExecutionResult { Result = finalResult };
                outcome.Findings.AddRange(findings);
                outcome.Artifacts.AddRange(artifacts);
                outcome.Logs.AddRange(logs);
                return outcome;
            }

            var crashMsg = lastError ?? (string.IsNullOrWhiteSpace(stderrText)
                ? $"Crystal worker exited with code {process.ExitCode} without emitting a final result."
                : stderrText);
            var aborted = BuildAbortResult("Failed", "FAILED", lastErrorCode ?? ErrorCatalogue.Cry004,
                Redactor.RedactSecrets(crashMsg), sw.ElapsedMilliseconds);
            aborted.Findings.AddRange(findings);
            aborted.Artifacts.AddRange(artifacts);
            aborted.Logs.AddRange(logs);
            return aborted;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            var timedOut = BuildAbortResult("Failed", "FAILED", ErrorCatalogue.Cry004,
                $"Crystal conversion worker timed out after {request.TimeoutSeconds}s.",
                sw.ElapsedMilliseconds, timedOut: true);
            timedOut.Findings.AddRange(findings);
            timedOut.Artifacts.AddRange(artifacts);
            timedOut.Logs.AddRange(logs);
            return timedOut;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            var safe = Redactor.RedactSecrets(ex.Message);
            _logger.LogError(ex, "Crystal worker conversion error: {Message}", safe);
            var errRes = BuildAbortResult("Failed", "FAILED", ErrorCatalogue.Cry004, safe, sw.ElapsedMilliseconds);
            errRes.Findings.AddRange(findings);
            errRes.Artifacts.AddRange(artifacts);
            errRes.Logs.AddRange(logs);
            return errRes;
        }
    }

    private static CrystalWorkerExecutionResult BuildAbortResult(
        string outcome,
        string verdict,
        string blockReasonCode,
        string message,
        long durationMs,
        bool timedOut = false)
    {
        return new CrystalWorkerExecutionResult
        {
            TimedOut = timedOut,
            Result = new CrystalWorkerResultDto
            {
                Outcome = outcome,
                Verdict = verdict,
                ConversionRate = 0,
                Summary = message,
                BlockReasonCode = blockReasonCode,
                Reasons = [message],
                DurationMs = durationMs
            }
        };
    }
}
