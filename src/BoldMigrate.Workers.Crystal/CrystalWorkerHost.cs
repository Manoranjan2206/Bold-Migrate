using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using BoldMigrate.Workers.Protocol;
using BoldReports.Convertor.CrystalReportToSSRS;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Snapshots;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;
using LegacyProgram = BoldReports.Convertor.CrystalReportToSSRS.Program;

namespace BoldMigrate.Workers.Crystal
{
    /// <summary>
    /// Handles stdin/stdout JSON protocol requests when invoked with <c>--worker</c>.
    /// </summary>
    internal static class CrystalWorkerHost
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };

        internal static int RunWorker()
        {
            // Keep protocol stdout exclusively for single-line JSON protocol frames; route stray console prints to stderr.
            TextWriter protocolOut = Console.Out;
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.SetOut(Console.Error);

            object writeGate = new object();
            void Emit(CrystalWorkerEvent ev)
            {
                string line = JsonSerializer.Serialize(ev, JsonOptions);
                lock (writeGate)
                {
                    protocolOut.WriteLine(line);
                    protocolOut.Flush();
                }
            }

            try
            {
                string inputJson = Console.In.ReadToEnd().TrimStart('\uFEFF');
                if (string.IsNullOrWhiteSpace(inputJson))
                {
                    EmitProtocolFailure(Emit, "CR-PROTOCOL-EMPTY", "Empty worker request payload.", 0);
                    return 0;
                }

                CrystalWorkerRequest request;
                try
                {
                    request = JsonSerializer.Deserialize<CrystalWorkerRequest>(inputJson, JsonOptions);
                }
                catch (JsonException ex)
                {
                    EmitProtocolFailure(Emit, "CR-PROTOCOL-INVALID", "Invalid worker request JSON: " + CrystalSecretRedactor.RedactSecrets(ex.Message), 0);
                    return 0;
                }

                if (request == null)
                {
                    EmitProtocolFailure(Emit, "CR-PROTOCOL-INVALID", "Worker request deserialized to null.", 0);
                    return 0;
                }

                if (string.Equals(request.Command, "preflight", StringComparison.OrdinalIgnoreCase))
                {
                    CrystalPreflightReport report = BuildPreflightReport();
                    string line = JsonSerializer.Serialize(report, JsonOptions);
                    lock (writeGate)
                    {
                        protocolOut.WriteLine(line);
                        protocolOut.Flush();
                    }
                    return 0;
                }

                if (string.Equals(request.Command, "convert", StringComparison.OrdinalIgnoreCase))
                {
                    ExecuteConvert(request, Emit);
                    return 0;
                }

                EmitProtocolFailure(Emit, "CR-PROTOCOL-COMMAND", "Unsupported worker command '" + request.Command + "'.", 0);
                return 0;
            }
            catch (Exception ex)
            {
                EmitProtocolFailure(Emit, "CR-WORKER-CRASH", CrystalSecretRedactor.RedactSecrets(ex.Message), 0);
                return 0;
            }
            finally
            {
                OTelLoggerSetup.Shutdown();
            }
        }

        private static void ExecuteConvert(CrystalWorkerRequest request, Action<CrystalWorkerEvent> emit)
        {
            var clock = Stopwatch.StartNew();
            var sink = new ProtocolSink(emit);
            sink.OnPhase("0. Preflight", "Checking worker bitness, license, and input report");
            sink.OnProgress("0. Preflight", 5, "Validating environment");

            try
            {
                OTelLoggerSetup.Initialize();
                LegacyProgram.EnsureBitnessMatchesCrystalRuntime();
                LegacyProgram.LicenseProbeResult licenseProbe = LegacyProgram.ProbeAndRegisterLicense(msg => sink.OnLog("Warning", "LIC-LOGONS", msg));
                if (!licenseProbe.Valid)
                {
                    // A Bold Reports license is not required to convert. Unlicensed, the renderers
                    // still run and still produce a usable RDL; previews may carry an evaluation
                    // watermark or a page cap. Refusing to touch the report made an evaluation
                    // impossible, so this warns, records the fact on the result, and continues.
                    sink.OnLog(
                        "Warning",
                        licenseProbe.ErrorCode ?? "LIC-001",
                        CrystalSecretRedactor.RedactSecrets(licenseProbe.Message)
                            + " Converting without a license; rendered previews may carry evaluation watermarks or page limits.");

                    // CrystalPreview.exe and BoldRender.exe refuse to start without a license key so
                    // that a stray manual invocation says what is missing. This is that decision,
                    // made once by the host, inherited by every child process it starts.
                    Environment.SetEnvironmentVariable("BOLDMIGRATE_ALLOW_UNLICENSED", "1");
                }

                if (string.IsNullOrWhiteSpace(request.InputPath) || !File.Exists(request.InputPath))
                {
                    throw new CrystalConversionAbortException("CR-INPUT-MISSING", "Input Crystal report not found: " + (request.InputPath ?? "(empty)"));
                }

                CrystalWorkerOptions opt = request.Options ?? new CrystalWorkerOptions();
                Settings settings = Settings.Load();
                settings.KeepEvidence = opt.KeepEvidence;
                settings.DesignerMode = Settings.NormalizeDesignerMode(opt.DesignerMode);
                settings.Evidence = Settings.NormalizeEvidence(opt.Evidence);
                settings.DesignerSeconds = opt.DesignerSeconds > 0 ? opt.DesignerSeconds : settings.DesignerSeconds;
                settings.ComparePreview = NormalizeComparePreview(opt.ComparePreview);
                settings.PreviewPages = Math.Max(1, opt.PreviewPages);
                settings.DesignImageMatch = opt.DesignImageMatch > 0 ? opt.DesignImageMatch : settings.DesignImageMatch;
                settings.PreviewMatch = opt.PreviewMatch > 0 ? opt.PreviewMatch : settings.PreviewMatch;
                settings.PreviewRadius = opt.PreviewRadius >= 0 ? opt.PreviewRadius : settings.PreviewRadius;
                settings.AcceptRate = opt.AcceptRate > 0 ? opt.AcceptRate : settings.AcceptRate;
                settings.DesignTarget = opt.DesignTarget > 0 ? opt.DesignTarget : settings.DesignTarget;
                settings.ExpressionLoops = opt.RepairExpressions ? Math.Max(0, opt.ExpressionLoops) : 0;
                settings.ExpressionBisectBudget = Math.Max(0, opt.ExpressionBisectBudget);
                settings.MarkerStyle = Settings.NormalizeMarkerStyle(opt.MarkerStyle);
                settings.TimeoutSeconds = request.TimeoutSeconds > 0 ? Math.Max(60, request.TimeoutSeconds) : settings.TimeoutSeconds;

                if (opt.DataFolders != null && opt.DataFolders.Count > 0)
                {
                    foreach (string folder in opt.DataFolders.Where(f => !string.IsNullOrWhiteSpace(f)))
                    {
                        string full = Path.GetFullPath(folder);
                        if (!settings.DataFolders.Contains(full, StringComparer.OrdinalIgnoreCase))
                        {
                            settings.DataFolders.Add(full);
                        }
                    }
                }

                settings.AiOff = !opt.AiEnabled;
                if (!string.IsNullOrWhiteSpace(opt.AiProvider))
                {
                    settings.AiProvider = opt.AiProvider.Trim();
                }
                if (!string.IsNullOrWhiteSpace(opt.AiModel))
                {
                    settings.AiModel = opt.AiModel.Trim();
                }
                if (!string.IsNullOrWhiteSpace(opt.AiEndpoint))
                {
                    settings.AiEndpoint = opt.AiEndpoint.Trim();
                }
                if (!string.IsNullOrWhiteSpace(opt.AiDeployment))
                {
                    settings.AiDeployment = opt.AiDeployment.Trim();
                }
                settings.AiAttempts = opt.AiAttempts <= 0 ? 3 : Math.Min(10, opt.AiAttempts);
                settings.AiStall = Math.Max(1, opt.AiStall);
                settings.AiBudgetSeconds = opt.AiBudgetSeconds <= 0 ? 900 : Math.Min(3600, opt.AiBudgetSeconds);
                settings.AiImages = opt.AiImages;
                if (opt.AiEnabled)
                {
                    settings.AiKey = KeyStore.ResolveAiCredentials(settings, licenseProbe.AiKey, licenseProbe.LicenseFilePath)?.key;
                }

                string inputFull = Path.GetFullPath(request.InputPath);
                string outputRoot = string.IsNullOrWhiteSpace(request.OutputRoot)
                    ? Path.Combine(Path.GetDirectoryName(inputFull) ?? AppDomain.CurrentDomain.BaseDirectory, "ConvertedRdl")
                    : Path.GetFullPath(request.OutputRoot);
                Directory.CreateDirectory(outputRoot);

                string workRoot = string.IsNullOrWhiteSpace(request.WorkRoot)
                    ? WorkFolders.Create(settings, outputRoot)
                    : Path.GetFullPath(request.WorkRoot);
                Directory.CreateDirectory(workRoot);

                string relativeDir = NormalizeRelativeSubdir(request.RelativePath);
                string reportName = Path.GetFileNameWithoutExtension(inputFull);
                string reportFolder = Path.Combine(workRoot, "reports", relativeDir, reportName);

                OTelLoggerSetup.SetCurrentReportName(reportName);
                JobResult result;
                try
                {
                    var job = new ReportJob(settings, inputFull, reportFolder, outputRoot, relativeDir, sink, workRoot);
                    result = job.Run();
                }
                finally
                {
                    OTelLoggerSetup.ClearCurrentReportName();
                    if (!settings.KeepEvidence)
                    {
                        WorkFolders.Discard(settings, reportFolder);
                    }
                }

                CrystalWorkerResultDto dto = MapResult(result, outputRoot, clock.ElapsedMilliseconds);
                dto.LicenseMissing = !licenseProbe.Valid;
                emit(new CrystalWorkerEvent
                {
                    Type = "result",
                    Phase = "Done",
                    Percent = 100,
                    Detail = dto.Summary,
                    Result = dto,
                });
            }
            catch (CrystalConversionAbortException ex)
            {
                string safeMessage = CrystalSecretRedactor.RedactSecrets(ex.Message);
                sink.OnLog("Error", ex.ErrorCode, safeMessage);
                emit(new CrystalWorkerEvent
                {
                    Type = "error",
                    Code = ex.ErrorCode,
                    Message = safeMessage,
                });
                emit(new CrystalWorkerEvent
                {
                    Type = "result",
                    Phase = "Failed",
                    Percent = 100,
                    Detail = safeMessage,
                    Result = new CrystalWorkerResultDto
                    {
                        Outcome = "Blocked",
                        Verdict = "FAILED",
                        ConversionRate = 0,
                        Summary = safeMessage,
                        BlockReasonCode = ex.ErrorCode,
                        Reasons = new List<string> { safeMessage },
                        DurationMs = clock.ElapsedMilliseconds,
                    },
                });
            }
            catch (Exception ex)
            {
                string safeMessage = CrystalSecretRedactor.RedactSecrets(ex.Message);
                sink.OnLog("Error", "CR-CONVERT-ERROR", safeMessage);
                emit(new CrystalWorkerEvent
                {
                    Type = "error",
                    Code = "CR-CONVERT-ERROR",
                    Message = safeMessage,
                });
                emit(new CrystalWorkerEvent
                {
                    Type = "result",
                    Phase = "Failed",
                    Percent = 100,
                    Detail = safeMessage,
                    Result = new CrystalWorkerResultDto
                    {
                        Outcome = "Failed",
                        Verdict = "FAILED",
                        ConversionRate = 0,
                        Summary = safeMessage,
                        BlockReasonCode = "CR-CONVERT-ERROR",
                        Reasons = new List<string> { safeMessage },
                        DurationMs = clock.ElapsedMilliseconds,
                    },
                });
            }
        }

        internal static CrystalWorkerResultDto MapResult(JobResult result, string outputRoot, long durationMs)
        {
            bool hasRdl = result.RdlFiles.Count > 0;
            string verdict = !hasRdl ? "FAILED"
                : result.Converted ? "CONVERTED 100%"
                : result.Accepted ? "ACCEPTED"
                : "NEEDS REVIEW";

            string outcome = !hasRdl ? "Failed"
                : result.Blockers.Count > 0 ? "Blocked"
                : result.Converted ? "Converted"
                : "ConvertedWithGaps";

            string blockReasonCode = null;
            if (!hasRdl)
            {
                string combined = string.Join(" ", result.Reasons);
                if (combined.IndexOf("runtime was not found", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    blockReasonCode = "CR-RUNTIME-MISSING";
                }
                else if (combined.IndexOf("bit version mismatch", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    blockReasonCode = "CR-BITNESS-MISMATCH";
                }
                else
                {
                    blockReasonCode = "CR-NO-RDL";
                }
            }
            else if (result.Blockers.Count > 0)
            {
                blockReasonCode = "CR-BLOCKED";
            }

            List<string> outputs = (result.DeliveredFiles ?? new List<string>())
                .Where(File.Exists)
                .Select(f => ReportJob.MakeRelativePath(outputRoot, f))
                .ToList();

            List<string> safeReasons = (result.Reasons ?? new List<string>())
                .Select(CrystalSecretRedactor.RedactSecrets)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .ToList();

            string summary = hasRdl
                ? verdict + " — conversion rate " + result.RateDetail + (safeReasons.Count > 0 ? " (" + safeReasons.Count + " issue(s))" : string.Empty)
                : "Failed — " + (safeReasons.FirstOrDefault() ?? "no RDL written");

            return new CrystalWorkerResultDto
            {
                Outcome = outcome,
                Verdict = verdict,
                ConversionRate = hasRdl ? Math.Round(result.SuccessRate * 100.0, 2) : 0,
                MappingRate = hasRdl ? Math.Round(result.MappingRate * 100.0, 2) : 0,
                ExpressionRate = hasRdl ? Math.Round(result.ExpressionRate * 100.0, 2) : 0,
                DesignRate = hasRdl ? Math.Round(result.DesignRate * 100.0, 2) : 0,
                PreviewRate = hasRdl && result.PreviewScores.Count > 0 ? Math.Round(result.PreviewRate * 100.0, 2) : (double?)null,
                Summary = CrystalSecretRedactor.RedactSecrets(summary),
                Outputs = outputs,
                Reasons = safeReasons,
                BlockReasonCode = blockReasonCode,
                DurationMs = durationMs,
            };
        }

        internal static CrystalPreflightReport BuildPreflightReport()
        {
            bool isWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            Settings settings = Settings.Load();
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            var gac = LegacyProgram.ProbeCrystalGac();
            CrystalRuntime loadedRuntime = null;
            string runtimeLoadError = null;
            string nativeCrpePath = null;
            bool crpeLoadable = false;
            string crpeError = null;

            if (isWindows)
            {
                loadedRuntime = CrystalRuntime.TryLoad(null, out runtimeLoadError);
                nativeCrpePath = CrystalRuntime.NativeEngineLocation();
                if (loadedRuntime != null && !string.IsNullOrEmpty(nativeCrpePath) && File.Exists(nativeCrpePath))
                {
                    crpeLoadable = TryLoadNativeLibrarySta(nativeCrpePath, out crpeError);
                }
                else
                {
                    crpeError = runtimeLoadError ?? "Native print engine (crpe32.dll) was not found for the " + (Environment.Is64BitProcess ? "64-bit" : "32-bit") + " process.";
                }
            }

            LegacyProgram.LicenseProbeResult licenseProbe = LegacyProgram.ProbeAndRegisterLicense();
            bool localDb = isWindows && DatabaseProbe.LocalDbInstalled;
            string browser = isWindows ? HostedDesigner.FindBrowser() : null;
            bool workerX64 = File.Exists(Path.Combine(baseDir, "BoldMigrate.Workers.Crystal.exe"));
            bool workerX86 = File.Exists(Path.Combine(baseDir, "BoldMigrate.Workers.Crystal.x86.exe"));
            bool coreToolsPresent = !settings.MissingTools().Any();
            bool designerHostAvailable = !string.IsNullOrEmpty(settings.BoldHost) && File.Exists(settings.BoldHost);
            bool aiToolAvailable = !string.IsNullOrEmpty(settings.AiAssistant) && File.Exists(settings.AiAssistant);
            bool aiKeyConfigured = KeyStore.ResolveAiCredentials(settings, licenseProbe.AiKey, licenseProbe.LicenseFilePath) != null;

            var probes = new List<CrystalPreflightProbe>
            {
                new CrystalPreflightProbe
                {
                    Id = "os",
                    Name = "Windows OS",
                    Status = isWindows ? "Pass" : "Fail",
                    Detail = isWindows ? Environment.OSVersion.VersionString : "Crystal Reports runtime requires Windows.",
                    Remedy = isWindows ? null : "Run BoldMigrate Crystal worker on Windows with SAP Crystal Reports Runtime installed.",
                },
                new CrystalPreflightProbe
                {
                    Id = "crystal-runtime",
                    Name = "SAP Crystal Reports Runtime GAC",
                    Status = gac.Installed ? (loadedRuntime != null ? "Pass" : "Warn") : "Fail",
                    Detail = loadedRuntime != null
                        ? "Loaded CrystalDecisions v" + loadedRuntime.Version + " (" + (Environment.Is64BitProcess ? "x64" : "x86") + ")."
                        : CrystalSecretRedactor.RedactSecrets(runtimeLoadError ?? "SAP Crystal Reports runtime assemblies were not found in the GAC."),
                    Remedy = loadedRuntime != null ? null : "Install SAP Crystal Reports for Visual Studio runtime (13.0 SP32+ matching x64 or x86).",
                    ArticleUrl = "https://support.boldreports.com/kb/crystal-reports-runtime",
                },
                new CrystalPreflightProbe
                {
                    Id = "crpe32",
                    Name = "Crystal Print Engine (crpe32.dll)",
                    Status = crpeLoadable ? "Pass" : (gac.Installed ? "Warn" : "Fail"),
                    Detail = crpeLoadable
                        ? "Loaded native crpe32.dll cleanly (" + Path.GetFileName(nativeCrpePath) + ")."
                        : CrystalSecretRedactor.RedactSecrets(crpeError ?? "crpe32.dll could not be loaded."),
                    Remedy = crpeLoadable ? null : "Ensure Crystal Reports C++ runtime / CRRuntime matching worker bitness (" + (Environment.Is64BitProcess ? "x64" : "x86") + ") is installed.",
                    ArticleUrl = "https://support.boldreports.com/kb/crystal-reports-runtime",
                },
                new CrystalPreflightProbe
                {
                    Id = "bold-license",
                    Name = "Bold Reports License (Recommended)",
                    // Recommended, not required: conversion runs unlicensed, so this must not
                    // hold the run back. It stays a visible warning because an unlicensed render
                    // can carry an evaluation watermark or a page cap.
                    Status = licenseProbe.Valid ? "Pass" : "Warn",
                    Detail = licenseProbe.Valid
                        ? "Validated from " + licenseProbe.Source + "."
                        : CrystalSecretRedactor.RedactSecrets(licenseProbe.Message)
                            + " Conversion still runs; rendered previews may carry evaluation watermarks or page limits.",
                    Remedy = licenseProbe.Valid ? null : licenseProbe.Remedy,
                },
                new CrystalPreflightProbe
                {
                    Id = "worker-tools",
                    Name = "Converter Worker & Core Tools",
                    Status = coreToolsPresent ? "Pass" : "Fail",
                    Detail = coreToolsPresent
                        ? "Worker binaries (" + (workerX64 ? "x64" : "-") + "/" + (workerX86 ? "x86" : "-") + "), CrystalPreview, and BoldRender are present."
                        : "Missing core tools: " + string.Join("; ", settings.MissingTools()),
                    Remedy = coreToolsPresent ? null : "Rebuild BoldMigrate.Workers.Crystal and tools in BoldMigrate.Crystal.Tools.",
                },
                new CrystalPreflightProbe
                {
                    Id = "localdb",
                    Name = "SQL Server LocalDB (CSV Preview Sandbox)",
                    Status = localDb ? "Pass" : "Warn",
                    Detail = localDb ? "SQL Server LocalDB instance available for fallback CSV previews." : "SQL Server LocalDB not detected; offline CSV preview comparison is skipped when DB is unreachable.",
                    Remedy = localDb ? null : "Optional: install SQL Server Express LocalDB for offline sample/CSV preview comparison.",
                },
                new CrystalPreflightProbe
                {
                    Id = "browser",
                    Name = "Headless Browser (Edge / Chrome)",
                    Status = browser != null ? "Pass" : "Warn",
                    Detail = browser != null ? "Found browser: " + browser : "Neither Edge nor Chrome found; headless Bold designer/viewer snapshot will be skipped.",
                    Remedy = browser != null ? null : "Optional: install Microsoft Edge or Chrome for visual designer/viewer snapshot verification.",
                },
                new CrystalPreflightProbe
                {
                    Id = "designer-host",
                    Name = "BoldDesignerHost (.NET 8)",
                    Status = designerHostAvailable ? "Pass" : "Warn",
                    Detail = designerHostAvailable ? "BoldDesignerHost.exe is available." : "BoldDesignerHost.exe not built yet.",
                    Remedy = designerHostAvailable ? null : "Build src/BoldMigrate.Crystal.Tools/BoldDesignerHost to enable local headless Bold Designer verification.",
                },
                new CrystalPreflightProbe
                {
                    Id = "ai-assistant",
                    Name = "AI Formula/Layout Assistant (Optional)",
                    Status = aiToolAvailable && aiKeyConfigured ? "Pass" : "Warn",
                    Detail = !aiToolAvailable ? "RptToRdlAi.exe is not present."
                        : aiKeyConfigured ? "RptToRdlAi.exe and Anthropic API key are configured."
                        : "RptToRdlAi.exe available, Anthropic API key not configured (static conversion still works).",
                },
            };

            // The Bold Reports license is deliberately not a conjunct: it is recommended, not
            // required, and an evaluation must be able to run the full pipeline without one.
            bool ready = isWindows && gac.Installed && loadedRuntime != null && crpeLoadable && coreToolsPresent;
            return new CrystalPreflightReport
            {
                Ready = ready,
                IsWindows = isWindows,
                CrystalRuntimeInstalled = gac.Installed,
                CrystalRuntimeBitness = gac.Bitness,
                Crpe32Loadable = crpeLoadable,
                BoldLicenseConfigured = licenseProbe.Configured,
                BoldLicenseSource = licenseProbe.Source,
                BoldLicenseValid = licenseProbe.Valid,
                LocalDbInstalled = localDb,
                BrowserInstalled = browser != null,
                BrowserPath = browser,
                WorkerAvailable = true,
                DesignerHostAvailable = designerHostAvailable,
                AiAssistantAvailable = aiToolAvailable,
                AiKeyConfigured = aiKeyConfigured,
                Probes = probes,
            };
        }

        private static bool TryLoadNativeLibrarySta(string dllPath, out string error)
        {
            bool loaded = false;
            string localError = null;
            var thread = new Thread(() =>
            {
                string dllDir = Path.GetDirectoryName(dllPath);
                try
                {
                    if (!string.IsNullOrEmpty(dllDir))
                    {
                        // SAP's native CRRuntime bin dir is not normally on PATH; without SetDllDirectory,
                        // crpe32.dll fails to resolve sibling dependencies with Win32 error 126.
                        SetDllDirectory(dllDir);
                    }

                    IntPtr handle = LoadLibrary(dllPath);
                    if (handle != IntPtr.Zero)
                    {
                        loaded = true;
                        FreeLibrary(handle);
                    }
                    else
                    {
                        int win32 = Marshal.GetLastWin32Error();
                        localError = "LoadLibrary failed for " + Path.GetFileName(dllPath) + " (Win32 error " + win32 + ").";
                    }
                }
                finally
                {
                    if (!string.IsNullOrEmpty(dllDir))
                    {
                        SetDllDirectory(null);
                    }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(15000);
            error = localError;
            return loaded;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FreeLibrary(IntPtr hModule);

        private static string NormalizeComparePreview(string value)
        {
            string v = (value ?? "auto").Trim().ToLowerInvariant();
            return v == "true" || v == "always" ? "true" : v == "false" || v == "never" ? "false" : "auto";
        }

        private static string NormalizeRelativeSubdir(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return string.Empty;
            }
            string clean = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string dir = Path.GetDirectoryName(clean) ?? string.Empty;
            if (dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries)
                   .Any(seg => seg == ".."))
            {
                throw new CrystalConversionAbortException("CR-PATH-INVALID", "RelativePath cannot contain '..' segments.");
            }
            return dir;
        }

        private static void EmitProtocolFailure(Action<CrystalWorkerEvent> emit, string code, string message, long durationMs)
        {
            string safe = CrystalSecretRedactor.RedactSecrets(message);
            emit(new CrystalWorkerEvent { Type = "error", Code = code, Message = safe });
            emit(new CrystalWorkerEvent
            {
                Type = "result",
                Phase = "Failed",
                Percent = 100,
                Detail = safe,
                Result = new CrystalWorkerResultDto
                {
                    Outcome = "Failed",
                    Verdict = "FAILED",
                    ConversionRate = 0,
                    Summary = safe,
                    BlockReasonCode = code,
                    Reasons = new List<string> { safe },
                    DurationMs = durationMs,
                },
            });
        }

        private sealed class ProtocolSink : IConversionEventSink
        {
            private readonly Action<CrystalWorkerEvent> _emit;

            // Every event carries how far into the convert it happened, and a phase event also carries what
            // the phase before it cost. That makes the event stream itself a timeline, so the host can tell
            // where a slow report spent its time without opening the evidence folder.
            private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            private long _lastPhaseMs;

            public ProtocolSink(Action<CrystalWorkerEvent> emit) => _emit = emit;

            public void OnProgress(string phase, int percent, string detail = null) =>
                _emit(new CrystalWorkerEvent
                {
                    Type = "progress",
                    Phase = phase,
                    Percent = percent,
                    Detail = detail == null ? null : CrystalSecretRedactor.RedactSecrets(detail),
                    ElapsedMs = _clock.ElapsedMilliseconds,
                });

            public void OnPhase(string phase, string detail = null)
            {
                long elapsed = _clock.ElapsedMilliseconds;
                long phaseMs = elapsed - _lastPhaseMs;
                _lastPhaseMs = elapsed;
                _emit(new CrystalWorkerEvent
                {
                    Type = "phase",
                    Phase = phase,
                    Detail = detail == null ? null : CrystalSecretRedactor.RedactSecrets(detail),
                    ElapsedMs = elapsed,
                    PhaseMs = phaseMs,
                });
            }

            public void OnLog(string level, string code, string message) =>
                _emit(new CrystalWorkerEvent
                {
                    Type = "log",
                    Level = level ?? "Information",
                    Code = code,
                    Message = CrystalSecretRedactor.RedactSecrets(message),
                    ElapsedMs = _clock.ElapsedMilliseconds,
                });

            public void OnFinding(string path, string construct, MapStatus status, string detail, string articleUrl, string sourceExcerpt) =>
                _emit(new CrystalWorkerEvent
                {
                    Type = "finding",
                    Finding = new CrystalWorkerFindingDto
                    {
                        Path = path ?? string.Empty,
                        Construct = construct ?? string.Empty,
                        Status = status.ToString(),
                        Detail = detail == null ? null : CrystalSecretRedactor.RedactSecrets(detail),
                        ArticleUrl = articleUrl,
                        SourceExcerpt = sourceExcerpt == null ? null : CrystalSecretRedactor.RedactSecrets(sourceExcerpt),
                    },
                });

            public void OnArtifact(string kind, string relativePath, long sizeBytes) =>
                _emit(new CrystalWorkerEvent
                {
                    Type = "artifact",
                    Artifact = new CrystalWorkerArtifactDto
                    {
                        Kind = kind ?? string.Empty,
                        RelativePath = relativePath ?? string.Empty,
                        SizeBytes = sizeBytes,
                    },
                });
        }
    }
}
