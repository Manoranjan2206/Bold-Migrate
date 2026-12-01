using System;
using System.IO;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Detects whether the running process bitness matches the installed SAP Crystal
    /// Reports runtime by checking the bit-specific GAC folder for the
    /// <c>CrystalDecisions.CrystalReports.Engine</c> assembly.
    /// </summary>
    /// <remarks>
    /// SAP CR runtime layout (observed in the Global Assembly Cache):
    /// <list type="bullet">
    /// <item>32-bit CR runtime installed: <c>CrystalDecisions.CrystalReports.Engine</c>
    /// is registered under <c>%WINDIR%\Microsoft.NET\assembly\GAC_MSIL</c>.</item>
    /// <item>64-bit CR runtime installed: the same engine and the 64-bit
    /// interop assemblies are registered under
    /// <c>%WINDIR%\Microsoft.NET\assembly\GAC_64</c> (with platform-neutral
    /// ones still under <c>GAC_MSIL</c>).</item>
    /// </list>
    /// On a 64-bit Windows, the GAC root path is identical for both 32- and 64-bit
    /// processes; the OS file-system layer hides <c>GAC_64</c> from 32-bit
    /// processes and <c>GAC_32</c> from 64-bit processes. So we always use the
    /// same path and pick the folder name based on the current process bitness.
    /// </remarks>
    partial class Program
    {
        /// <summary>
        /// The Crystal Reports engine assembly whose presence in the bit-specific
        /// GAC folder indicates a matching runtime is installed.
        /// </summary>
        private const string CrystalEngineAssemblyName = "CrystalDecisions.ReportAppServer.ClientDoc";

        /// <summary>
        /// Verifies that the installed SAP Crystal Reports runtime bitness matches
        /// the bitness of the current process. When they do not match, prints a
        /// single concise error line to the console and exits with code 1.
        /// </summary>
        private static void EnsureBitnessMatchesCrystalRuntime()
        {
            string gacFolder = Environment.Is64BitProcess ? "GAC_64" : "GAC_MSIL";
            string gacPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "Microsoft.NET",
                "assembly",
                gacFolder,
                CrystalEngineAssemblyName);

            if (Directory.Exists(gacPath))
                return;

            // The GAC folder matching the current process bitness is missing, so the
            // runtime that is actually installed is for the *opposite* bitness:
            //   - 64-bit process + GAC_64 missing  -> installed runtime is 32-bit
            //   - 32-bit process + GAC_MSIL missing -> installed runtime is 64-bit
            string installedBitness = Environment.Is64BitProcess ? "64-bit" : "32-bit";
            string expectedExe = Environment.Is64BitProcess
                ? "CrystalReportToSSRSConverter.exe"
                : "CrystalReportToSSRSConverter.x86.exe";

            Console.Error.WriteLine(
                "Error: Crystal Reports runtime bit version mismatch.");

            try { Console.Error.Flush(); } catch { /* ignored */ }

            Terminate(1);
        }
    }
}
