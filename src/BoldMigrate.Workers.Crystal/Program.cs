using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using BoldReports.Convertor.CrystalReportToSSRS;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;

namespace BoldMigrate.Workers.Crystal
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Print-engine recoveries run this executable in an isolated child process before any UI or OTel setup.
            RecoveryHost.ExecutablePath = typeof(Program).Assembly.Location;
            if (RecoveryHost.TryRun(args, out int recoveryCode))
            {
                return recoveryCode;
            }

            if (args != null && args.Contains("--worker", StringComparer.OrdinalIgnoreCase))
            {
                return CrystalWorkerHost.RunWorker();
            }

            return RunCli(args ?? Array.Empty<string>());
        }

        private static int RunCli(string[] args)
        {
            int exitCode = 1;
            using (var activity = OTelLoggerSetup.ActivitySource.StartActivity("CrystalConverter.Main", ActivityKind.Internal))
            {
                OTelLoggerSetup.Initialize();
                try
                {
                    BoldReports.Convertor.CrystalReportToSSRS.Program.PrintLogo();
                    BoldReports.Convertor.CrystalReportToSSRS.Program.EnsureBitnessMatchesCrystalRuntime();
                    BoldReports.Convertor.CrystalReportToSSRS.Program.InitializeLicense();
                    exitCode = BoldReports.Convertor.CrystalReportToSSRS.Program.Run(args);
                }
                catch (CrystalConversionAbortException ex)
                {
                    OTelLogHelper.LogError(ex.Message, ex, nameof(Main));
                    Console.Error.WriteLine("Error [" + ex.ErrorCode + "]: " + ex.Message);
                    exitCode = 1;
                }
                catch (Exception ex)
                {
                    OTelLogHelper.LogError($"Unexpected error during conversion process: {ex.Message}", ex, nameof(Main));
                    Console.Error.WriteLine("Unexpected error: " + CrystalSecretRedactor.RedactSecrets(ex.Message));
                    exitCode = 1;
                }
                finally
                {
                    OTelLoggerSetup.Shutdown();
                }
            }

            if (OwnsConsole())
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to exit...");
                Console.ReadKey(intercept: true);
            }

            return exitCode;
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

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
    }
}
