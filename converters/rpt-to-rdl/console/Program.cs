using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Entry point for the console application and program orchestration.
    /// </summary>
    partial class Program
    {
        /// <summary>
        /// Initializes application telemetry and starts the conversion workflow.
        /// </summary>
        /// <param name="args">Command-line arguments passed to the application.</param>
        [STAThread]
        static void Main(string[] args)
        {
            // The engine runs Crystal's print engine (cross tabs, chart templates, group names) in a child process: this
            // executable started again with a recovery switch. That child only recovers: no bitness check, no license.
            if (RecoveryHost.TryRun(args, out int recoveryExitCode))
            {
                Environment.Exit(recoveryExitCode);
            }
            RecoveryHost.ExecutablePath = Assembly.GetEntryAssembly().Location;

            // Verify that the running executable bitness matches the installed
            // SAP Crystal Reports runtime BEFORE we touch the license, telemetry,
            // or the report engine. A mismatch here would otherwise surface as a
            // confusing native DLL error deep inside the conversion call.
            // The helper writes a friendly message to the console and exits with
            // code 1 when the bits do not match.
            EnsureBitnessMatchesCrystalRuntime();

            // The logo, then the setup block: the license line first (InitializeLicense), the AI assistant's line later (Run).
            Console.OutputEncoding = Encoding.UTF8;
            ConsoleUi.FitWindow();
            PrintLogo();
            InitializeLicense();

            // Initialize OpenTelemetry logging at startup
            OTelLoggerSetup.Initialize();

            using (var activity = OTelLoggerSetup.ActivitySource.StartActivity("CrystalReportToSSRSConverterEngine"))
            {
                int exitCode = 0;

                try
                {
                    exitCode = Run(args);
                }
                catch (Exception ex)
                {
                    OTelLogHelper.LogError("Application error: " + ex.Message, ex, nameof(Main));
                    exitCode = 1;
                }
                finally
                {
                    OTelLoggerSetup.Shutdown();
                }

                Terminate(exitCode);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

        /// <summary>
        /// Whether this program owns its console window (it was started by double-clicking, not from a terminal): the
        /// window closes when the program ends, so a message it printed would vanish unread.
        /// </summary>
        private static bool OwnsConsole()
        {
            try
            {
                return !Console.IsInputRedirected && GetConsoleProcessList(new uint[4], 4) <= 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Terminates the application, pausing for a key press only when the console window would close with it.
        /// </summary>
        /// <param name="exitCode">The exit code to return to the operating system.</param>
        private static void Terminate(int exitCode)
        {
            if (OwnsConsole())
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to exit...");
                Console.ReadKey(intercept: true);
            }

            Environment.Exit(exitCode);
        }
    }
}
