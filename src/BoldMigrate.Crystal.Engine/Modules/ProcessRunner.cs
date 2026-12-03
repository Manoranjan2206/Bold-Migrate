using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>Runs a tool with a time limit and collects its output.</summary>
    internal static class ProcessRunner
    {
        internal sealed class Run
        {
            public int ExitCode;
            public bool TimedOut;
            public string Output;
            public double Seconds;
        }

        /// <param name="environment">Variables set for this process only (a key the other tools must not see).</param>
        public static Run Start(string exe, string arguments, int timeoutSeconds, string workingDirectory = null, IDictionary<string, string> environment = null)
        {
            var output = new StringBuilder();
            var info = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (KeyValuePair<string, string> variable in environment ?? new Dictionary<string, string>())
            {
                info.EnvironmentVariables[variable.Key] = variable.Value;
            }
            var clock = Stopwatch.StartNew();
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                bool done = process.WaitForExit(timeoutSeconds * 1000);
                if (!done)
                {
                    Kill(process.Id);
                }
                else
                {
                    process.WaitForExit();
                }
                lock (output)
                {
                    return new Run { ExitCode = done ? process.ExitCode : -1, TimedOut = !done, Output = output.ToString(), Seconds = clock.Elapsed.TotalSeconds };
                }
            }
        }

        /// <summary>Ends a process and the processes it started.</summary>
        public static void Kill(int pid)
        {
            try
            {
                using (Process taskkill = Process.Start(new ProcessStartInfo("taskkill", "/PID " + pid + " /T /F") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    taskkill?.WaitForExit(15000);
                }
            }
            catch
            {
                // Already gone.
            }
        }

        public static string Quote(string path)
        {
            if (path == null)
            {
                return "\"\"";
            }

            string clean = path.Replace("\0", string.Empty).Replace("\r", " ").Replace("\n", " ");
            var sb = new StringBuilder(clean.Length + 4);
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in clean)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1).Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
