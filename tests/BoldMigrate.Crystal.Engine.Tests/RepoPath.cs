using System;
using System.IO;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Locates the rpt-to-rdl converter root from the test output directory, so
    /// source-scanning tests do not depend on the working directory the runner
    /// happens to use.
    /// </summary>
    internal static class RepoPath
    {
        private const string EngineProjectRelativePath = @"src\BoldMigrate.Crystal.Engine\BoldMigrate.Crystal.Engine.csproj";

        /// <summary>
        /// Walks up from the test assembly's location until it finds the
        /// repository root, identified by the engine project file.
        /// </summary>
        internal static string ConverterRoot()
        {
            var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);

            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, EngineProjectRelativePath)))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException(
                "Could not locate the repository root (no ancestor of '" +
                AppDomain.CurrentDomain.BaseDirectory + "' contains " + EngineProjectRelativePath + ").");
        }

        /// <summary>Gets the absolute path of the engine source folder.</summary>
        internal static string SourceRoot()
        {
            return Path.Combine(ConverterRoot(), "src", "BoldMigrate.Crystal.Engine");
        }

        /// <summary>Gets the absolute path of the engine project file.</summary>
        internal static string EngineProject()
        {
            return Path.Combine(ConverterRoot(), EngineProjectRelativePath);
        }
    }
}
