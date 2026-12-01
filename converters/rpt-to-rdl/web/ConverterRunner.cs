using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web;

/// <summary>Runs the console converter on a job, one job at a time.</summary>
public sealed partial class ConverterRunner : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILogger<ConverterRunner> logger;

    /// <summary>Creates the runner with the configured converter path.</summary>
    /// <param name="options">The converter options.</param>
    /// <param name="environment">The host environment (a relative path is resolved against its content root).</param>
    /// <param name="logger">The logger.</param>
    public ConverterRunner(IOptions<ConverterOptions> options, IHostEnvironment environment, ILogger<ConverterRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        this.logger = logger;
        var configured = options.Value.ExecutablePath ?? string.Empty;
        ExecutablePath = Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
    }

    /// <summary>The full path of the converter executable.</summary>
    public string ExecutablePath { get; }

    /// <summary>
    /// Waits for any running conversion, then runs the converter on the job. Never throws: every problem ends the job
    /// as <see cref="JobState.Failed"/> with a message.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">Stops the wait or the conversion.</param>
    /// <returns>A task that completes when the job has ended.</returns>
    public async Task RunAsync(ConversionJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            job.End(JobState.Failed, null, "The conversion was not started because the page shut down.");
            return;
        }

        try
        {
            await RunCoreAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogStartFailed(logger, ex, job.Id);
            job.End(JobState.Failed, null, "The converter could not be run: " + ex.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => gate.Dispose();

    private async Task RunCoreAsync(ConversionJob job, CancellationToken cancellationToken)
    {
        if (!File.Exists(ExecutablePath))
        {
            LogMissing(logger, ExecutablePath);
            job.End(JobState.Failed, null,
                "The converter is not built: '" + ExecutablePath + "' does not exist. Run build-source.bat Release in rpt-to-rdl, or set Converter:ExecutablePath in appsettings.json.");
            return;
        }

        job.MarkRunning();
        var startInfo = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath) ?? string.Empty,
        };
        startInfo.ArgumentList.Add(job.InputFolder);
        startInfo.ArgumentList.Add("--out");
        startInfo.ArgumentList.Add(job.OutputFolder);

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                job.AddLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                job.AddLine(e.Data);
            }
        };

        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        LogStarted(logger, job.Id, process.Id);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            job.End(JobState.Failed, null, "The conversion was stopped because the page shut down.");
            return;
        }

        var code = process.ExitCode;
        LogEnded(logger, job.Id, code);
        switch (code)
        {
            case 0:
                job.End(JobState.Finished, code, "Every report was converted.");
                break;
            case 2:
                job.End(JobState.Finished, code, "Some reports need review or failed. Open the summary for the details.");
                break;
            default:
                job.End(JobState.Failed, code, "The converter ended with exit code " + code.ToString(System.Globalization.CultureInfo.InvariantCulture) + ". Its output above says why.");
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The converter was not found at {Path}.")]
    private static partial void LogMissing(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId}: converter started (process {ProcessId}).")]
    private static partial void LogStarted(ILogger logger, Guid jobId, int processId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId}: converter ended with exit code {ExitCode}.")]
    private static partial void LogEnded(ILogger logger, Guid jobId, int exitCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId}: the converter could not be run.")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, Guid jobId);
}
