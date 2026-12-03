using System;
using System.IO;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Pins what <see cref="CrystalReportToSSRSConverterEngine.ConvertWithResults"/> hands back and writes, through the
    /// mapping half of the pipeline (the extraction half needs the Crystal runtime). The counts are the ones the improved
    /// RptToRdl printed for the same extraction XML.
    /// </summary>
    public class PipelineResultsTests
    {
        [Fact]
        public void TheReportNameNamesTheMainFilesAndEachSubreportNamesItsOwn()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                fixture.Map("Renamed");

                Assert.Equal(
                    new[]
                    {
                        "CountrySummary.rdl", "CustomerOrders.rdl", "Products.rdl",
                        "Renamed.mapping-summary.txt", "Renamed.mapping.csv", "Renamed.rdl",
                    },
                    Directory.GetFiles(fixture.Output).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            }
        }

        [Fact]
        public void WithoutAReportNameTheXmlNameIsUsed()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                fixture.Map();

                Assert.True(File.Exists(Path.Combine(fixture.Output, "G10 Subreports.rdl")));
                Assert.True(File.Exists(Path.Combine(fixture.Output, "Products.rdl")));
            }
        }

        [Fact]
        public void SubreportsAreReferencedByTheFullPathOfTheirRdl()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                fixture.Map("Renamed");

                string main = File.ReadAllText(Path.Combine(fixture.Output, "Renamed.rdl"));
                Assert.Contains(@"<ReportName>C:\T011Golden\Products.rdl</ReportName>", main, StringComparison.Ordinal);
            }
        }

        // report, file, properties, mapped, approximated, not applicable, expressions. T-072: a field only its own table
        // definition names is not selected (4 values of each move from Mapped to NotApplicable): 7, 20, 4 and 7 fields.
        // The report header moves once into the page header (no page-1 copies: 5 fewer expressions, its height no longer
        // shortened), and a formula is written where it is used, not as a calculated field (CustomerOrders: 1 fewer).
        [Theory]
        [InlineData(0, "(main)", "Renamed.rdl", 1406, 948, 1, 457, 14)]
        [InlineData(1, "CountrySummary", "CountrySummary.rdl", 830, 527, 0, 303, 6)]
        [InlineData(2, "CustomerOrders", "CustomerOrders.rdl", 1031, 747, 0, 284, 13)]
        [InlineData(3, "Products", "Products.rdl", 884, 657, 0, 227, 9)]
        public void EachRdlWrittenHasItsLedgerCountsAndCheckResults(
            int index, string report, string file, int properties, int mapped, int approximated, int notApplicable, int expressions)
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                RdlResult result = fixture.Map("Renamed").Results[index];

                Assert.Equal(report, result.Report);
                Assert.Equal(Path.Combine(fixture.Output, file), result.RdlPath);
                Assert.Equal("Renamed", result.Source);
                Assert.Equal(properties, result.Counts.Values.Sum());
                Assert.Equal(mapped, result.Counts[MapStatus.Mapped]);
                Assert.Equal(approximated, result.Counts[MapStatus.Approximated]);
                Assert.Equal(notApplicable, result.Counts[MapStatus.NotApplicable]);
                Assert.Equal(0, result.Counts[MapStatus.NoEquivalent]);
                Assert.Equal(0, result.Counts[MapStatus.Unmapped]);
                Assert.Equal(expressions, result.Checks.Expressions);
                Assert.Empty(result.Checks.ExpressionFailures);
                Assert.Null(result.Checks.CodeError);
                Assert.Empty(result.Checks.DuplicateNames);
                Assert.Empty(result.FormulaFailures);
            }
        }

        [Fact]
        public void TheBoldLoadCheckIsReportedAsSkippedWithoutItsAssembly()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                RdlResult result = fixture.Map().Results[0];

                Assert.False(result.Checks.BoldChecked);
                Assert.Contains("load check skipped", result.Checks.BoldError, StringComparison.Ordinal);
            }
        }
    }
}
