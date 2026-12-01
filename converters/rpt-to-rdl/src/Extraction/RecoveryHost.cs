using System;
using System.Threading;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// The print-engine recoveries (cross tabs, chart templates, group name formulas, maps) run crpe32.dll in a child process,
    /// so a crash inside the print engine cannot end the conversion. The child is the host executable started again with
    /// a recovery switch. A host opts in by setting <see cref="ExecutablePath"/> to its own .exe and by passing its
    /// command line to <see cref="TryRun"/> before anything else. Without a host the recoveries are skipped and each is
    /// reported as an extraction error.
    /// </summary>
    public static class RecoveryHost
    {
        /// <summary>
        /// Gets or sets the executable started for a recovery (the host's own .exe, whose bitness matches the Crystal
        /// runtime), or null to skip the recoveries. It must call <see cref="TryRun"/> with its arguments on start.
        /// </summary>
        public static string ExecutablePath { get; set; }

        internal static string Executable =>
            ExecutablePath ?? throw new InvalidOperationException("skipped: no recovery host executable is set (RecoveryHost.ExecutablePath)");

        /// <summary>
        /// Runs a recovery when <paramref name="args"/> is a recovery command line. Returns false (and does nothing) for
        /// any other command line.
        /// </summary>
        /// <param name="args">The host's command-line arguments.</param>
        /// <param name="exitCode">The exit code the host process should return when this method returns true.</param>
        public static bool TryRun(string[] args, out int exitCode)
        {
            exitCode = 0;
            Func<int> child = null;
            if (args?.Length == 3 && args[0] == CrossTabRecovery.ChildSwitch)
            {
                child = () => CrossTabRecovery.Child(args[1], args[2]);
            }
            else if (args?.Length == 4 && args[0] == ChartTemplateRecovery.ChildSwitch)
            {
                child = () => ChartTemplateRecovery.Child(args[1], args[2], args[3]);
            }
            else if (args?.Length == 4 && args[0] == GroupNameRecovery.ChildSwitch)
            {
                child = () => GroupNameRecovery.Child(args[1], args[2], args[3]);
            }
            else if (args?.Length == 4 && args[0] == MapRecovery.ChildSwitch)
            {
                child = () => MapRecovery.Child(args[1], args[2], args[3]);
            }
            if (child == null)
            {
                return false;
            }

            // The extractor's own Main was [STAThread]; the print engine is driven from an STA thread here too.
            int code = 0;
            var thread = new Thread(() => code = child());
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            exitCode = code;
            return true;
        }
    }
}
