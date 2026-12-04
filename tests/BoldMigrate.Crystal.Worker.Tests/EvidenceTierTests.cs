using System;
using System.Collections.Generic;
using BoldReports.Convertor.CrystalReportToSSRS;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// Evidence tiers let a large estate convert fast and be proved afterwards. The rule the tiers have to
    /// honour is that a dropped measurement is recorded as absent, never as a zero that reads like a failure:
    /// "none" skips the drawing comparison, so the score must stay at the -1 that means "not measured".
    /// </summary>
    public class EvidenceTierTests
    {
        static Settings Parse(params string[] lines) =>
            Settings.Parse(new List<string>(lines), AppDomain.CurrentDomain.BaseDirectory, true);

        [Theory]
        [InlineData("full", "full")]
        [InlineData("FULL", "full")]
        [InlineData("essential", "essential")]
        [InlineData("none", "none")]
        public void AKnownTierIsKeptWhateverItsCasing(string written, string expected) =>
            Assert.Equal(expected, Settings.NormalizeEvidence(written));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("some")]
        [InlineData("minimal")]
        public void AnUnreadableTierFallsBackToTheCompleteOne(string written) =>
            // The safe direction is more evidence, not less: an operator who mistypes the setting must not
            // silently lose the previews their sign-off depends on.
            Assert.Equal("full", Settings.NormalizeEvidence(written));

        [Fact]
        public void FullIsTheDefaultWhenTheSettingIsAbsent()
        {
            Settings settings = Parse("aiAttempts=3");
            Assert.Equal("full", settings.Evidence);
            Assert.True(settings.FullEvidence);
            Assert.True(settings.CompareDesignImages);
        }

        [Fact]
        public void EssentialDropsThePreviewsAndKeepsTheDesignComparison()
        {
            Settings settings = Parse("evidence=essential");
            Assert.False(settings.FullEvidence);
            // The design comparison is in-process and near-free; it is what decides the design rate, so
            // dropping it would change a retained metric rather than an optional one.
            Assert.True(settings.CompareDesignImages);
        }

        [Fact]
        public void NoneAlsoDropsTheDrawingComparison()
        {
            Settings settings = Parse("evidence=none");
            Assert.False(settings.FullEvidence);
            Assert.False(settings.CompareDesignImages);
        }

        [Fact]
        public void AiAttemptsAreBoundedSoTheRepairLoopEnds()
        {
            // 0 used to mean "unlimited", which paired badly with a host that kills the worker at 630 s and
            // then discarded the best attempt it already had.
            Assert.Equal(3, Parse("aiAttempts=0").AiAttempts);
            Assert.Equal(3, Parse("aiAttempts=-4").AiAttempts);
            Assert.Equal(10, Parse("aiAttempts=99").AiAttempts);
            Assert.Equal(5, Parse("aiAttempts=5").AiAttempts);
        }

        [Fact]
        public void TheAiBudgetIsBoundedTheSameWay()
        {
            Assert.Equal(900, Parse("aiBudgetSeconds=0").AiBudgetSeconds);
            Assert.Equal(3600, Parse("aiBudgetSeconds=100000").AiBudgetSeconds);
            Assert.Equal(120, Parse("aiBudgetSeconds=120").AiBudgetSeconds);
        }

        [Fact]
        public void TheBudgetAndTheAttemptCountAreIndependent()
        {
            Settings settings = Parse("aiAttempts=10", "aiBudgetSeconds=60");
            Assert.Equal(10, settings.AiAttempts);
            Assert.Equal(60, settings.AiBudgetSeconds);
        }
    }
}
