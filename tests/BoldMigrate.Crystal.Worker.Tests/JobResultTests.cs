using System.Collections.Generic;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// The measured conversion rate (the lowest of the mapping, expression, design and preview shares) and the verdict
    /// rules adopted from RptToRdl Studio: CONVERTED 100%, ACCEPTED nn.n%, NEEDS REVIEW, FAILED.
    /// </summary>
    public class JobResultTests
    {
        /// <summary>A report whose every share is 100%: 100 properties mapped, 4 valid expressions, 10 matching design checks.</summary>
        private static JobResult Perfect()
        {
            var result = new JobResult { Name = "R", RdlFiles = { @"C:\out\R.rdl" } };
            result.Mapping.Add(new MappingRow { Report = "(main)", Rdl = "R.rdl", Properties = 100, Mapped = 100, CodeOk = "yes", BoldCheck = "ok" });
            result.Expressions = new ExpressionReport();
            result.Expressions.Entries.AddRange(Enumerable.Range(0, 4).Select(i => new ExpressionEntry { Expression = "=" + i }));
            result.Design = new DesignComparison();
            result.Design.Checks.AddRange(Enumerable.Range(0, 10).Select(i => new DesignCheck { Ok = true }));
            return result;
        }

        [Fact]
        public void ARateIsShownRoundedDownSoOnlyAFullHundredShowsAsHundred()
        {
            Assert.Equal("100.0%", JobResult.Percent(1));
            Assert.Equal("99.9%", JobResult.Percent(0.99999));
            Assert.Equal("98.0%", JobResult.Percent(0.98));
            Assert.Equal("0.0%", JobResult.Percent(0));
        }

        [Fact]
        public void TheConversionRateIsTheLowestShare()
        {
            JobResult result = Perfect();
            result.Mapping[0].Unmapped = 2;
            result.Mapping[0].Mapped = 98;
            result.Design.Checks[0].Ok = false;

            Assert.Equal(0.98, result.MappingRate, 6);
            Assert.Equal(1, result.ExpressionRate, 6);
            Assert.Equal(0.9, result.DesignRate, 6);
            Assert.Equal(0.9, result.SuccessRate, 6);
        }

        [Fact]
        public void NoEquivalentCountsAgainstTheMappingShareButApproximatedAndNotApplicableDoNot()
        {
            JobResult result = Perfect();
            result.Mapping[0].Mapped = 90;
            result.Mapping[0].Approximated = 5;
            result.Mapping[0].NotApplicable = 4;
            result.Mapping[0].NoEquivalent = 1;

            Assert.Equal(0.99, result.MappingRate, 6);
        }

        [Fact]
        public void ReportCodeThatDoesNotCompileMakesTheExpressionShareZero()
        {
            JobResult result = Perfect();
            result.Mapping[0].CodeOk = "no";

            Assert.Equal(0, result.ExpressionRate);
            Assert.Equal(0, result.SuccessRate);
        }

        [Fact]
        public void TheExpressionShareCountsTheWorseOfBoldsRejectionsAndTheCompileFailures()
        {
            JobResult result = Perfect();
            result.Expressions.Entries[0].Status = "failed";
            result.Mapping[0].ExpressionFailures = 2;

            Assert.Equal(0.5, result.ExpressionRate, 6);
        }

        [Fact]
        public void DesignDrawingsLessAlikeThanTheThresholdCapTheDesignShare()
        {
            JobResult result = Perfect();
            result.DesignImageScore = 0.9;
            result.DesignImagePass = false;

            Assert.Equal(0.9, result.DesignRate, 6);
        }

        [Fact]
        public void AFirstPreviewPageBelowTheThresholdLowersTheRateOnlyWhenCompared()
        {
            JobResult result = Perfect();
            Assert.Equal(1, result.PreviewRate);

            result.PreviewScores.Add(0.8);
            result.PreviewPass = false;

            Assert.Equal(0.8, result.SuccessRate, 6);
            Assert.Contains("preview 80.0%", result.RateDetail, System.StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(0.775, false, "CONVERTED 100%")]
        [InlineData(0.75, false, "CONVERTED 100%")]
        [InlineData(0.749, false, "NEEDS REVIEW")]
        [InlineData(0.699, false, "NEEDS REVIEW")]
        [InlineData(0.99, true, "NEEDS REVIEW")]
        public void AFirstPreviewPageAtLeastTheDefaultThreeQuartersAlikeIsConvertedAtHundredPercent(double score, bool missingPages, string verdict)
        {
            Settings defaults = Settings.Parse(System.Array.Empty<string>(), @"C:\Converter\", is64Bit: true);
            JobResult result = Perfect();
            result.PreviewScores.Add(score);

            bool pass = result.ComparePreview(defaults.PreviewMatch, missingPages);
            result.Decide(defaults.AcceptRate, defaults.DesignTarget);

            Assert.Equal(verdict == "CONVERTED 100%", pass);
            Assert.Equal(verdict, result.Verdict);
            Assert.Equal(pass ? 1 : score, result.PreviewRate, 6);
        }

        [Fact]
        public void EveryCheckPassedIsConvertedAtHundredPercent()
        {
            JobResult result = Perfect();

            result.Decide(95, 98);

            Assert.True(result.Converted);
            Assert.False(result.Accepted);
            Assert.Equal("CONVERTED 100%", result.Verdict);
        }

        [Fact]
        public void BelowHundredWithoutBlockersAtTheAcceptedRateIsAccepted()
        {
            JobResult result = Perfect();
            result.Mapping[0].Mapped = 97;
            result.Mapping[0].Unmapped = 3;
            result.Reasons.Add("mapping is not 100%");

            result.Decide(95, 98);

            Assert.True(result.Accepted);
            Assert.Equal("ACCEPTED 97.0%", result.Verdict);
        }

        [Fact]
        public void ADesignShareBelowTheTargetIsNotAcceptedEvenAboveTheAcceptedRate()
        {
            JobResult result = Perfect();
            result.Design.Checks.AddRange(Enumerable.Range(0, 90).Select(i => new DesignCheck { Ok = true }));
            result.Design.Checks[0].Ok = false;
            result.Design.Checks[1].Ok = false;
            result.Design.Checks[2].Ok = false;
            result.Reasons.Add("design differs");

            result.Decide(95, 98);

            Assert.Equal(0.97, result.SuccessRate, 6);
            Assert.False(result.Accepted);
            Assert.Equal("NEEDS REVIEW", result.Verdict);
            Assert.StartsWith("below the accepted level: conversion rate 97.0% (at least 95% needed), design 97.0% (at least 98% needed)", result.Reasons.Last(), System.StringComparison.Ordinal);
        }

        [Fact]
        public void ACheckThatFailedOutrightNeedsReviewWhateverTheRate()
        {
            JobResult result = Perfect();
            result.Reasons.Add("the Report Designer reported errors for the report");
            result.Blockers.Add("the Report Designer reported errors for the report");

            result.Decide(95, 98);

            Assert.False(result.Accepted);
            Assert.Equal("NEEDS REVIEW", result.Verdict);
            Assert.Single(result.Reasons);
        }

        [Fact]
        public void NoRdlWrittenIsFailed()
        {
            var result = new JobResult { Name = "R" };
            result.Reasons.Add("the converter wrote no RDL");

            result.Decide(95, 98);

            Assert.Equal("FAILED", result.Verdict);
            Assert.Equal(0, result.SuccessRate);
        }

        [Fact]
        public void TheBatchRateIsTheAverageAndAReportWithoutRdlCountsZero()
        {
            var results = new List<JobResult> { Perfect(), new JobResult { Name = "F" } };

            Assert.Equal(0.5, HtmlReport.CoverageRate(results), 6);
            Assert.Equal(0, HtmlReport.CoverageRate(new List<JobResult>()));
        }

        [Fact]
        public void AMappingRowCarriesTheEngineResultAsTheImprovedToolsRunSummaryDid()
        {
            var checks = new RdlCheckResult { Expressions = 7, CodeError = null, BoldChecked = true };
            checks.ExpressionFailures.Add(new RdlExpressionFailure { Location = "Textbox[a]/Value", Error = "BC30451" });
            checks.BoldUnknown.Add("Foo");
            var engine = new RdlResult
            {
                Report = "(main)",
                RdlPath = @"C:\out\4-rdl\Sales.rdl",
                Checks = checks,
                Counts = new Dictionary<MapStatus, int>
                {
                    [MapStatus.Mapped] = 10, [MapStatus.Approximated] = 2, [MapStatus.NotApplicable] = 3, [MapStatus.NoEquivalent] = 1, [MapStatus.Unmapped] = 4,
                },
                FormulaFailures = new List<FormulaFailure>(),
            };

            MappingRow row = MappingRow.From(engine);

            Assert.Equal("Sales.rdl", row.Rdl);
            Assert.Equal("(main)", row.Report);
            Assert.Equal(20, row.Properties);
            Assert.Equal((10, 2, 3, 1, 4), (row.Mapped, row.Approximated, row.NotApplicable, row.NoEquivalent, row.Unmapped));
            Assert.Equal((7, 1), (row.Expressions, row.ExpressionFailures));
            Assert.Equal("yes", row.CodeOk);
            Assert.Equal("1 unknown", row.BoldCheck);

            checks.CodeError = "BC30201";
            checks.BoldError = "load failed";
            Assert.Equal(("no", "fail"), (MappingRow.From(engine).CodeOk, MappingRow.From(engine).BoldCheck));
            checks.BoldChecked = false;
            Assert.Equal("skipped", MappingRow.From(engine).BoldCheck);
        }

        [Fact]
        public void SavedDataPreviewsUseTheEnginesParameterNames()
        {
            // ReportJob.DataMode names a saved-data parameter the way the engine names the RDL parameter.
            Assert.Equal("Start_Date", RdlNames.Parameter("?Start-Date"));
            Assert.Equal("F_2024", RdlNames.Parameter("2024"));
        }
    }
}
