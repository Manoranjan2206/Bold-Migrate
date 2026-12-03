using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Suppressed sections and subreport file names (T-071), without the Crystal runtime. The fixture is the extraction
    /// of the user's "District Activity Report" cut down to three of its eleven subreports, each imported from a .rpt:
    /// Citation_Location_Totals (both report header sections suppressed, holding StartDate1, EndDate1, Text5, Text2 and
    /// Text16; the objects of its group sections are removed), Total Court Docs and Wants_Unserved.rpt (report footer
    /// suppressed, holding Text14, Text15 and District1). The data source, user and folder names are replaced.
    /// </summary>
    public class DistrictSubreportsTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "District Subreports";

        private static XDocument Rdl(Fixture fixture, string file) => XDocument.Load(Path.Combine(fixture.Output, file + ".rdl"));

        private static XElement Named(XDocument rdl, string name) => rdl.Descendants().Single(e => (string)e.Attribute("Name") == name);

        private static string Section(XElement row) => (string)row.Descendants(Ns + "Rectangle").First().Attribute("Name");

        /// <summary>The data table's rows with the member above each: hidden (by it or a parent member), and static at the top level.</summary>
        private static List<(XElement row, bool hidden, bool topLevel)> Rows(XElement tablix)
        {
            var leaves = new List<(bool hidden, bool topLevel)>();
            void Walk(XElement members, bool hidden, bool top)
            {
                foreach (XElement member in members.Elements(Ns + "TablixMember"))
                {
                    bool h = hidden || (string)member.Element(Ns + "Visibility")?.Element(Ns + "Hidden") == "true";
                    XElement children = member.Element(Ns + "TablixMembers");
                    if (children == null)
                        leaves.Add((h, top && member.Element(Ns + "Group") == null));
                    else
                        Walk(children, h, false);
                }
            }
            Walk(tablix.Element(Ns + "TablixRowHierarchy").Element(Ns + "TablixMembers"), false, true);
            List<XElement> rows = tablix.Element(Ns + "TablixBody").Element(Ns + "TablixRows").Elements(Ns + "TablixRow").ToList();
            Assert.Equal(rows.Count, leaves.Count);
            return rows.Zip(leaves, (r, l) => (r, l.hidden, l.topLevel)).ToList();
        }

        /// <summary>Maps an edited copy of a fixture's extraction (the subreport folder is the output folder).</summary>
        private static Pipeline MapEdited(Fixture fixture, Action<XDocument> edit, string reportName = null)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            edit(xml);
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null);
            pipeline.ConvertXml(copy, fixture.Output, reportName ?? fixture.Name);
            return pipeline;
        }

        private static IEnumerable<XElement> Values(XDocument xml, string key, string value) =>
            xml.Descendants("Value").Where(v => (string)v.Attribute("key") == key && v.Value == value);

        private static string[] Ledger(Fixture fixture, string report) => File.ReadAllLines(Path.Combine(fixture.Output, report + ".mapping.csv"));

        // ----- Suppressed sections: present and hidden ---------------------------------------------------------------

        [Fact]
        public void SuppressedReportHeaderSectionsAreHiddenRowsAtTheTopOfTheDataTable()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture, "Citation_Location_Totals");
                var rows = Rows(Named(rdl, "Subreport_Data"));

                Assert.Equal("ReportHeaderSection1", Section(rows[0].row));
                Assert.Equal("ReportHeaderSection2", Section(rows[1].row));
                Assert.True(rows[0].hidden && rows[0].topLevel);
                Assert.True(rows[1].hidden && rows[1].topLevel);
                // Crystal's heights, 1200 and 600 twips.
                Assert.Equal("0.83333in", rows[0].row.Element(Ns + "Height").Value);
                Assert.Equal("0.41667in", rows[1].row.Element(Ns + "Height").Value);
                Assert.Equal(new[] { "StartDate1", "EndDate1" }, rows[0].row.Descendants(Ns + "Textbox").Select(t => (string)t.Attribute("Name")));
                Assert.Equal(new[] { "Text5", "Text2", "Text16" }, rows[1].row.Descendants(Ns + "Textbox").Select(t => (string)t.Attribute("Name")));
                // The row hides the section, and the section's rectangle is hidden too (what the designer shows on it).
                Assert.All(rows.Take(2), r => Assert.Equal("true", RectangleHidden(r.row)));
            }
        }

        /// <summary>The Hidden of the section rectangle in a row's (last) cell, or null.</summary>
        private static string RectangleHidden(XElement row) =>
            (string)row.Descendants(Ns + "CellContents").Last().Element(Ns + "Rectangle").Element(Ns + "Visibility")?.Element(Ns + "Hidden");

        private static XElement Format(XElement owner) => owner.Elements("Object").Single(o => (string)o.Attribute("key") == "Format");

        private static XElement Sub(XDocument xml, string name) => xml.Root.Elements("Subreport").Single(s => (string)s.Attribute("name") == name);

        private static XElement CrystalSection(XElement report, string name) => report.Descendants("Section").Single(s => (string)s.Attribute("name") == name);

        private static void SetFormat(XElement owner, string key, string value) =>
            Format(owner).Elements("Value").Single(v => (string)v.Attribute("key") == key).Value = value;

        [Fact]
        public void SuppressedGroupAndDetailRowsHideTheirSectionRectangleToo()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                var citation = Rows(Named(Rdl(fixture, "Citation_Location_Totals"), "Subreport_Data")).ToDictionary(r => Section(r.row));
                var court = Rows(Named(Rdl(fixture, "Total Court Docs"), "Subreport_Data")).ToDictionary(r => Section(r.row));

                // Suppressed: GroupHeaderSection2, DetailSection1 (its suppress formula is all comment, so the box decides).
                foreach (var row in new[] { citation["GroupHeaderSection2"], citation["DetailSection1"], court["DetailSection1"] })
                {
                    Assert.True(row.hidden);
                    Assert.Equal("true", RectangleHidden(row.row));
                }
                // Shown: no visibility on the row's rectangle.
                foreach (var row in new[] { citation["GroupHeaderSection1"], citation["GroupFooterSection1"], court["GroupHeaderSection1"], court["GroupFooterSection1"] })
                {
                    Assert.False(row.hidden);
                    Assert.Null(RectangleHidden(row.row));
                }
            }
        }

        [Fact]
        public void ADrillDownOnlySectionIsHiddenByItsRowAlone()
        {
            using (var fixture = new Fixture(Name))
            {
                // Wants_Unserved's details shown on drill-down only (toggled from the District group header's name field);
                // Citation's report header area shown on drill-down only, its first section no longer suppressed.
                MapEdited(fixture, xml =>
                {
                    XElement wants = Sub(xml, "Wants_Unserved.rpt");
                    SetFormat(CrystalSection(wants, "DetailSection1"), "EnableSuppress", "false");
                    SetFormat(CrystalSection(wants, "DetailSection1").Parent, "EnableHideForDrillDown", "true");
                    XElement citation = Sub(xml, "Citation_Location_Totals");
                    SetFormat(CrystalSection(citation, "ReportHeaderSection1"), "EnableSuppress", "false");
                    SetFormat(CrystalSection(citation, "ReportHeaderSection1").Parent, "EnableHideForDrillDown", "true");
                });

                // A toggled row: a static Hidden on its rectangle would show an empty row when toggled open.
                XElement table = Named(Rdl(fixture, "Wants_Unserved"), "Subreport_Data");
                XElement details = Rows(table).Single(r => Section(r.row) == "DetailSection1").row;
                XElement member = table.Descendants(Ns + "TablixMember").Single(m => m.Element(Ns + "Group")?.Attribute("Name")?.Value == "Details");
                Assert.Equal("true", member.Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
                Assert.NotNull(member.Element(Ns + "Visibility").Element(Ns + "ToggleItem"));
                Assert.Null(RectangleHidden(details));

                var citationRows = Rows(Named(Rdl(fixture, "Citation_Location_Totals"), "Subreport_Data")).ToDictionary(r => Section(r.row));
                Assert.True(citationRows["ReportHeaderSection1"].hidden);
                Assert.Null(RectangleHidden(citationRows["ReportHeaderSection1"].row));
                Assert.Equal("true", RectangleHidden(citationRows["ReportHeaderSection2"].row));
            }
        }

        [Fact]
        public void AConditionallySuppressedSectionKeepsItsConditionOnTheRowOnly()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    XElement section = CrystalSection(Sub(xml, "Citation_Location_Totals"), "DetailSection1");
                    Format(section).Descendants("Value").Single(v => (string)v.Attribute("key") == "Text").Value = "{ctmain.street} = \"x\"";
                });

                XElement table = Named(Rdl(fixture, "Citation_Location_Totals"), "Subreport_Data");
                XElement details = Rows(table).Single(r => Section(r.row) == "DetailSection1").row;
                XElement member = table.Descendants(Ns + "TablixMember").Single(m => m.Element(Ns + "Group")?.Attribute("Name")?.Value == "Details");
                Assert.StartsWith("=", member.Element(Ns + "Visibility").Element(Ns + "Hidden").Value, StringComparison.Ordinal);
                Assert.Null(RectangleHidden(details));
            }
        }

        [Fact]
        public void ASuppressedObjectIsHiddenOnItsOwnElementInAHiddenRowAndInAPageBand()
        {
            using (var fixture = new Fixture(Name))
            {
                // Text5 in the suppressed report header row.
                MapEdited(fixture, xml => SetFormat(Sub(xml, "Citation_Location_Totals").Descendants("ReportItem").Single(i => (string)i.Attribute("name") == "Text5"), "EnableSuppress", "true"));
                Assert.Equal("true", Named(Rdl(fixture, "Citation_Location_Totals"), "Text5").Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
            }
            foreach (bool sectionSuppressed in new[] { false, true })
            {
                using (var fixture = new Fixture("G10 Subreports"))
                {
                    // Text3 in the main report's page header, the section shown or suppressed.
                    MapEdited(fixture, xml =>
                    {
                        XElement text3 = xml.Root.Element("MainReport").Descendants("ReportItem").Single(i => (string)i.Attribute("name") == "Text3");
                        SetFormat(text3, "EnableSuppress", "true");
                        SetFormat(text3.Parent, "EnableSuppress", sectionSuppressed ? "true" : "false");
                    });
                    XDocument rdl = Rdl(fixture, "G10 Subreports");
                    XElement text = Named(rdl, "Text3");
                    // A page header section of a data report is a header row of the data table; one always suppressed
                    // stays in the RDL page header.
                    Assert.NotEmpty(sectionSuppressed ? text.Ancestors(Ns + "PageHeader") : text.Ancestors(Ns + "Tablix"));
                    Assert.Equal("true", text.Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
                    Assert.Equal(sectionSuppressed ? "true" : null, (string)text.Parent.Parent.Element(Ns + "Visibility")?.Element(Ns + "Hidden"));
                }
            }
        }

        /// <summary>
        /// Every fixture: each Crystal object suppressed by its own format is Hidden on its own RDL element, and each
        /// section suppressed without a condition is Hidden on its own rectangle, wherever it was written.
        /// </summary>
        [Theory]
        [InlineData("District Subreports")]
        [InlineData("G01 Report Items")]
        [InlineData("G02 Field Formats")]
        [InlineData("G10 Subreports")]
        [InlineData("G11 Charts")]
        [InlineData("CrossTab 3")]
        public void EverySuppressedObjectAndSectionIsHiddenOnItsOwnElement(string name)
        {
            using (var fixture = new Fixture(name))
            {
                fixture.Map();
                XDocument xml = XDocument.Load(fixture.Xml);
                bool On(XElement owner, string key) => (string)Format(owner).Elements("Value").SingleOrDefault(v => (string)v.Attribute("key") == key) == "true";
                bool Conditional(XElement owner) => Format(owner).Descendants("Object")
                    .Any(o => (string)o.Attribute("key") == "crSectionAreaConditionFormulaTypeEnableSuppress" &&
                              !Mapping.FormulaService.IsBlank((string)o.Elements("Value").SingleOrDefault(v => (string)v.Attribute("key") == "Text")));
                bool Static(XElement owner) => On(owner, "EnableSuppress") && !Conditional(owner);
                int objects = 0, sections = 0;
                foreach (XElement report in new[] { xml.Root.Element("MainReport") }.Concat(xml.Root.Elements("Subreport")))
                {
                    string file = report.Name == "MainReport" ? name : Pipeline.SubreportFileName((string)report.Attribute("name"), null);
                    Dictionary<string, XElement> named = Rdl(fixture, file).Descendants().Where(e => e.Attribute("Name") != null && e.Name != Ns + "CustomProperty")
                        .GroupBy(e => (string)e.Attribute("Name")).ToDictionary(g => g.Key, g => g.First());
                    string Hidden(string item) => (string)named[item].Element(Ns + "Visibility")?.Element(Ns + "Hidden");
                    foreach (XElement section in report.Element("ReportItems").Elements("Area").Elements("Section"))
                    {
                        if (Static(section) || Static(section.Parent))
                        {
                            sections++;
                            if (!named.ContainsKey((string)section.Attribute("name")))
                            {
                                // Only an empty one is left out (a report without a data table): it prints nothing.
                                Assert.Empty(section.Elements("ReportItem"));
                                continue;
                            }
                            Assert.Equal("true", Hidden((string)section.Attribute("name")));
                        }
                        foreach (XElement item in section.Elements("ReportItem").Where(i => On(i, "EnableSuppress")))
                        {
                            objects++;
                            Assert.Equal("true", Hidden((string)item.Attribute("name")));
                        }
                    }
                }
                Assert.True(objects + sections > 0 || name == "G02 Field Formats" || name == "CrossTab 3");
            }
        }

        [Fact]
        public void ASuppressedReportFooterIsAHiddenRowAtTheBottomOfTheDataTable()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture, "Wants_Unserved");
                var rows = Rows(Named(rdl, "Subreport_Data"));

                (XElement row, bool hidden, bool topLevel) last = rows.Last();
                Assert.Equal("ReportFooterSection1", Section(last.row));
                Assert.True(last.hidden && last.topLevel);
                Assert.Equal("0.63264in", last.row.Element(Ns + "Height").Value);
                Assert.Equal(new[] { "Text14", "Text15", "District1" }, last.row.Descendants(Ns + "Textbox").Select(t => (string)t.Attribute("Name")));
                Assert.Equal("true", RectangleHidden(last.row));
            }
        }

        [Fact]
        public void SuppressedPageBandSectionsAreHiddenRectanglesInBandsOfNoHeight()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture, Name);

                foreach ((string band, string section) in new[] { ("PageHeader", "PageHeaderSection1"), ("PageFooter", "PageFooterSection1") })
                {
                    XElement element = rdl.Descendants(Ns + band).Single();
                    Assert.Equal("0in", element.Element(Ns + "Height").Value);
                    XElement rectangle = element.Element(Ns + "ReportItems").Elements().Single();
                    Assert.Equal(section, (string)rectangle.Attribute("Name"));
                    Assert.Equal("true", rectangle.Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
                    Assert.Equal("0.41667in", rectangle.Element(Ns + "Height").Value);
                }
                // The main report uses no field, so it has no data table: its empty suppressed detail and report footer
                // sections print nothing in Crystal and are left out, recorded as not applicable.
                Assert.Empty(rdl.Descendants(Ns + "Tablix"));
                Assert.DoesNotContain(rdl.Descendants(), e => (string)e.Attribute("Name") == "DetailSection1" || (string)e.Attribute("Name") == "ReportFooterSection1");
                string[] ledger = Ledger(fixture, Name);
                foreach (string section in new[] { "DetailSection1", "ReportFooterSection1" })
                {
                    Assert.Contains("(main),Section," + section + ",Height,", string.Join("\n", ledger), StringComparison.Ordinal);
                    Assert.All(ledger.Where(l => l.StartsWith("(main),Section," + section + ",", StringComparison.Ordinal)),
                        l => Assert.Contains(",NotApplicable,left out,", l, StringComparison.Ordinal));
                }
            }
        }

        /// <summary>
        /// Crystal gives a suppressed section no space. Measured with Bold Reports' writer (T-071): a hidden body item keeps
        /// its space (and a hidden body rectangle next to the data table breaks the pages), a hidden tablix row and a hidden
        /// item in a page band of no height take none. So nothing statically hidden is a body item, and the body items
        /// stand where they stood without the suppressed sections.
        /// </summary>
        [Fact]
        public void AHiddenSectionRowGetsACellInTheDrillDownToggleColumn()
        {
            using (var fixture = new Fixture(Name))
            {
                // Wants_Unserved's details shown only on drill-down: the data table gets a toggle column before the rest.
                MapEdited(fixture, xml =>
                {
                    XElement sub = xml.Root.Elements("Subreport").Single(s => (string)s.Attribute("name") == "Wants_Unserved.rpt");
                    XElement details = sub.Element("ReportItems").Elements("Area").Single(a => (string)a.Attribute("kind") == "crAreaSectionKindDetail");
                    details.Elements("Object").Single(o => (string)o.Attribute("key") == "Format").Elements("Value")
                        .Single(v => (string)v.Attribute("key") == "EnableHideForDrillDown").Value = "true";
                });

                XElement table = Named(Rdl(fixture, "Wants_Unserved"), "Subreport_Data");
                Assert.Equal(2, table.Element(Ns + "TablixBody").Element(Ns + "TablixColumns").Elements(Ns + "TablixColumn").Count());
                var rows = Rows(table);
                Assert.All(rows, r => Assert.Equal(2, r.row.Element(Ns + "TablixCells").Elements(Ns + "TablixCell").Count()));
                Assert.Equal("ReportFooterSection1", Section(rows.Last().row));
                Assert.True(rows.Last().hidden);
            }
        }

        [Fact]
        public void NoSuppressedSectionTakesSpaceInTheBody()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                foreach (string file in new[] { Name, "Citation_Location_Totals", "Total Court Docs", "Wants_Unserved" })
                {
                    XElement body = Rdl(fixture, file).Descendants(Ns + "Body").Single();
                    Assert.All(body.Element(Ns + "ReportItems").Elements(),
                        item => Assert.NotEqual("true", (string)item.Element(Ns + "Visibility")?.Element(Ns + "Hidden")));
                }
                // Both report headers suppressed: the data table is the body's first item, at the top.
                XElement table = Named(Rdl(fixture, "Citation_Location_Totals"), "Subreport_Data");
                Assert.Empty(table.ElementsBeforeSelf());
                Assert.Equal("0in", table.Element(Ns + "Top").Value);
                // A visible report header, then the data table right below it.
                XDocument wants = Rdl(fixture, "Wants_Unserved");
                Assert.Equal(Named(wants, "ReportHeaderSection1").Element(Ns + "Height").Value, Named(wants, "Subreport_Data").Element(Ns + "Top").Value);
            }
        }

        [Fact]
        public void AReportWithoutADataTableKeepsASuppressedSectionAsAHiddenRectangle()
        {
            using (var fixture = new Fixture(Name))
            {
                // Citation_Location_Totals without its tables: no data set, so no data table to hold a hidden row. The
                // suppressed report header with StartDate1 and EndDate1 stays as a hidden rectangle with its items.
                MapEdited(fixture, xml =>
                {
                    XElement sub = xml.Root.Elements("Subreport").Single(s => (string)s.Attribute("name") == "Citation_Location_Totals");
                    sub.Elements("DataConnections").Concat(sub.Elements("TableLinks")).ToList().ForEach(e => e.Remove());
                });

                XDocument rdl = Rdl(fixture, "Citation_Location_Totals");
                Assert.Empty(rdl.Descendants(Ns + "Tablix"));
                XElement section = Named(rdl, "ReportHeaderSection1");
                Assert.Equal("true", section.Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
                Assert.Equal(new[] { "StartDate1", "EndDate1" }, section.Element(Ns + "ReportItems").Elements().Select(e => (string)e.Attribute("Name")));
                string[] ledger = Ledger(fixture, Name);
                Assert.Contains(ledger, l => l.StartsWith("Citation_Location_Totals,Section,ReportHeaderSection1,Format/EnableSuppress,true,Mapped,Rectangle/Visibility/Hidden,", StringComparison.Ordinal));
                Assert.Contains(ledger, l => l.StartsWith("Citation_Location_Totals,Section,ReportHeaderSection1,Height,1200,Mapped,Rectangle/Height,", StringComparison.Ordinal));
                Assert.DoesNotContain(ledger, l => l.StartsWith("Citation_Location_Totals,", StringComparison.Ordinal) && l.Contains(",not written,"));
            }
        }

        // ----- The ledger says what was written ----------------------------------------------------------------------

        [Fact]
        public void TheLedgerRecordsWhereEachSuppressedSectionWasWritten()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                string[] ledger = Ledger(fixture, Name);

                Assert.Contains("Citation_Location_Totals,Section,ReportHeaderSection1,Height,1200,Mapped,TablixRow/Height (a hidden row at the top of the data table)," +
                                "\"a hidden row takes no space, as Crystal gives the suppressed section none (a hidden body rectangle keeps its space in Bold Reports)\"", ledger);
                Assert.Contains("Wants_Unserved.rpt,Section,ReportFooterSection1,Height,911,Mapped,TablixRow/Height (a hidden row at the bottom of the data table)," +
                                "\"a hidden row takes no space, as Crystal gives the suppressed section none (a hidden body rectangle keeps its space in Bold Reports)\"", ledger);
                Assert.Contains("(main),Section,PageHeaderSection1,Height,600,Mapped,Rectangle/Height,a hidden rectangle that adds no height to the band", ledger);
                // A suppressed section in a hidden row is hidden on its rectangle and on the row's member.
                foreach (string section in new[] { "Citation_Location_Totals,Section,ReportHeaderSection2", "Citation_Location_Totals,Section,DetailSection1",
                                                   "Total Court Docs,Section,DetailSection1", "Wants_Unserved.rpt,Section,ReportFooterSection1" })
                    Assert.Contains(section + ",Format/EnableSuppress,true,Mapped,Rectangle/Visibility/Hidden and TablixMember/Visibility/Hidden,", ledger);
                Assert.Contains("(main),Section,PageHeaderSection1,Format/EnableSuppress,true,Mapped,Visibility/Hidden,", ledger);
                Assert.Contains("Citation_Location_Totals,ReportItem,StartDate1,SectionCode,6000,Mapped,placed in the section's container,", ledger);
                Assert.Contains("Wants_Unserved.rpt,ReportItem,District1,SectionCode,48000,Mapped,placed in the section's container,", ledger);
                // Everything was written: nothing is recorded as left out, and no property is left undecided.
                Assert.DoesNotContain(ledger, l => l.Contains(",not written,"));
                Assert.DoesNotContain(ledger, l => l.Contains(",Unmapped,"));
            }
        }

        // ----- Child RDL file names ------------------------------------------------------------------------------------

        [Fact]
        public void EachChildRdlIsNamedBySubreportAlone()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();

                Assert.Equal(
                    new[] { "Citation_Location_Totals.rdl", "District Subreports.rdl", "Total Court Docs.rdl", "Wants_Unserved.rdl" },
                    Directory.GetFiles(fixture.Output, "*.rdl").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
                Assert.Equal(
                    new[] { "Citation_Location_Totals.rdl", "Total Court Docs.rdl", "Wants_Unserved.rdl" }.Select(f => Path.Combine(Fixture.SubreportFolder, f)),
                    Rdl(fixture, Name).Descendants(Ns + "Subreport").Select(s => s.Element(Ns + "ReportName").Value).OrderBy(n => n, StringComparer.Ordinal));
                // The imported .rpt files are not on this machine: the ledger says the subreport names the file.
                Assert.Contains(Ledger(fixture, Name), l => l.StartsWith(@"(main),ReportItem,Subreport10,SubreportLocation,C:\RptSources\Total Docs.rpt,NotApplicable,,", StringComparison.Ordinal));
            }
        }

        [Theory]
        [InlineData("Civil_Unserved.rpt", "Civil_Unserved")]
        [InlineData("Total Court Docs", "Total Court Docs")]
        [InlineData("Wants recv.RPT", "Wants recv")]
        [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
        [InlineData("Totals. ", "Totals")]
        [InlineData("con", "_con")]
        [InlineData("LPT1.rpt", "_LPT1")]
        [InlineData("...", "Subreport")]
        [InlineData(null, "Subreport")]
        public void ASubreportNamesItsFileWithWhatWindowsAllows(string subreport, string file)
        {
            Assert.Equal(file, Pipeline.SubreportFileName(subreport, null));
            Assert.Equal(file, Pipeline.SubreportFileName(subreport, @"C:\no such folder\Imported.rpt"));
        }

        [Fact]
        public void AnImportedSubreportWhoseRptIsThereIsNamedAfterIt()
        {
            using (var fixture = new Fixture(Name))
            {
                string sources = Path.Combine(fixture.Output, "sources");
                Directory.CreateDirectory(sources);
                string rpt = Path.Combine(sources, "Total Docs.rpt");
                File.WriteAllBytes(rpt, new byte[0]);
                MapEdited(fixture, xml => Values(xml, "SubreportLocation", @"C:\RptSources\Total Docs.rpt").Single().Value = rpt);

                Assert.True(File.Exists(Path.Combine(fixture.Output, "Total Docs.rdl")));
                Assert.False(File.Exists(Path.Combine(fixture.Output, "Total Court Docs.rdl")));
                Assert.Contains(Rdl(fixture, Name).Descendants(Ns + "ReportName"), r => r.Value == Path.Combine(fixture.Output, "Total Docs.rdl"));
                Assert.Contains(Ledger(fixture, Name), l => l.StartsWith("(main),ReportItem,Subreport10,SubreportLocation," + rpt + ",Mapped,Subreport/ReportName,", StringComparison.Ordinal));
                // The .rpt is read for its name only: nothing is copied.
                Assert.Single(Directory.GetFiles(fixture.Output, "*.rpt", SearchOption.AllDirectories));
            }
        }

        [Fact]
        public void ChildFileNamesStayUniqueIgnoringCase()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                // CountrySummary takes the main report's name in other letters, CustomerOrders Products' name.
                MapEdited(fixture, xml =>
                {
                    foreach ((string from, string to) in new[] { ("CountrySummary", "g10 subreports"), ("CustomerOrders", "PRODUCTS.rpt") })
                    {
                        xml.Root.Elements("Subreport").Single(s => (string)s.Attribute("name") == from).SetAttributeValue("name", to);
                        Values(xml, "SubreportName", from).Concat(Values(xml, "ReportName", from)).ToList().ForEach(v => v.Value = to);
                    }
                });

                Assert.Equal(
                    new[] { "G10 Subreports.rdl", "PRODUCTS.rdl", "Products_2.rdl", "g10 subreports_2.rdl" },
                    Directory.GetFiles(fixture.Output, "*.rdl").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
                string main = File.ReadAllText(Path.Combine(fixture.Output, "G10 Subreports.rdl"));
                foreach (string child in new[] { "PRODUCTS.rdl", "Products_2.rdl", "g10 subreports_2.rdl" })
                    Assert.Contains("<ReportName>" + Path.Combine(fixture.Output, child) + "</ReportName>", main, StringComparison.Ordinal);
            }
        }

        // ----- A subreport's page header and footer --------------------------------------------------------------------

        [Fact]
        public void ASubreportsPageHeaderIsItsOwnRdlsPageHeader()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                // The Crystal runtime gives no subreport of the samples a page header; this one gets the main report's.
                MapEdited(fixture, xml =>
                {
                    XElement header = xml.Root.Element("MainReport").Element("ReportItems").Elements("Area")
                        .Single(a => (string)a.Attribute("kind") == "crAreaSectionKindPageHeader");
                    XElement sub = xml.Root.Elements("Subreport").Single(s => (string)s.Attribute("name") == "CountrySummary");
                    sub.Element("ReportItems").Elements("Area").First().AddAfterSelf(new XElement(header));
                });

                XElement band = Rdl(fixture, "CountrySummary").Descendants(Ns + "PageHeader").Single();
                Assert.Equal("0.31944in", band.Element(Ns + "Height").Value);
                Assert.Equal(new[] { "Text2", "Text3", "Line4" },
                    band.Descendants().Where(e => e.Name == Ns + "Textbox" || e.Name == Ns + "Line").Select(e => (string)e.Attribute("Name")));
                Assert.DoesNotContain(Ledger(fixture, "G10 Subreports"), l => l.StartsWith("CountrySummary,", StringComparison.Ordinal) && l.Contains("page header or footer"));
            }
        }

        // ----- Issue 2: Total Court Docs' district total line ----------------------------------------------------------

        [Fact]
        public void TotalCourtDocsDistrictLineKeepsItsFormulaAndRunningTotal()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture, "Total Court Docs");

                // {@District}: the if/else-if chain on {tbzones.dist}, written in full where it is used (no calculated
                // field), as IIf (every result is a literal), {tbzones.dist} = "" as empty or null.
                string District(string dist) =>
                    "=IIf((" + dist + " = \"\" Or IsNothing(" + dist + ")), \"NOT ENTERED\", IIf(" + dist + " = \"100\", \"HL\", IIf(" + dist + " = \"200\", \"NH\", " +
                    "IIf(" + dist + " = \"300\", \"HM\", IIf(" + dist + " = \"400\", \"SK\", IIf(" + dist + " = \"500\", \"NK\", " +
                    "IIf(" + dist + " = \"600\", \"KN\", IIf(" + dist + " = \"700\", \"KU\", IIf(" + dist + " = \"800\", \"PN\", \"\")))))))))";
                Assert.DoesNotContain(rdl.Descendants(Ns + "Field"), f => (string)f.Attribute("Name") == "Formula_District");
                // Text14 in the District group footer: {@District} " District Total Documents Received: " {#DistTotals}
                // (count of {cpmain.number} where {cpnames.serve} = "Y", reset on each district). The formula reads the
                // group's last record, as Crystal prints a group footer. Only cpmain's "number" is read (T-072:
                // cpnames.number is not used), so its field keeps its own name.
                Assert.Equal(
                    new[]
                    {
                        District("Last(Fields!dist.Value)"), " District Total Documents Received: ",
                        "=RunningValue(IIf(Fields!serve.Value = \"Y\", Fields!number.Value, Nothing), Count, \"District\")",
                    },
                    Named(rdl, "Text14").Descendants(Ns + "Value").Select(v => v.Value));
                Assert.Equal(District("Fields!dist.Value"), rdl.Descendants(Ns + "Group").Single(g => (string)g.Attribute("Name") == "District").Descendants(Ns + "GroupExpression").Single().Value);
            }
        }
    }
}
