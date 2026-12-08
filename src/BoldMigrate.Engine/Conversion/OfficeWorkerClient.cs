using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using BoldMigrate.Core;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Workers.Protocol;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

/// <summary>
/// Outcome of one isolated Office document conversion.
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
/// Executes Word and PowerPoint document conversions inside the host process using isolated
/// <see cref="OfficePluginLoadContext"/> instances, so Word (Syncfusion 16.x) and PowerPoint
/// (Syncfusion 28.2.3) keep separate dependency graphs with no separate worker <c>.exe</c>s.
/// </summary>
public class OfficeWorkerClient : IOfficeWorkerClient
{
    private static readonly ConcurrentDictionary<string, Lazy<IOfficeConverterPlugin>> PluginCache =
        new(StringComparer.OrdinalIgnoreCase);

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
        var pluginDll = OfficeWorkerLocator.ResolveExecutable(paths, sourceKind);
        if (string.IsNullOrEmpty(pluginDll) || !File.Exists(pluginDll))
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

        var findings = new List<OfficeWorkerFindingDto>();
        var logs = new List<string>();
        OfficeWorkerResultDto? finalResult = null;
        string? lastError = null;
        string? lastErrorCode = null;

        var channel = Channel.CreateUnbounded<OfficeWorkerEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        try
        {
            var plugin = GetOrLoadPlugin(pluginDll);

            var drainTask = Task.Run(async () =>
            {
                await foreach (var ev in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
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
                        await onEvent(ev).ConfigureAwait(false);
                    }
                }
            }, token);

            var execTask = Task.Run(() =>
            {
                try
                {
                    return plugin.Execute(request, ev => channel.Writer.TryWrite(ev));
                }
                finally
                {
                    channel.Writer.TryComplete();
                }
            }, CancellationToken.None);

            var directResult = await execTask.WaitAsync(token).ConfigureAwait(false);
            await drainTask.ConfigureAwait(false);

            finalResult ??= directResult;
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

            var crashMsg = lastError ?? "Office converter completed without emitting a final result.";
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
            channel.Writer.TryComplete();
            var timedOut = BuildAbortResult(
                ErrorCatalogue.Ofc003,
                $"Office conversion timed out after {request.TimeoutSeconds}s.",
                sw.ElapsedMilliseconds,
                timedOut: true);
            timedOut.Findings.AddRange(findings);
            timedOut.Logs.AddRange(logs);
            return timedOut;
        }
        catch (OperationCanceledException)
        {
            channel.Writer.TryComplete();
            throw;
        }
        catch (Exception ex)
        {
            channel.Writer.TryComplete();
            var safe = Redactor.RedactSecrets(ex.Message);
            _logger.LogError(ex, "Office converter error: {Message}", safe);
            var errRes = BuildAbortResult(ErrorCatalogue.Ofc003, safe, sw.ElapsedMilliseconds);
            errRes.Findings.AddRange(findings);
            errRes.Logs.AddRange(logs);
            return errRes;
        }
    }

    private static IOfficeConverterPlugin GetOrLoadPlugin(string pluginAssemblyPath)
    {
        var fullPath = Path.GetFullPath(pluginAssemblyPath);
        try
        {
            return PluginCache.GetOrAdd(
                fullPath,
                static path => new Lazy<IOfficeConverterPlugin>(
                    () => LoadPluginCore(path),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }
        catch
        {
            PluginCache.TryRemove(fullPath, out _);
            throw;
        }
    }

    private static IOfficeConverterPlugin LoadPluginCore(string fullPluginPath)
    {
        var loadContext = new OfficePluginLoadContext(fullPluginPath);
        var assembly = loadContext.LoadFromAssemblyPath(fullPluginPath);
        var pluginType = assembly.GetTypes().FirstOrDefault(t =>
            !t.IsAbstract &&
            !t.IsInterface &&
            typeof(IOfficeConverterPlugin).IsAssignableFrom(t));

        if (pluginType == null)
        {
            throw new InvalidOperationException(
                $"No IOfficeConverterPlugin implementation was found in '{Path.GetFileName(fullPluginPath)}'.");
        }

        if (Activator.CreateInstance(pluginType) is not IOfficeConverterPlugin instance)
        {
            throw new InvalidOperationException(
                $"Could not instantiate '{pluginType.FullName}' from '{Path.GetFileName(fullPluginPath)}'.");
        }

        return instance;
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
