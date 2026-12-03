using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Where a run's working files go (snapshots, previews, extraction, checks, report.html, summary.csv). The output
    /// folder is the customer's: it gets only the RDL files and summary.html. The working files of a run live under
    /// %TEMP%\RptToRdl\&lt;run&gt; and each report's are deleted once it is converted; with keepEvidence (for the
    /// development engineer) they are kept in _evidence\ of the output folder instead.
    /// </summary>
    internal static class WorkFolders
    {
        /// <summary>The folder of the output that holds the working files when they are kept.</summary>
        public const string EvidenceFolderName = "_evidence";

        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "RptToRdl");

        /// <summary>The root of this run's working files: _evidence\ of the output, or a new folder under %TEMP%\RptToRdl.</summary>
        public static string Create(Settings settings, string output)
        {
            if (settings.KeepEvidence)
            {
                return Path.Combine(output, EvidenceFolderName);
            }
            DeleteStale();
            string run = Path.Combine(TempRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(run);
            return run;
        }

        /// <summary>Deletes working files that are not kept: a report's folder, or the run's folder at its end.</summary>
        public static void Discard(Settings settings, string folder)
        {
            if (!settings.KeepEvidence && folder != null && IsTemporary(folder))
            {
                Delete(folder);
            }
        }

        /// <summary>Only folders under %TEMP%\RptToRdl are ever deleted here.</summary>
        static bool IsTemporary(string folder) =>
            Path.GetFullPath(folder).StartsWith(TempRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>Runs that ended without cleaning up (stopped, crashed) more than a day ago.</summary>
        static void DeleteStale()
        {
            if (!Directory.Exists(TempRoot))
            {
                return;
            }
            foreach (string run in Directory.GetDirectories(TempRoot).Where(d => Directory.GetLastWriteTime(d) < DateTime.Now.AddDays(-1)))
            {
                Delete(run, 1);
            }
        }

        /// <summary>
        /// Deletes a folder. A tool that has just ended (the designer host, the browser, a virus scanner) can still hold a
        /// file for a moment, so it is tried again; what cannot be deleted stays for the next run's clean-up.
        /// </summary>
        static void Delete(string folder, int attempts = 6)
        {
            for (int attempt = 1; Directory.Exists(folder); attempt++)
            {
                try
                {
                    foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (attempt >= attempts)
                    {
                        return;
                    }
                    Thread.Sleep(300 * attempt);
                }
            }
        }
    }
}
