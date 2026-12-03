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
        /// the bitness of the current process. Throws <see cref="CrystalConversionAbortException"/> when they do not match.
        /// </summary>
        internal static void EnsureBitnessMatchesCrystalRuntime()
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

            string installedBitness = Environment.Is64BitProcess ? "32-bit" : "64-bit";
            string expectedExe = Environment.Is64BitProcess
                ? "BoldMigrate.Workers.Crystal.x86.exe"
                : "BoldMigrate.Workers.Crystal.exe";

            string message = "Crystal Reports runtime bit version mismatch (" + expectedExe + " required for " + installedBitness + " runtime).";
            Console.Error.WriteLine("Error: " + message);
            try { Console.Error.Flush(); } catch { /* ignored */ }

            throw new CrystalConversionAbortException("CR-BITNESS-MISMATCH", message);
        }

        internal static (bool Installed, string Bitness) ProbeCrystalGac()
        {
            string assemblyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "assembly");
            bool gac64 = Directory.Exists(Path.Combine(assemblyRoot, "GAC_64", CrystalEngineAssemblyName));
            bool gacMsil = Directory.Exists(Path.Combine(assemblyRoot, "GAC_MSIL", CrystalEngineAssemblyName));
            bool gac32 = Directory.Exists(Path.Combine(assemblyRoot, "GAC_32", CrystalEngineAssemblyName));

            if (gac64)
            {
                return (true, gac32 ? "x86+x64" : "x64");
            }
            if (gacMsil || gac32)
            {
                return (true, "x86");
            }
            return (false, null);
        }
    }
}
