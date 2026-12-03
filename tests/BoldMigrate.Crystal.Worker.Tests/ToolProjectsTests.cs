using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// Pins how the tools the console starts are built: Bold and Crystal compile references come from the repository's
    /// version-locked assemblies folder (never a GAC path), Crystal is never copied, and the bitness-bound tools land in
    /// Dependencies\tools\&lt;Platform&gt;\, where the console of that bitness looks for them.
    /// </summary>
    public class ToolProjectsTests
    {
        public static TheoryData<string> ToolProjects => new TheoryData<string>
        {
            @"src\BoldMigrate.Crystal.Tools\CrystalPreview\CrystalPreview.csproj",
            @"src\BoldMigrate.Crystal.Tools\BoldRender\BoldRender.csproj",
            @"src\BoldMigrate.Crystal.Tools\BoldDesignerHost\BoldDesignerHost.csproj",
            @"src\BoldMigrate.Crystal.Tools\AiAssistant\RptToRdlAi.csproj",
        };

        [Theory]
        [MemberData(nameof(ToolProjects))]
        public void EveryAssemblyReferencePointsIntoTheRepositoryAssembliesFolder(string project)
        {
            string path = RepoPath.Combine(project);
            foreach (XElement hint in XDocument.Load(path).Descendants("HintPath"))
            {
                Assert.StartsWith(@"..\..\BoldMigrate.Crystal.Assemblies\", hint.Value, StringComparison.OrdinalIgnoreCase);
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(path), hint.Value)), hint.Value + " does not exist");
            }
        }

        [Fact]
        public void CrystalAssembliesAreReferencedButNeverCopied()
        {
            XElement[] crystal = XDocument.Load(RepoPath.Combine(@"src\BoldMigrate.Crystal.Tools\CrystalPreview\CrystalPreview.csproj")).Descendants("Reference")
                .Where(r => ((string)r.Attribute("Include")).StartsWith("CrystalDecisions.", StringComparison.Ordinal)).ToArray();

            Assert.NotEmpty(crystal);
            Assert.All(crystal, r => Assert.Equal("false", (string)r.Element("Private")));
        }

        [Theory]
        [InlineData(@"src\BoldMigrate.Crystal.Tools\CrystalPreview\CrystalPreview.csproj", @"Dependencies\tools\$(Platform)\CrystalPreview\", true)]
        [InlineData(@"src\BoldMigrate.Crystal.Tools\BoldRender\BoldRender.csproj", @"Dependencies\tools\$(Platform)\BoldRender\", true)]
        [InlineData(@"src\BoldMigrate.Crystal.Tools\BoldDesignerHost\BoldDesignerHost.csproj", @"Dependencies\tools\BoldDesignerHost\", false)]
        [InlineData(@"src\BoldMigrate.Crystal.Tools\AiAssistant\RptToRdlAi.csproj", @"Dependencies\tools\AiAssistant\", false)]
        public void ToolsBuildIntoTheConsoleDependenciesFolder(string project, string folder, bool perPlatform)
        {
            XDocument document = XDocument.Load(RepoPath.Combine(project));
            string output = document.Descendants("OutputPath").Single().Value;

            Assert.EndsWith(@"BoldMigrate.Workers.Crystal\bin\$(Configuration)\" + folder, output, StringComparison.Ordinal);
            if (perPlatform)
            {
                Assert.Equal("x64;x86", document.Descendants("Platforms").Single().Value);
            }
        }

        [Fact]
        public void TheAiAssistantIsRptToRdlAiOnDotNet8()
        {
            XDocument document = XDocument.Load(RepoPath.Combine(@"src\BoldMigrate.Crystal.Tools\AiAssistant\RptToRdlAi.csproj"));

            Assert.Equal("RptToRdlAi", document.Descendants("AssemblyName").Single().Value);
            Assert.Equal("net8.0", document.Descendants("TargetFramework").Single().Value);
            Assert.Equal("13.3.0", (string)document.Descendants("PackageReference").Single(p => (string)p.Attribute("Include") == "Anthropic").Attribute("Version"));
        }
    }
}
