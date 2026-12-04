using System;
using System.IO;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>Defaults and parsing of Dependencies\studio.settings.ini (Settings.Parse).</summary>
    public class SettingsTests
    {
        private const string Home = @"C:\Converter\";

        private static readonly string[] Written =
        {
            "# a comment = not a value",
            "  TimeoutSeconds   =  120 ",
            "previewMatch = 0.85",
            "acceptRate = 97.5",
            "designerMode = HOST",
            "comparePreview = always",
            "previewPages = 0",
            @"crystalPreview = D:\Tools\CrystalPreview.exe",
            @"dataFolders = data ; D:\Csv ;",
            "designerSeconds = not a number",
        };

        private static readonly string[] WithVariable = { @"browser = %WINDIR%\browser.exe" };

        [Fact]
        public void AnEmptyFileGivesTheDefaults()
        {
            Settings s = Settings.Parse(Array.Empty<string>(), Home, is64Bit: true);

            Assert.Equal((90, 600, 5, 4, 2), (s.DesignerSeconds, s.TimeoutSeconds, s.ExpressionLoops, s.PreviewRadius, s.PreviewPages));
            Assert.Equal((0.75, 0.96, 95d, 98d), (s.PreviewMatch, s.DesignImageMatch, s.AcceptRate, s.DesignTarget));
            Assert.Equal(("auto", "auto"), (s.ComparePreview, s.DesignerMode));
            Assert.Equal(string.Empty, s.OnlineDesigner);
            Assert.Null(s.Browser);
            Assert.Empty(s.DataFolders);
        }

        [Theory]
        [InlineData(true, "x64")]
        [InlineData(false, "x86")]
        public void TheToolsOfTheProcessBitnessAreUsed(bool is64Bit, string folder)
        {
            Settings s = Settings.Parse(Array.Empty<string>(), Home, is64Bit);

            Assert.Equal(Home + @"Dependencies\tools\" + folder + @"\CrystalPreview\CrystalPreview.exe", s.CrystalPreview);
            Assert.Equal(Home + @"Dependencies\tools\" + folder + @"\BoldRender\BoldRender.exe", s.BoldRender);
            Assert.Equal(Home + @"Dependencies\tools\BoldDesignerHost\BoldDesignerHost.exe", s.BoldHost);
        }

        [Fact]
        public void ValuesAreReadWithCommentsSpacesAnyKeyCaseAndInvariantNumbers()
        {
            Settings s = Settings.Parse(Written, Home, is64Bit: true);

            Assert.Equal(120, s.TimeoutSeconds);
            Assert.Equal(0.85, s.PreviewMatch);
            Assert.Equal(97.5, s.AcceptRate);
            Assert.Equal("host", s.DesignerMode);
            Assert.Equal("true", s.ComparePreview);
            Assert.Equal(1, s.PreviewPages);
            Assert.Equal(@"D:\Tools\CrystalPreview.exe", s.CrystalPreview);
            Assert.Equal(new[] { Home + "data", @"D:\Csv" }, s.DataFolders);
            Assert.Equal(90, s.DesignerSeconds);
        }

        [Theory]
        [InlineData("true", "true")]
        [InlineData("always", "true")]
        [InlineData("False", "false")]
        [InlineData("never", "false")]
        [InlineData("auto", "auto")]
        [InlineData("sometimes", "auto")]
        public void ComparePreviewIsAutoTrueOrFalse(string written, string read)
        {
            Assert.Equal(read, Settings.Parse(new[] { "comparePreview = " + written }, Home, true).ComparePreview);
        }

        [Fact]
        public void EnvironmentVariablesInValuesAreExpanded()
        {
            Settings s = Settings.Parse(WithVariable, Home, true);

            Assert.Equal(Environment.GetEnvironmentVariable("WINDIR") + @"\browser.exe", s.Browser);
        }

        [Fact]
        public void TheShippedSettingsFileStatesTheDefaults()
        {
            string[] shipped = File.ReadAllLines(RepoPath.Combine("src", "BoldMigrate.Workers.Crystal", "studio.settings.ini"));
            Settings file = Settings.Parse(shipped, Home, true), defaults = Settings.Parse(Array.Empty<string>(), Home, true);

            Assert.Equal(
                (defaults.CrystalPreview, defaults.BoldRender, defaults.BoldHost, defaults.Designer, defaults.DesignerMode, defaults.OnlineDesigner, defaults.Browser),
                (file.CrystalPreview, file.BoldRender, file.BoldHost, file.Designer, file.DesignerMode, file.OnlineDesigner, file.Browser));
            Assert.Equal(
                (defaults.DesignerSeconds, defaults.TimeoutSeconds, defaults.ExpressionLoops, defaults.PreviewRadius, defaults.PreviewPages, defaults.ComparePreview),
                (file.DesignerSeconds, file.TimeoutSeconds, file.ExpressionLoops, file.PreviewRadius, file.PreviewPages, file.ComparePreview));
            Assert.Equal(
                (defaults.PreviewMatch, defaults.DesignImageMatch, defaults.AcceptRate, defaults.DesignTarget),
                (file.PreviewMatch, file.DesignImageMatch, file.AcceptRate, file.DesignTarget));
            Assert.Empty(file.DataFolders);
            Assert.Equal(
                (defaults.AiAssistant, defaults.AiModel, defaults.AiAttempts, defaults.AiStall, defaults.AiEffort, defaults.AiWebSearch, defaults.AiImages),
                (file.AiAssistant, file.AiModel, file.AiAttempts, file.AiStall, file.AiEffort, file.AiWebSearch, file.AiImages));
            Assert.Equal((defaults.AiDocumentChars, defaults.AiMaxTokens, defaults.AiSeconds), (file.AiDocumentChars, file.AiMaxTokens, file.AiSeconds));
        }

        [Fact]
        public void TheAiAssistantDefaultsAreTheImprovedTools()
        {
            Settings s = Settings.Parse(Array.Empty<string>(), Home, is64Bit: false);

            Assert.Equal(Home + @"Dependencies\tools\AiAssistant\RptToRdlAi.exe", s.AiAssistant);
            // The repair loop is bounded now: 0 meant "unlimited" and cost an unbounded tail on reports
            // that were never going to improve.
            Assert.Equal(("claude-opus-5-5", 3, 3, "high"), (s.AiModel, s.AiAttempts, s.AiStall, s.AiEffort));
            Assert.Equal((900, "full"), (s.AiBudgetSeconds, s.Evidence));
            Assert.Equal((true, true), (s.AiWebSearch, s.AiImages));
            Assert.Equal((900000, 64000, 1800), (s.AiDocumentChars, s.AiMaxTokens, s.AiSeconds));
            Assert.Equal((false, null, false), (s.AiOff, s.AiKey, s.AiOn));
        }

        [Fact]
        public void AiValuesAreReadAndKeptInRange()
        {
            Settings s = Settings.Parse(new[]
            {
                "aiModel = claude-sonnet-5-5", "AIATTEMPTS = -2", "aiStall = 0", "aiEffort = XHigh", "aiWebSearch = FALSE", "aiImages = false",
                "aiDocumentChars = 10", "aiMaxTokens = 100", "aiSeconds = 5", @"aiAssistant = D:\Ai\RptToRdlAi.exe",
            }, Home, true);

            // A negative attempt count is the old "unlimited" sentinel, which now reads as the default.
            Assert.Equal(("claude-sonnet-5-5", 3, 1, "xhigh"), (s.AiModel, s.AiAttempts, s.AiStall, s.AiEffort));
            Assert.Equal((false, false), (s.AiWebSearch, s.AiImages));
            Assert.Equal((50000, 4000, 60), (s.AiDocumentChars, s.AiMaxTokens, s.AiSeconds));
            Assert.Equal(@"D:\Ai\RptToRdlAi.exe", s.AiAssistant);
        }

        [Theory]
        [InlineData("max", "max")]
        [InlineData("Medium", "medium")]
        [InlineData("extreme", "high")]
        public void AiEffortIsOneOfTheModelsLevels(string written, string read)
        {
            Assert.Equal(read, Settings.Parse(new[] { "aiEffort = " + written }, Home, true).AiEffort);
        }

        [Theory]
        [InlineData("sk-ant-example-0000000000000000000000000000", false, true)]
        [InlineData("sk-ant-example-0000000000000000000000000000", true, false)]
        [InlineData(null, false, false)]
        [InlineData("", false, false)]
        public void TheAiIsOnOnlyWithAKeyAndWithoutNoAi(string key, bool off, bool on)
        {
            Settings s = Settings.Parse(Array.Empty<string>(), Home, true);
            s.AiKey = key;
            s.AiOff = off;

            Assert.Equal(on, s.AiOn);
        }
    }
}
