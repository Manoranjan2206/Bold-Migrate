using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Workers.Protocol;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Conversion;

public interface ICrystalPreflightService
{
    Task<CrystalPreflightReport> RunPreflightAsync(
        SourceKind sourceKind,
        string? folderPath = null,
        IReadOnlyList<string>? allowedLocalRoots = null,
        CancellationToken ct = default);
}

/// <summary>
/// Checks OS compatibility, Crystal worker binaries, SAP CR runtime bitness, crpe32 loadability,
/// Bold Reports licensing, LocalDB, headless browser availability, and optional folder path validity.
/// </summary>
public class CrystalPreflightService : ICrystalPreflightService
{
    private readonly CrystalWorkerLocator _locator;
    private readonly ICredentialStore _credStore;
    private readonly MigrationSettings _settings;
    private readonly ILogger<CrystalPreflightService> _logger;

    public CrystalPreflightService(
        CrystalWorkerLocator locator,
        ICredentialStore credStore,
        MigrationSettings settings,
        ILogger<CrystalPreflightService> logger)
    {
        _locator = locator;
        _credStore = credStore;
        _settings = settings;
        _logger = logger;
    }

    public async Task<CrystalPreflightReport> RunPreflightAsync(
        SourceKind sourceKind,
        string? folderPath = null,
        IReadOnlyList<string>? allowedLocalRoots = null,
        CancellationToken ct = default)
    {
        CrystalPreflightProbe? folderProbe = null;
        if (folderPath != null)
        {
            var roots = allowedLocalRoots ?? _settings.AllowedLocalFolderRoots;
            if (!LocalFolderGuard.TryValidateFolderPath(folderPath, roots, out var validatedPath, out var folderError))
            {
                folderProbe = new CrystalPreflightProbe
                {
                    Id = "folder",
                    Name = "Crystal Source Folder",
                    Status = "Fail",
                    Detail = folderError ?? "Invalid Crystal source folder path.",
                    Remedy = "Choose a local folder inside configured AllowedLocalFolderRoots without traversal segments."
                };
            }
            else if (!Directory.Exists(validatedPath))
            {
                folderProbe = new CrystalPreflightProbe
                {
                    Id = "folder",
                    Name = "Crystal Source Folder",
                    Status = "Fail",
                    Detail = $"Directory does not exist: '{validatedPath}'.",
                    Remedy = "Verify the Crystal source folder path exists on this host."
                };
            }
            else
            {
                folderProbe = new CrystalPreflightProbe
                {
                    Id = "folder",
                    Name = "Crystal Source Folder",
                    Status = "Pass",
                    Detail = $"Verified readable directory '{validatedPath}'."
                };
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            var nonWin = new CrystalPreflightReport
            {
                Ready = false,
                IsWindows = false,
                WorkerAvailable = false,
                Probes =
                [
                    new CrystalPreflightProbe
                    {
                        Id = "os",
                        Name = "Windows OS",
                        Status = "Fail",
                        Detail = ErrorCatalogue.FormatMessage(ErrorCatalogue.Cry001),
                        Remedy = "Run BoldMigrate on Windows x64/x86 with SAP Crystal Reports Runtime installed.",
                        ArticleUrl = "https://support.boldreports.com/kb/crystal-reports-runtime"
                    }
                ]
            };
            if (folderProbe != null) nonWin.Probes.Insert(0, folderProbe);
            return nonWin;
        }

        var paths = _locator.Locate();
        if (paths == null || !paths.HasAnyWorker)
        {
            var missing = new CrystalPreflightReport
            {
                Ready = false,
                IsWindows = true,
                WorkerAvailable = false,
                Probes =
                [
                    new CrystalPreflightProbe
                    {
                        Id = "os",
                        Name = "Windows OS",
                        Status = "Pass",
                        Detail = Environment.OSVersion.VersionString
                    },
                    new CrystalPreflightProbe
                    {
                        Id = "worker-tools",
                        Name = "Converter Worker Binary",
                        Status = "Fail",
                        Detail = ErrorCatalogue.FormatMessage(ErrorCatalogue.Cry003),
                        Remedy = $"Build BoldMigrate.Workers.Crystal or set {CrystalWorkerLocator.WorkerDirEnvVar}.",
                        ArticleUrl = "https://support.boldreports.com/kb/crystal-reports-runtime"
                    }
                ]
            };
            if (folderProbe != null) missing.Probes.Insert(0, folderProbe);
            return missing;
        }

        var primaryExe = paths.X64ExePath ?? paths.X86ExePath!;
        var report = await InvokeWorkerPreflightAsync(primaryExe, ct);

        // If 64-bit worker sees an x86-only Crystal runtime and we have the x86 worker executable,
        // re-probe inside the x86 worker so crpe32.dll loadability and readiness reflect reality.
        if (report.CrystalRuntimeInstalled &&
            string.Equals(report.CrystalRuntimeBitness, "x86", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(paths.X86ExePath) &&
            !string.Equals(primaryExe, paths.X86ExePath, StringComparison.OrdinalIgnoreCase))
        {
            var x86Report = await InvokeWorkerPreflightAsync(paths.X86ExePath!, ct);
            x86Report.CrystalRuntimeBitness = report.CrystalRuntimeBitness;
            report = x86Report;
        }

        if (folderProbe != null)
        {
            report.Probes.Insert(0, folderProbe);
            if (string.Equals(folderProbe.Status, "Fail", StringComparison.OrdinalIgnoreCase))
            {
                report.Ready = false;
            }
        }

        return report;
    }

    private async Task<CrystalPreflightReport> InvokeWorkerPreflightAsync(string workerExePath, CancellationToken ct)
    {
        var reqJson = JsonSerializer.Serialize(new CrystalWorkerRequest
        {
            Protocol = 1,
            Command = "preflight",
            CorrelationId = Guid.NewGuid()
        }, CrystalWorkerEnvHelper.ProtocolJsonOptions);

        var psi = new ProcessStartInfo(workerExePath, "--worker")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(workerExePath) ?? AppContext.BaseDirectory
        };
        CrystalWorkerEnvHelper.ApplyCredentials(psi, _credStore);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
            await process.StandardInput.WriteAsync(reqJson);
            await process.StandardInput.FlushAsync(timeoutCts.Token);
            process.StandardInput.Close();

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token);

            var stdout = await stdoutTask;
            var stderr = Redactor.RedactSecrets(await stderrTask);

            var line = stdout
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault();

            if (!string.IsNullOrWhiteSpace(line))
            {
                var parsed = JsonSerializer.Deserialize<CrystalPreflightReport>(line, CrystalWorkerEnvHelper.ProtocolJsonOptions);
                if (parsed != null)
                {
                    return parsed;
                }
            }

            _logger.LogWarning("Crystal worker preflight exited with code {ExitCode} and invalid output: {Stderr}",
                process.ExitCode, stderr);

            return new CrystalPreflightReport
            {
                Ready = false,
                IsWindows = true,
                WorkerAvailable = false,
                Probes =
                [
                    new CrystalPreflightProbe
                    {
                        Id = "worker-tools",
                        Name = "Converter Worker Preflight",
                        Status = "Fail",
                        Detail = string.IsNullOrWhiteSpace(stderr)
                            ? $"Worker exited with code {process.ExitCode} without preflight JSON."
                            : stderr,
                        Remedy = "Ensure BoldMigrate.Workers.Crystal dependencies and runtime match .NET Framework 4.8."
                    }
                ]
            };
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            var safeErr = Redactor.RedactSecrets(ex.Message);
            _logger.LogWarning(ex, "Crystal worker preflight execution failed: {Message}", safeErr);

            return new CrystalPreflightReport
            {
                Ready = false,
                IsWindows = true,
                WorkerAvailable = false,
                Probes =
                [
                    new CrystalPreflightProbe
                    {
                        Id = "worker-tools",
                        Name = "Converter Worker Preflight",
                        Status = "Fail",
                        Detail = safeErr,
                        Remedy = "Verify Crystal worker executable permissions and .NET Framework 4.8 availability."
                    }
                ]
            };
        }
    }
}
