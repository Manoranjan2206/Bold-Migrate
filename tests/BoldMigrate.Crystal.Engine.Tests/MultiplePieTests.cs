using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal's multiple pie and multiple doughnut charts (T-074 C), without the Crystal runtime. The extractions are
    /// edited copies of the <c>G11 Charts</c> fixture: its Chart3 (a pie of Count of OrderID on change of Region, in the
    /// report header, 5600 x 3600 twips at 5900, 450) given a multiple subtype and a second "on change of" field,
    /// Customers.Country. Crystal draws one pie per Country, each with the Region slices of that Country; the RDL repeats
    /// the chart in a tablix grouped on Country.
    /// </summary>
    /// <remarks>
    /// Before T-074 C the second field was recorded Approximated ("Crystal draws one pie per value of this field; RDL
    /// draws one for all of them") and the RDL had one chart for all Countries (pinned in commit "T-074 C: pin today's
    /// multiple pie/doughnut mapping"). That pin is replaced by the tests below.
    /// </remarks>
    public class MultiplePieTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "G11 Charts";
        private const string Chart = "Chart3";

        private static XElement Own(XElement owner, string key) => owner.Elements("Value").Single(v => (string)v.Attribute("key") == key);

        private static XElement Obj(XElement owner, string key) => owner.Elements("Object").Single(o => (string)o.Attribute("key") == key);

        private static XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);

        private static XElement ChartItem(XDocument xml) => xml.Descendants("ReportItem").Single(r => (string)r.Attribute("name") == Chart);

        /// <summary>Chart3 with the given chart style type and subtype and a second condition field, Customers.Country.</summary>
        private static void MakeMultiple(XDocument xml, string type, int subtype)
        {
            XElement chart = ChartItem(xml);
            XElement style = Obj(chart, "ChartStyle");
            Own(style, "Type").Value = type;
            Own(style, "Subtype").Value = subtype.ToString(CultureInfo.InvariantCulture);
            XElement conditions = Obj(chart, "ChartDefinition").Elements("List").Single(l => (string)l.Attribute("key") == "ConditionFields");
            conditions.Add(new XElement("Item",
                V("Name", "Country"), V("Type", "crFieldValueTypeStringField"), V("Length", "32"), V("IsRecurring", "true"),
                V("FormulaForm", "{Customers.Country}"), V("Kind", "crFieldKindDBField"), V("UseCount", "0"), V("TableAlias", "Customers")));
            // The report now reads Customers.Country (Crystal counts the chart's use of it).
            XElement table = xml.Descendants("Table").Single(t => (string)t.Attribute("name") == "Customers");
            XElement country = table.Elements("List").Single(l => (string)l.Attribute("key") == "DataFields").Elements("Item")
                .Single(i => Own(i, "Name").Value == "Country");
            Own(country, "UseCount").Value = "1";
        }

        /// <summary>Maps an edited copy of the G11 extraction.</summary>
        private static Pipeline MapEdited(Fixture fixture, Action<XDocument> edit)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            edit(xml);
            string copy = Path.Combine(fixture.Output, "edited", Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder };
            pipeline.ConvertXml(copy, fixture.Output, Name);
            return pipeline;
        }

        private static string RdlPath(Fixture fixture) => Path.Combine(fixture.Output, Name + ".rdl");

        private static XDocument Rdl(Fixture fixture) => XDocument.Load(RdlPath(fixture));

        private static string[] Ledger(Fixture fixture) => File.ReadAllLines(Path.Combine(fixture.Output, Name + ".mapping.csv"));

        private static XElement ChartElement(XDocument rdl) => rdl.Descendants(Ns + "Chart").Single(c => (string)c.Attribute("Name") == Chart);

        private static string Text(XElement owner, string name) => owner.Element(Ns + name)?.Value;

        private static string CategoryGroup(XElement chart) =>
            chart.Element(Ns + "ChartCategoryHierarchy").Descendants(Ns + "GroupExpression").Single().Value;

        /// <summary>The ledger row of the chart's second condition field (Customers.Country).</summary>
        private static string CountryRow(Fixture fixture) =>
            Ledger(fixture).Single(l => l.Contains(",{Customers.Country},") && l.Contains(Chart));

        private static string Inches(double twips) => (twips / 1440).ToString("0.#####", CultureInfo.InvariantCulture) + "in";

        // ----- One chart per value of the second field ------------------------------------------------------------------

        [Theory]
        [InlineData("crChartStyleTypePie", 32, "Pie")]
        [InlineData("crChartStyleTypeDoughnut", 41, "Doughnut")]
        public void AMultiplePieIsOneChartPerValueOfTheSecondFieldInATablixGroupedOnIt(string type, int subtype, string shape)
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml => MakeMultiple(xml, type, subtype));
                XDocument rdl = Rdl(fixture);

                XElement chart = ChartElement(rdl);
                // The chart is the only cell of a tablix that takes its place in the report header section.
                Assert.Equal("CellContents", chart.Parent.Name.LocalName);
                XElement tablix = chart.Ancestors(Ns + "Tablix").First();
                Assert.Equal(Chart + "_Pies", (string)tablix.Attribute("Name"));
                Assert.Equal("ReportItems", tablix.Parent.Name.LocalName);
                Assert.Single(tablix.Descendants(Ns + "TablixCell"));
                Assert.Equal(Inches(450), Text(tablix, "Top"));
                Assert.Equal(Inches(5900), Text(tablix, "Left"));

                // One dynamic column per Country, sorted by it; one static row.
                XElement column = tablix.Element(Ns + "TablixColumnHierarchy").Element(Ns + "TablixMembers").Elements(Ns + "TablixMember").Single();
                XElement group = column.Element(Ns + "Group");
                Assert.Equal(Chart + "_Pie", (string)group.Attribute("Name"));
                Assert.Equal("=Fields!Country.Value", group.Element(Ns + "GroupExpressions").Elements(Ns + "GroupExpression").Single().Value);
                Assert.Equal("=Fields!Country.Value", column.Element(Ns + "SortExpressions").Element(Ns + "SortExpression").Element(Ns + "Value").Value);
                XElement row = tablix.Element(Ns + "TablixRowHierarchy").Element(Ns + "TablixMembers").Elements(Ns + "TablixMember").Single();
                Assert.Null(row.Element(Ns + "Group"));
                Assert.Equal(Text(tablix, "DataSetName"), Text(chart, "DataSetName"));

                // Each cell is the chart's height tall and as wide (a pie is round): 3600 twips.
                XElement tablixColumn = tablix.Element(Ns + "TablixBody").Element(Ns + "TablixColumns").Elements(Ns + "TablixColumn").Single();
                Assert.Equal(Inches(3600), Text(tablix.Element(Ns + "TablixBody").Element(Ns + "TablixRows").Element(Ns + "TablixRow"), "Height"));
                Assert.Equal(Inches(3600), Text(tablix, "Height"));
                Assert.Equal(Text(tablixColumn, "Width"), Text(chart, "Width"));
                Assert.Equal("0in", Text(chart, "Top"));
                Assert.Equal("0in", Text(chart, "Left"));

                // The chart: the first field's slices, no series group, titled with its Country.
                Assert.Equal("=Fields!Region.Value", CategoryGroup(chart));
                Assert.Empty(chart.Element(Ns + "ChartSeriesHierarchy").Descendants(Ns + "Group"));
                XElement series = chart.Descendants(Ns + "ChartSeries").Single();
                Assert.Equal("Shape", Text(series, "Type"));
                Assert.Equal(shape, Text(series, "Subtype"));
                XElement pieTitle = chart.Element(Ns + "ChartTitles").Elements(Ns + "ChartTitle").Single(t => (string)t.Attribute("Name") == "PieValue");
                Assert.Equal("=First(Fields!Country.Value)", Text(pieTitle, "Caption"));
                Assert.Equal("BottomCenter", Text(pieTitle, "Position"));
                Assert.Equal("Arial", Text(pieTitle.Element(Ns + "Style"), "FontFamily"));
                // The chart's own title stays.
                Assert.Equal("Orders by region", chart.Element(Ns + "ChartTitles").Elements(Ns + "ChartTitle").Single(t => (string)t.Attribute("Name") == "Title").Element(Ns + "Caption").Value);
            }
        }

        [Theory]
        [InlineData("crChartStyleTypePie", 32, "pie")]
        [InlineData("crChartStyleTypeDoughnut", 41, "doughnut")]
        public void TheSecondFieldIsRecordedApproximatedWithTheLayoutDifference(string type, int subtype, string shape)
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml => MakeMultiple(xml, type, subtype));

                string row = CountryRow(fixture);
                Assert.Contains(",Approximated,Tablix/TablixColumnHierarchy/TablixMember/Group (one chart per group value),\"one " + shape + " per value of this field, as Crystal draws them", row, StringComparison.Ordinal);
                Assert.Contains("RDL lays the " + shape + "s out in one row that grows to the right", row, StringComparison.Ordinal);
                Assert.DoesNotContain("RDL draws one for all of them", string.Join("\n", Ledger(fixture)), StringComparison.Ordinal);
                // The series label font is the pies' titles' font.
                string seriesLabelFont = "(main),ReportItem," + Chart + ",ChartStyle/TextOptions/SeriesLabelFont/";
                Assert.Contains(Ledger(fixture), l => l.StartsWith(seriesLabelFont + "Font/Name,Arial,Mapped,ChartTitles/ChartTitle[PieValue]/Style/FontFamily", StringComparison.Ordinal));
                Assert.Contains(Ledger(fixture), l => l.StartsWith(seriesLabelFont + "Font/Size,7,Mapped,ChartTitles/ChartTitle[PieValue]/Style/FontSize", StringComparison.Ordinal));
                Assert.DoesNotContain(Ledger(fixture), l => l.StartsWith(seriesLabelFont, StringComparison.Ordinal) && !l.Contains(",ChartTitles/ChartTitle[PieValue]/Style") && !l.Contains("Font/Charset"));
                // A plain multiple subtype draws exactly what RDL draws per chart.
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),ReportItem," + Chart + ",ChartStyle/Subtype,", StringComparison.Ordinal) && l.Contains(",Mapped,"));
            }
        }

        [Theory]
        [InlineData("crChartStyleTypePie", 33, "pie")]
        [InlineData("crChartStyleTypeDoughnut", 42, "doughnut")]
        public void AMultipleProportionalPieIsRepeatedButNotSizedByItsTotal(string type, int subtype, string shape)
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml => MakeMultiple(xml, type, subtype));

                Assert.Single(Rdl(fixture).Descendants(Ns + "Tablix"), t => (string)t.Attribute("Name") == Chart + "_Pies");
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),ReportItem," + Chart + ",ChartStyle/Subtype,", StringComparison.Ordinal)
                    && l.Contains(",Approximated,ChartSeries/Subtype,\"multiple proportional " + shape + "s: each is drawn the size of its cell, not in proportion to its total"));
            }
        }

        [Fact]
        public void EachPieKeepsTheChartsTemplateColoursLegendHyperlinkAndToolTipAndTheTablixTakesTheFrame()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    MakeMultiple(xml, "crChartStyleTypePie", 32);
                    XElement chart = ChartItem(xml);
                    XElement format = Obj(chart, "Format");
                    Own(format, "HyperlinkType").Value = "crHyperlinkTypeWebsite";
                    format.Add(V("HyperlinkText", "http://example.com/orders"), V("ToolTipText", "Orders"));
                    Own(format, "EnableSuppress").Value = "true";
                    XElement border = Obj(chart, "Border");
                    foreach (string side in new[] { "Left", "Right", "Top", "Bottom" })
                    {
                        Own(border, side + "LineStyle").Value = "crLineStyleSingle";
                    }
                });
                XDocument rdl = Rdl(fixture);
                XElement chart = ChartElement(rdl);
                XElement tablix = chart.Ancestors(Ns + "Tablix").First();

                // Template colours, legend, inner plot (pie size) as on the single pie.
                Assert.Equal("Custom", Text(chart, "Palette"));
                Assert.Equal(20, chart.Element(Ns + "ChartCustomPaletteColors").Elements(Ns + "ChartCustomPaletteColor").Count());
                Assert.Equal("#3a6598", chart.Element(Ns + "ChartCustomPaletteColors").Elements().First().Value);
                XElement legend = chart.Element(Ns + "ChartLegends").Element(Ns + "ChartLegend");
                Assert.Equal("false", Text(legend, "Hidden"));
                Assert.Equal("RightCenter", Text(legend, "Position"));
                Assert.NotNull(chart.Descendants(Ns + "ChartInnerPlotPosition").SingleOrDefault());
                // Hyperlink on every data point, tool tip on the chart.
                XElement point = chart.Descendants(Ns + "ChartDataPoint").Single();
                Assert.Equal("http://example.com/orders", point.Element(Ns + "ActionInfo").Descendants(Ns + "Hyperlink").Single().Value);
                Assert.Equal("Orders", Text(chart, "ToolTip"));
                // Suppressed and framed as one object: the tablix.
                Assert.Equal("true", tablix.Element(Ns + "Visibility").Element(Ns + "Hidden").Value);
                Assert.Null(chart.Element(Ns + "Visibility"));
                Assert.Equal("Solid", tablix.Element(Ns + "Style").Element(Ns + "Border").Element(Ns + "Style").Value);
                Assert.Equal("None", chart.Element(Ns + "Style").Element(Ns + "Border").Element(Ns + "Style").Value);
            }
        }

        // ----- The checks before writing --------------------------------------------------------------------------------

        [Theory]
        [InlineData("crChartStyleTypePie", 32)]
        [InlineData("crChartStyleTypeDoughnut", 41)]
        public void TheMultiplePieRdlPassesTheChecksAndBoldReportsLoadsIt(string type, int subtype)
        {
            using (var fixture = new Fixture(Name))
            {
                Pipeline pipeline = MapEdited(fixture, xml => MakeMultiple(xml, type, subtype));

                RdlResult result = pipeline.Results.Single(r => r.RdlPath == RdlPath(fixture));
                Assert.Empty(result.Checks.ExpressionFailures);
                Assert.Null(result.Checks.CodeError);
                Assert.Empty(result.Checks.DuplicateNames);
                Assert.Equal(0, result.Counts[Model.MapStatus.Unmapped]);

                // Again on the written file, and through Bold Reports' RDL object model (the version-locked
                // assemblies\BoldReports-15.1.17\BoldReports.Web.dll): nothing it does not know, no load error.
                XDocument written = RdlChecks.Check(Rdl(fixture), null, out RdlCheckResult again);
                Assert.Empty(again.ExpressionFailures);
                Assert.Null(again.CodeError);
                Assert.Empty(again.DuplicateNames);
                Assert.Empty(BoldUnknown(RdlChecks.Bytes(written)));
            }
        }

        [Fact]
        public void AChartFootnoteIsPlacedAtTheBottomWithAnElementBoldReportsKnows()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    MakeMultiple(xml, "crChartStyleTypePie", 32);
                    Obj(Obj(ChartItem(xml), "ChartStyle"), "TextOptions").AddFirst(V("Footnote", "Source: orders"));
                });
                XDocument rdl = Rdl(fixture);

                XElement footnote = ChartElement(rdl).Element(Ns + "ChartTitles").Elements(Ns + "ChartTitle").Single(t => (string)t.Attribute("Name") == "Footnote");
                Assert.Equal("Source: orders", Text(footnote, "Caption"));
                Assert.Equal("BottomCenter", Text(footnote, "Position"));
                Assert.Null(footnote.Element(Ns + "Docking"));
                Assert.Empty(BoldUnknown(File.ReadAllBytes(RdlPath(fixture))));
            }
        }

        // ----- Not a multiple pie: unchanged ---------------------------------------------------------------------------

        [Theory]
        [InlineData("crChartStyleTypePie", 30, "pie")]
        [InlineData("crChartStyleTypePie", 31, "pie")]
        [InlineData("crChartStyleTypeDoughnut", 40, "doughnut")]
        public void APlainPieOrDoughnutWithASecondFieldIsStillOneChart(string type, int subtype, string shape)
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml => MakeMultiple(xml, type, subtype));
                XDocument rdl = Rdl(fixture);

                XElement chart = ChartElement(rdl);
                Assert.Equal("ReportItems", chart.Parent.Name.LocalName);
                Assert.DoesNotContain(rdl.Descendants(Ns + "Tablix"), t => (string)t.Attribute("Name") == Chart + "_Pies");
                Assert.Equal("=Fields!Region.Value", CategoryGroup(chart));
                Assert.DoesNotContain(chart.Descendants(Ns + "ChartTitle"), t => (string)t.Attribute("Name") == "PieValue");
                Assert.Contains(",Approximated,ChartCategoryHierarchy,a " + shape + " shows one series: the second group field is summed into the first", CountryRow(fixture), StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// What Bold Reports' RDL object model does not know in <paramref name="rdl"/> (as RdlChecks reports it), and its
        /// load error. Loaded here rather than through RdlChecks, whose serializer is cached per process and is left
        /// unloaded by the tests that map without the assembly.
        /// </summary>
        private static List<string> BoldUnknown(byte[] rdl)
        {
            string folder = Path.Combine(RepoPath.ConverterRoot(), "src", "BoldMigrate.Crystal.Assemblies");
            ResolveEventHandler resolve = (s, e) =>
            {
                string candidate = Path.Combine(folder, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };
            AppDomain.CurrentDomain.AssemblyResolve += resolve;
            try
            {
                Type type = Assembly.LoadFrom(Path.Combine(folder, "BoldReports-15.1.17", "BoldReports.Web.dll")).GetType("BoldReports.RDL.DOM.ReportDefinition", throwOnError: true);
                var serializer = new XmlSerializer(type, Ns.NamespaceName);
                var unknown = new List<string>();
                serializer.UnknownElement += (s, e) => unknown.Add("element " + e.Element.Name + " (line " + e.LineNumber + ")");
                serializer.UnknownAttribute += (s, e) =>
                {
                    if (e.Attr.NamespaceURI != "http://www.w3.org/2000/xmlns/" && e.Attr.NamespaceURI != "http://www.w3.org/2001/XMLSchema-instance")
                    {
                        unknown.Add("attribute " + e.Attr.Name + " (line " + e.LineNumber + ")");
                    }
                };
                using (XmlReader reader = XmlReader.Create(new MemoryStream(rdl)))
                {
                    Assert.NotNull(serializer.Deserialize(reader));
                }
                // rd: designer elements are optional metadata Bold does not model.
                return unknown.Where(u => !u.Contains("rd:")).Distinct().ToList();
            }
            finally
            {
                AppDomain.CurrentDomain.AssemblyResolve -= resolve;
            }
        }
    }
}
