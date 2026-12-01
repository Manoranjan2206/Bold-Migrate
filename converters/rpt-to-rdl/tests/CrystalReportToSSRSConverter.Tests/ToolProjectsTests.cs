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
            @"tools\CrystalPreview\CrystalPreview.csproj",
            @"tools\BoldRender\BoldRender.csproj",
            @"tools\BoldDesignerHost\BoldDesignerHost.csproj",
            @"tools\AiAssistant\RptToRdlAi.csproj",
        };

        [Theory]
        [MemberData(nameof(ToolProjects))]
        public void EveryAssemblyReferencePointsIntoTheRepositoryAssembliesFolder(string project)
        {
            string path = RepoPath.Combine(project);
            foreach (XElement hint in XDocument.Load(path).Descendants("HintPath"))
            {
                Assert.StartsWith(@"..\..\assemblies\", hint.Value, StringComparison.OrdinalIgnoreCase);
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(path), hint.Value)), hint.Value + " does not exist");
            }
        }

        [Fact]
        public void CrystalAssembliesAreReferencedButNeverCopied()
        {
            XElement[] crystal = XDocument.Load(RepoPath.Combine(@"tools\CrystalPreview\CrystalPreview.csproj")).Descendants("Reference")
                .Where(r => ((string)r.Attribute("Include")).StartsWith("CrystalDecisions.", StringComparison.Ordinal)).ToArray();

            Assert.NotEmpty(crystal);
            Assert.All(crystal, r => Assert.Equal("false", (string)r.Element("Private")));
        }

        [Theory]
        [InlineData(@"tools\CrystalPreview\CrystalPreview.csproj", @"Dependencies\tools\$(Platform)\CrystalPreview\", true)]
        [InlineData(@"tools\BoldRender\BoldRender.csproj", @"Dependencies\tools\$(Platform)\BoldRender\", true)]
        [InlineData(@"tools\BoldDesignerHost\BoldDesignerHost.csproj", @"Dependencies\tools\BoldDesignerHost\", false)]
        [InlineData(@"tools\AiAssistant\RptToRdlAi.csproj", @"Dependencies\tools\AiAssistant\", false)]
        public void ToolsBuildIntoTheConsoleDependenciesFolder(string project, string folder, bool perPlatform)
        {
            XDocument document = XDocument.Load(RepoPath.Combine(project));
            string output = document.Descendants("OutputPath").Single().Value;

            Assert.EndsWith(@"console\bin\$(Configuration)\" + folder, output, StringComparison.Ordinal);
            if (perPlatform)
            {
                Assert.Equal("x64;x86", document.Descendants("Platforms").Single().Value);
            }
        }

        [Fact]
        public void TheAiAssistantIsRptToRdlAiOnDotNet8()
        {
            XDocument document = XDocument.Load(RepoPath.Combine(@"tools\AiAssistant\RptToRdlAi.csproj"));

            Assert.Equal("RptToRdlAi", document.Descendants("AssemblyName").Single().Value);
            Assert.Equal("net8.0", document.Descendants("TargetFramework").Single().Value);
            Assert.Equal("13.3.0", (string)document.Descendants("PackageReference").Single(p => (string)p.Attribute("Include") == "Anthropic").Attribute("Version"));
        }
    }
}
