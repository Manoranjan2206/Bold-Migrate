using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BoldMigrate.Workers.Protocol;
using BoldReports.Convertor.CrystalReportToSSRS;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    public sealed class CrystalWorkerProtocolTests
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        private static string WorkerBinDir()
        {
            string config = AppDomain.CurrentDomain.BaseDirectory.IndexOf("Release", StringComparison.OrdinalIgnoreCase) >= 0 ? "Release" : "Debug";
            string repoBin = RepoPath.Combine("src", "BoldMigrate.Workers.Crystal", "bin", config);
            if (Directory.Exists(repoBin))
            {
                return repoBin;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static string WorkerExePath()
        {
            string primary = Path.Combine(WorkerBinDir(), "BoldMigrate.Workers.Crystal.exe");
            return File.Exists(primary) ? primary : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BoldMigrate.Workers.Crystal.exe");
        }

        [Fact]
        public void ProcessRunnerQuoteHandlesSpacesTrailingBackslashesEmbeddedQuotesAndNewlines()
        {
            Assert.Equal("\"simple\"", ProcessRunner.Quote("simple"));
            Assert.Equal("\"C:\\Temp\\folder\\\\\"", ProcessRunner.Quote(@"C:\Temp\folder\"));
            Assert.Equal("\"a\\\"b\"", ProcessRunner.Quote("a\"b"));
            Assert.Equal("\"line1 line2\"", ProcessRunner.Quote("line1\nline2"));
        }

        [Fact]
        public void OnlineDesignerModeNormalizesSafelyToNone()
        {
            Settings s = Settings.Parse(new[] { "designerMode = online" }, @"C:\Converter\", is64Bit: true);

            Assert.Equal("none", s.DesignerMode);
            Assert.Equal(string.Empty, s.OnlineDesigner);
        }

        [Fact]
        public void WorkerPreflightCommandEmitsStructuredJsonWithoutSecrets()
        {
            string exe = WorkerExePath();
            Assert.True(File.Exists(exe), "Worker executable not found at " + exe);

            string requestJson = JsonSerializer.Serialize(new CrystalWorkerRequest
            {
                Protocol = 1,
                Command = "preflight",
            }, JsonOptions);

            var psi = new ProcessStartInfo(exe, "--worker")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            using (var proc = Process.Start(psi))
            {
                proc.StandardInput.Write(requestJson);
                proc.StandardInput.Close();
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(30000), "Worker preflight timed out: " + stderr);
                Assert.Equal(0, proc.ExitCode);

                string line = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Single();
                CrystalPreflightReport report = JsonSerializer.Deserialize<CrystalPreflightReport>(line, JsonOptions);
                Assert.NotNull(report);
                Assert.True(report.IsWindows);
                Assert.True(report.WorkerAvailable);
                Assert.NotEmpty(report.Probes);
                Assert.Contains(report.Probes, p => p.Id == "bold-license");
                Assert.Contains(report.Probes, p => p.Id == "crpe32");
                Assert.DoesNotContain("sk-ant-", stdout, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void WorkerConvertWithMissingInputEmitsStructuredEventsAndNeverHangs()
        {
            string exe = WorkerExePath();
            Assert.True(File.Exists(exe), "Worker executable not found at " + exe);

            string requestJson = JsonSerializer.Serialize(new CrystalWorkerRequest
            {
                Protocol = 1,
                Command = "convert",
                InputPath = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".rpt"),
                WorkRoot = Path.Combine(Path.GetTempPath(), "bm-work-" + Guid.NewGuid().ToString("N")),
                OutputRoot = Path.Combine(Path.GetTempPath(), "bm-out-" + Guid.NewGuid().ToString("N")),
                Options = new CrystalWorkerOptions { MarkerStyle = "Visible" },
            }, JsonOptions);

            var psi = new ProcessStartInfo(exe, "--worker")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            using (var proc = Process.Start(psi))
            {
                proc.StandardInput.Write(requestJson);
                proc.StandardInput.Close();
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(30000), "Worker convert timed out: " + stderr);
                Assert.Equal(0, proc.ExitCode);

                List<CrystalWorkerEvent> events = stdout
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => JsonSerializer.Deserialize<CrystalWorkerEvent>(l, JsonOptions))
                    .ToList();

                Assert.Contains(events, e => e.Type == "phase");
                Assert.Contains(events, e => e.Type == "error");
                CrystalWorkerEvent finalEvent = Assert.Single(events, e => e.Type == "result");
                Assert.NotNull(finalEvent.Result);
                Assert.Equal("FAILED", finalEvent.Result.Verdict);
                Assert.False(string.IsNullOrEmpty(finalEvent.Result.BlockReasonCode));
            }
        }

        [Fact]
        public void X86WorkerPreflightAlsoRespondsCleanlyWithValidJson()
        {
            string x86Exe = Path.Combine(WorkerBinDir(), "BoldMigrate.Workers.Crystal.x86.exe");
            Assert.True(File.Exists(x86Exe), "x86 worker executable not found at " + x86Exe);

            string requestJson = JsonSerializer.Serialize(new CrystalWorkerRequest
            {
                Protocol = 1,
                Command = "preflight",
            }, JsonOptions);

            var psi = new ProcessStartInfo(x86Exe, "--worker")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            using (var proc = Process.Start(psi))
            {
                proc.StandardInput.Write(requestJson);
                proc.StandardInput.Close();
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(30000), "x86 worker preflight timed out: " + stderr);
                Assert.Equal(0, proc.ExitCode);

                string line = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Single();
                CrystalPreflightReport report = JsonSerializer.Deserialize<CrystalPreflightReport>(line, JsonOptions);
                Assert.NotNull(report);
                Assert.True(report.IsWindows);
                Assert.True(report.WorkerAvailable);
                Assert.NotEmpty(report.Probes);
            }
        }

        [Fact]
        public void WorkerPreflightCommandStripsLeadingUtf8Bom()
        {
            string exe = WorkerExePath();
            Assert.True(File.Exists(exe), "Worker executable not found at " + exe);

            string requestJson = JsonSerializer.Serialize(new CrystalWorkerRequest
            {
                Protocol = 1,
                Command = "preflight",
            }, JsonOptions);

            var psi = new ProcessStartInfo(exe, "--worker")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            using (var proc = Process.Start(psi))
            {
                byte[] bom = { 0xEF, 0xBB, 0xBF };
                byte[] payload = Encoding.UTF8.GetBytes(requestJson);
                proc.StandardInput.BaseStream.Write(bom, 0, bom.Length);
                proc.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                proc.StandardInput.BaseStream.Flush();
                proc.StandardInput.Close();
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(30000), "Worker preflight with BOM timed out: " + stderr);
                Assert.Equal(0, proc.ExitCode);

                string line = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Single();
                CrystalPreflightReport report = JsonSerializer.Deserialize<CrystalPreflightReport>(line, JsonOptions);
                Assert.NotNull(report);
                Assert.True(report.WorkerAvailable);
                Assert.NotEmpty(report.Probes);
            }
        }
    }
}
