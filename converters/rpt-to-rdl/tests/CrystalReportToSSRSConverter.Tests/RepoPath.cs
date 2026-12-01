using System;
using System.IO;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>Locates the rpt-to-rdl root (the folder holding src\ and console\) from the test output directory.</summary>
    internal static class RepoPath
    {
        internal static string ConverterRoot()
        {
            for (var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "console", "CrystalReportToSSRSConverter.csproj")))
                {
                    return directory.FullName;
                }
            }
            throw new DirectoryNotFoundException("No ancestor of '" + AppDomain.CurrentDomain.BaseDirectory + "' holds console\\CrystalReportToSSRSConverter.csproj.");
        }

        internal static string Combine(params string[] parts) => Path.Combine(ConverterRoot(), Path.Combine(parts));
    }
}
