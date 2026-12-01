using System.IO;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Design;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// The design comparison of phase 8 on two fixture design models: a Crystal design and its RDL design, object by object
    /// (position within 1/96 inch, font, colours, borders, alignment, text, suppression); a difference the mapping ledger
    /// records as an approximation is documented, not unexplained.
    /// </summary>
    public class DesignComparisonTests
    {
        private static DesignModel Crystal() => new DesignModel
        {
            Bands =
            {
                new DesignBand
                {
                    Name = "ReportHeaderSection1", Height = 720,
                    Items =
                    {
                        new DesignItem { Name = "Title", Kind = "Text", Left = 0, Top = 0, Width = 2880, Height = 300, Text = "Sales", Bold = true, FontSize = 14 },
                        new DesignItem { Name = "Rule", Kind = "Line", Left = 0, Top = 400, Width = 2880, Height = 20, BorderTop = "Solid" },
                    },
                },
                new DesignBand { Name = "PageHeaderSection1", Height = 300, Suppressed = true },
            },
        };

        /// <summary>The RDL design: Title 10 twips to the right (within tolerance), not bold; the suppressed band not written.</summary>
        private static DesignModel Rdl() => new DesignModel
        {
            Bands =
            {
                new DesignBand
                {
                    Name = "ReportHeaderSection1", Height = 720,
                    Items =
                    {
                        new DesignItem { Name = "Title", Kind = "Text", Left = 10, Top = 0, Width = 2880, Height = 300, Text = "Sales", Bold = false, FontSize = 14 },
                        new DesignItem { Name = "Rule", Kind = "Line", Left = 0, Top = 400, Width = 2880, Height = 20, BorderTop = "Solid" },
                    },
                },
            },
        };

        [Fact]
        public void AnUnexplainedDifferenceFailsTheDesign()
        {
            DesignComparison result = DesignComparer.Compare(Crystal(), Rdl(), new Ledger());

            DesignCheck bold = Assert.Single(result.Checks, c => !c.Ok);
            Assert.Equal(("Title", "bold", "yes", "no"), (bold.Item, bold.Attribute, bold.Crystal, bold.Rdl));
            Assert.False(bold.Documented);
            Assert.Equal(1, result.Unexplained);
            Assert.False(result.Pass);
            Assert.Equal((double)(result.Total - 1) / result.Total, result.Score, 6);
        }

        [Fact]
        public void PositionsWithinAFifteenthOfAPointMatchAndASuppressedSectionNeedNotBeWritten()
        {
            DesignComparison result = DesignComparer.Compare(Crystal(), Rdl(), new Ledger());

            Assert.True(result.Checks.Single(c => c.Item == "Title" && c.Attribute == "left").Ok);
            DesignCheck section = result.Checks.Single(c => c.Band == "PageHeaderSection1");
            Assert.Equal(("present", "suppressed", "no", true), (section.Attribute, section.Crystal, section.Rdl, section.Ok));
        }

        [Fact]
        public void ADifferenceTheLedgerRecordsAsAnApproximationIsDocumented()
        {
            var ledger = new Ledger();
            ledger.Rows.Add(new Ledger.Row { Report = "(main)", Element = "ReportItem", Name = "Title", Property = "FontColor/Font/Bold", Status = "Approximated", Note = "no bold face" });

            DesignComparison result = DesignComparer.Compare(Crystal(), Rdl(), ledger);

            DesignCheck bold = result.Checks.Single(c => !c.Ok);
            Assert.True(bold.Documented);
            Assert.Equal("FontColor/Font/Bold: no bold face", bold.Note);
            Assert.Equal((1, 0), (result.Documented, result.Unexplained));
            Assert.True(result.Pass);
        }

        [Fact]
        public void AnAttributeTheRdlSetsByAnExpressionMatches()
        {
            DesignModel rdl = Rdl();
            rdl.Bands[0].Items[0].ByFormula.Add("bold");

            DesignComparison result = DesignComparer.Compare(Crystal(), rdl, new Ledger());

            Assert.True(result.Pass);
            Assert.Equal("(by formula)", result.Checks.Single(c => c.Item == "Title" && c.Attribute == "bold").Rdl);
        }

        [Fact]
        public void AnObjectMissingFromTheRdlIsADifference()
        {
            DesignModel rdl = Rdl();
            rdl.Bands[0].Items.RemoveAt(1);

            DesignComparison result = DesignComparer.Compare(Crystal(), rdl, new Ledger());

            Assert.Contains(result.Checks, c => c.Item == "Rule" && c.Attribute == "present" && !c.Ok && c.Rdl == "missing");
        }

        [Fact]
        public void TheEngineFixtureG01ComparesWithItsGoldenRdl()
        {
            // The engine tests' extraction of "G01 Report Items" and the RDL the improved tool writes for it (the golden the
            // port is pinned to). No mapping ledger is checked in for it, so no difference counts as documented here.
            string fixture = RepoPath.Combine("tests", "CrystalReportToSSRSConverterEngine.Tests", "Fixtures", "G01 Report Items");
            DesignModel crystal = CrystalDesignReader.Read(Path.Combine(fixture, "G01 Report Items.report.xml"));
            DesignModel rdl = RdlDesignReader.Read(Path.Combine(fixture, "golden", "G01 Report Items.rdl"), crystal);

            DesignComparison result = DesignComparer.Compare(crystal, rdl, Ledger.Load(Path.Combine(fixture, "none.mapping.csv")));

            // Pinned from the current readers and comparer (characterization, not an independent expectation). The report
            // header now moves whole into the RDL page header, so the embedded picture keeps Crystal's height (it was
            // shortened to 0.528in at the page header band's edge).
            Assert.Equal((1008, 0), (result.Total, result.Unexplained));
            DesignCheck picture = result.Checks.Single(c => c.Item == "Picture1" && c.Attribute == "height");
            Assert.True(picture.Ok);
            Assert.Equal(("0.600in", "0.600in"), (picture.Crystal, picture.Rdl));
        }
    }
}
