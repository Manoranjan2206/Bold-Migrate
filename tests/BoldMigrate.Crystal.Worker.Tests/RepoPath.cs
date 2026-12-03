using System;
using System.IO;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>Locates the BoldMigrate repository root from the test output directory.</summary>
    internal static class RepoPath
    {
        private const string WorkerProjectRelativePath = @"src\BoldMigrate.Workers.Crystal\BoldMigrate.Workers.Crystal.csproj";

        internal static string ConverterRoot()
        {
            for (var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, WorkerProjectRelativePath)))
                {
                    return directory.FullName;
                }
            }
            throw new DirectoryNotFoundException("No ancestor of '" + AppDomain.CurrentDomain.BaseDirectory + "' holds " + WorkerProjectRelativePath + ".");
        }

        internal static string Combine(params string[] parts) => Path.Combine(ConverterRoot(), Path.Combine(parts));
    }
}
