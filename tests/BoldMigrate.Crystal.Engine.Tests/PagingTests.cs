using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal's paging options (Section Expert: New Page Before/After, Reset Page Number After, New Page After N Visible
    /// Records) as RDL page breaks, without the Crystal runtime: edited copies of G02 (a SQL Server report with details
    /// and "Page N of M" in its page footer) and G10 (a report header holding a subreport). The pages they give were
    /// checked against the Crystal runtime and in Bold Reports' renderer when the mapping was made.
    /// </summary>
    public class PagingTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        private const string PageNOfM = "=\"Page \" & Globals!PageNumber & \" of \" & Globals!TotalPages";

        /// <summary>Maps an edited copy of a fixture's extraction and returns the main report's RDL.</summary>
        private static XDocument MapEdited(Fixture fixture, Action<XElement> editMainReport)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            editMainReport(xml.Root.Element("MainReport"));
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder }.ConvertXml(copy, fixture.Output, fixture.Name);
            return XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));
        }

        private static XElement Area(XElement report, string kind) =>
            report.Element("ReportItems").Elements("Area").First(a => (string)a.Attribute("kind") == "crAreaSectionKind" + kind);

        /// <summary>Sets a value of the Format object of an area or section.</summary>
        private static void Format(XElement owner, string key, string value) =>
            owner.Elements("Object").Single(o => (string)o.Attribute("key") == "Format").Elements("Value").Single(v => (string)v.Attribute("key") == key).Value = value;

        private static XElement Group(XDocument rdl, string name) => rdl.Descendants(Ns + "Group").Single(g => (string)g.Attribute("Name") == name);

        private static string[] Ledger(Fixture fixture) => File.ReadAllLines(Path.Combine(fixture.Output, fixture.Name + ".mapping.csv"));

        private static string Command(XDocument rdl) => rdl.Descendants(Ns + "CommandText").First().Value;

        /// <summary>The query numbers its rows in Crystal's record order, and the dataset has the column.</summary>
        private static void NumbersItsRows(XDocument rdl)
        {
            Assert.Contains("ROW_NUMBER() OVER (ORDER BY", Command(rdl), StringComparison.Ordinal);
            Assert.Contains("AS \"RptToRdl_Row\"", Command(rdl), StringComparison.Ordinal);
            Assert.Contains(rdl.Descendants(Ns + "Field"), f => (string)f.Attribute("Name") == "RptToRdl_Row");
        }

        private static string PageFooterText(XDocument rdl) =>
            string.Join("|", rdl.Descendants(Ns + "PageFooter").Descendants(Ns + "Value").Select(v => v.Value));

        [Fact]
        public void WithoutPagingOptionsTheQueryHasNoRowNumberAndThePageFooterCountsPages()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument rdl = MapEdited(fixture, report => { });

                Assert.DoesNotContain("RptToRdl_Row", Command(rdl), StringComparison.Ordinal);
                Assert.Contains(PageNOfM, PageFooterText(rdl), StringComparison.Ordinal);
                Assert.Empty(rdl.Descendants(Ns + "PageBreak"));
            }
        }

        [Fact]
        public void NewPageAfterNRecordsGroupsTheRecordsByTheirNumberInTheQuery()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                // "detail paging after 5 record.rpt": New Page After, 5 visible records, Reset Page Number After.
                XDocument rdl = MapEdited(fixture, report =>
                {
                    XElement details = Area(report, "Detail");
                    Format(details, "EnableNewPageAfter", "true");
                    Format(details, "VisibleRecordNumberPerPage", "5");
                    Format(details, "EnableResetPageNumberAfter", "true");
                });

                // Bold Reports does not evaluate RowNumber in a group expression: the query's row number is used.
                XElement pages = Group(rdl, "Details_Pages");
                Assert.Equal("=Ceiling(Fields!RptToRdl_Row.Value / 5)", pages.Descendants(Ns + "GroupExpression").Single().Value);
                XElement pageBreak = pages.Element(Ns + "PageBreak");
                Assert.Equal("Between", pageBreak.Element(Ns + "BreakLocation").Value);
                Assert.Equal("true", pageBreak.Element(Ns + "ResetPageNumber").Value);
                Assert.Contains(pages.Parent.Descendants(Ns + "Group"), g => (string)g.Attribute("Name") == "Details");
                NumbersItsRows(rdl);
                // Page numbers start again after every page: Crystal prints "Page 1 of 1" on each.
                Assert.Contains("=\"Page \" & 1 & \" of \" & 1", PageFooterText(rdl), StringComparison.Ordinal);
                Assert.DoesNotContain("Globals!PageNumber", rdl.ToString(), StringComparison.Ordinal);
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),Area,DetailArea1,Format/VisibleRecordNumberPerPage,5,Mapped,", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void NewPageAfterEachRecordBreaksOnAGroupOfOneRecord()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument rdl = MapEdited(fixture, report => Format(Area(report, "Detail"), "EnableNewPageAfter", "true"));

                // Bold Reports ignores a page break on the details group (it has no group expression).
                XElement records = Group(rdl, "Details_Records");
                Assert.Equal("=Fields!RptToRdl_Row.Value", records.Descendants(Ns + "GroupExpression").Single().Value);
                Assert.Equal("End", records.Element(Ns + "PageBreak").Element(Ns + "BreakLocation").Value);
                Assert.Null(Group(rdl, "Details").Element(Ns + "PageBreak"));
                NumbersItsRows(rdl);
                // No reset: the page footer still counts the pages.
                Assert.Contains(PageNOfM, PageFooterText(rdl), StringComparison.Ordinal);
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),Area,DetailArea1,Format/EnableNewPageAfter,true,Mapped,\"Details_Records/Group", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void ADetailSectionsOwnNewPageBeforeIsKept()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                // Set on the first detail section only, not on the area: the record starts a new page.
                XDocument rdl = MapEdited(fixture, report => Format(Area(report, "Detail").Elements("Section").First(), "EnableNewPageBefore", "true"));

                Assert.Equal("Start", Group(rdl, "Details_Records").Element(Ns + "PageBreak").Element(Ns + "BreakLocation").Value);
                NumbersItsRows(rdl);
            }
        }

        [Theory]
        [InlineData("PageHeader")]
        [InlineData("PageFooter")]
        public void APageBandThatResetsThePageNumberMakesEveryPagePageOneOfOne(string band)
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                // RDL has no page break or reset in a page band: Crystal starts the numbers again after every page band,
                // so every page is page 1 of 1, and the numbers are written as 1.
                XDocument rdl = MapEdited(fixture, report => Format(Area(report, band), "EnableResetPageNumberAfter", "true"));

                Assert.Contains("=\"Page \" & 1 & \" of \" & 1", PageFooterText(rdl), StringComparison.Ordinal);
                Assert.DoesNotContain("Globals!PageNumber", rdl.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("Globals!TotalPages", rdl.ToString(), StringComparison.Ordinal);
                Assert.Empty(rdl.Descendants(Ns + "PageBreak"));
            }
        }

        [Fact]
        public void AReportHeaderThatBreaksAfterAndResetsOwnsPageOne()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                // "report header paging.rpt": New Page After and Reset Page Number After on the report header.
                XDocument rdl = MapEdited(fixture, report =>
                {
                    XElement header = Area(report, "ReportHeader");
                    Format(header, "EnableNewPageAfter", "true");
                    Format(header, "EnableResetPageNumberAfter", "true");
                });

                XElement pageBreak = rdl.Descendants(Ns + "Rectangle").Single(r => (string)r.Attribute("Name") == "ReportHeaderSection1").Element(Ns + "PageBreak");
                Assert.Equal("End", pageBreak.Element(Ns + "BreakLocation").Value);
                Assert.Equal("true", pageBreak.Element(Ns + "ResetPageNumber").Value);
                // Crystal prints no page header or footer on the report header's page.
                Assert.Equal("false", rdl.Descendants(Ns + "PageFooter").Single().Element(Ns + "PrintOnFirstPage").Value);
                Assert.All(rdl.Descendants(Ns + "PageHeader"), h => Assert.Equal("false", h.Element(Ns + "PrintOnFirstPage").Value));
                // The pages after it are numbered from 1.
                Assert.Contains(PageNOfM, PageFooterText(rdl), StringComparison.Ordinal);
            }
        }
    }
}
