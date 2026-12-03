using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Pins the shape of the engine after the old builders were replaced: no builder tree, no limitation catalog, and an
    /// AnyCPU library with no compile-time Crystal reference (the runtime is loaded from the GAC by reflection, so the
    /// same engine serves the x86 and the x64 console).
    /// </summary>
    public class EngineSourceTests
    {
        [Fact]
        public void TheOldBuilderTreeIsGone()
        {
            Assert.False(Directory.Exists(Path.Combine(RepoPath.SourceRoot(), "reports")));
        }

        [Fact]
        public void NoEngineSourceMentionsTheLimitationCatalog()
        {
            string[] mentions = Directory.GetFiles(RepoPath.SourceRoot(), "*", SearchOption.AllDirectories)
                .Where(f => !IsBuildOutput(f))
                .Where(f => File.ReadAllText(f).IndexOf("limitations.json", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();

            Assert.Empty(mentions);
        }

        [Fact]
        public void TheEngineIsAnAnyCpuLibraryWithoutCompileTimeCrystalReferences()
        {
            XDocument project = XDocument.Load(RepoPath.EngineProject());

            Assert.Empty(project.Descendants("PlatformTarget"));
            Assert.DoesNotContain(project.Descendants("Reference"), r => ((string)r.Attribute("Include") ?? string.Empty).StartsWith("CrystalDecisions", StringComparison.Ordinal));
        }

        private static bool IsBuildOutput(string path)
        {
            string relative = path.Substring(RepoPath.SourceRoot().Length).TrimStart(Path.DirectorySeparatorChar);
            return relative.StartsWith(@"bin\", StringComparison.OrdinalIgnoreCase) || relative.StartsWith(@"obj\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
