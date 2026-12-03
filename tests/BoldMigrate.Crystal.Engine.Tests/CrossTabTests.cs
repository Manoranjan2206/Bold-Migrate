using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Cross tab → RDL matrix, without the Crystal runtime. The fixture is the extraction of the owner's "CrossTab 3"
    /// (rows ProdCat → SubCat, columns OrderYear → OrderQtr, both outer groups with a total after them, grand totals
    /// after, summaries Sum and Average of Sales formatted "¥#,##0"), its connection names replaced by placeholders.
    /// <c>CrossTab 3.placeholder.xml</c> and <c>.placeholder.html</c> are Crystal's own XML and HTML 4.0 exports of that
    /// report rendered from one placeholder row, which the recovery measures.
    /// </summary>
    public class CrossTabTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "CrossTab 3";

        private static string Join(IEnumerable<string> values) => string.Join(",", values);

        private static string Inches(double twips) => (twips / 1440).ToString("0.#####", CultureInfo.InvariantCulture) + "in";

        // ----- Recovery: measured from Crystal's HTML export -------------------------------------------------------------

        [Fact]
        public void TheRecoveryMeasuresEachKindFromCrystalsHtmlExport()
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", Name);
            var crossTab = new CrossTabRecovery.CrossTab { Report = "(main)", Name = "CrossTab1", Width = 9220, Height = 2795 };
            crossTab.RowGroups.AddRange(Enumerable.Range(0, 2).Select(_ => new XElement("RowGroup")));
            crossTab.ColumnGroups.AddRange(Enumerable.Range(0, 2).Select(_ => new XElement("ColumnGroup")));

            CrossTabRecovery.Measure(File.ReadAllText(Path.Combine(folder, Name + ".placeholder.xml")), File.ReadAllText(Path.Combine(folder, Name + ".placeholder.html")),
                new List<CrossTabRecovery.CrossTab> { crossTab });

            Assert.Empty(crossTab.Notes);
            Assert.Equal("1678,1678", Join(crossTab.RowGroups.Select(g => (string)g.Attribute("size"))));
            Assert.Equal("421,421", Join(crossTab.ColumnGroups.Select(g => (string)g.Attribute("size"))));
            Assert.Equal("100", (string)crossTab.Grid.Attribute("marginX"));
            Assert.Equal("100", (string)crossTab.Grid.Attribute("marginY"));
            Assert.Equal("false", (string)crossTab.Grid.Attribute("cornerLines"));

            string Kind(string element, int level, string attribute) =>
                (string)crossTab.Kinds.Single(k => k.Name == element && (int)k.Attribute("level") == level).Attribute(attribute);
            Assert.Equal("651,651,651", Join(Enumerable.Range(0, 3).Select(l => Kind("Row", 2 - l, "size"))));
            Assert.Equal("1904,1759,2201", Join(Enumerable.Range(0, 3).Select(l => Kind("Column", 2 - l, "size"))));
            Assert.Equal("Total", Kind("Row", 1, "label"));
            Assert.Equal("Total", Kind("Column", 0, "label"));
            Assert.Null(Kind("Row", 2, "label"));

            // Every summary cell: the first summary bold, the second regular, both right-aligned Arial 10pt.
            var cells = crossTab.Kinds.Where(k => k.Name == "Cell").ToList();
            Assert.Equal(3 * 3 * 2, cells.Count);
            Assert.All(cells, c => Assert.Equal((int)c.Attribute("summary") == 0 ? "true" : "false", (string)c.Attribute("bold")));
            Assert.All(cells, c => Assert.Equal("right", (string)c.Attribute("align")));
            Assert.All(cells, c => Assert.Equal("Arial|10", (string)c.Attribute("fontFamily") + "|" + (string)c.Attribute("fontSize")));
            // Headers and total labels: regular, left-aligned.
            Assert.All(crossTab.RowGroups.Concat(crossTab.ColumnGroups).Concat(crossTab.Kinds.Where(k => k.Attribute("label") != null)),
                h => Assert.Equal("false|left", (string)h.Attribute("bold") + "|" + (string)h.Attribute("align")));
        }

        [Fact]
        public void TheExtractionCarriesTheRecoveredDefinitionIntoTheReportXml()
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", Name);
            XElement recovered = XDocument.Load(Path.Combine(folder, Name + ".crosstabs.xml")).Root.Element("CrossTab");
            var written = new StringBuilder();
            using (XmlWriter w = XmlWriter.Create(written, new XmlWriterSettings { OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment }))
            {
                XmlExport.WriteCrossTab(w, recovered);
            }

            XElement extracted = XDocument.Load(Path.Combine(folder, Name + ".report.xml")).Descendants("Object")
                .Single(o => (string)o.Attribute("key") == "CrossTabDefinition");
            Assert.True(XNode.DeepEquals(XElement.Parse(written.ToString()), extracted), "the report.xml's CrossTabDefinition is not what XmlExport writes for the crosstabs.xml");
            Assert.Equal(3, extracted.Elements("List").Single(l => (string)l.Attribute("key") == "Rows").Elements().Count());
            Assert.Equal(18, extracted.Elements("List").Single(l => (string)l.Attribute("key") == "Cells").Elements().Count());
        }

        // ----- Mapping: the matrix pattern ---------------------------------------------------------------------------------

        [Fact]
        public void CrossTab3BecomesAMatrixWithGroupTotalsInsideTheGroupsAndGrandTotalsAfter()
        {
            XElement tablix = MapTablix(null);

            // Matrix.rdl's pattern: OrderYear → { OrderQtr, Total }, Total → { (empty) }; rows likewise, totals kept with the group.
            Assert.Equal("G(=Fields!OrderYear.Value){G(=Fields!OrderQtr.Value),S(Total)},S(Total){S()}", Members(tablix, "TablixColumnHierarchy"));
            Assert.Equal("G(=Fields!ProdCat.Value){G(=Fields!SubCat.Value),S(Total)^Before},S(Total)^Before{S()}", Members(tablix, "TablixRowHierarchy"));

            XElement body = tablix.Element(Ns + "TablixBody");
            Assert.Equal(3, body.Element(Ns + "TablixColumns").Elements().Count());
            Assert.Equal(3, body.Element(Ns + "TablixRows").Elements().Count());
            Assert.All(body.Descendants(Ns + "TablixRow"), r => Assert.Equal(3, r.Descendants(Ns + "TablixCell").Count()));
        }

        [Fact]
        public void EachSummaryIsItsOwnParagraphInItsFormatFontAndZeroWhereNoRowsMeet()
        {
            XElement tablix = MapTablix(null);

            const string Sum = "=IIf(IsNothing(Sum(Fields!Sales.Value)), 0, Sum(Fields!Sales.Value))";
            const string Average = "=IIf(IsNothing(Avg(Fields!Sales.Value)), 0, Avg(Fields!Sales.Value))";
            var cells = tablix.Element(Ns + "TablixBody").Descendants(Ns + "TablixCell").ToList();
            Assert.Equal(9, cells.Count);
            foreach (XElement cell in cells)
            {
                var paragraphs = cell.Descendants(Ns + "Paragraph").ToList();
                Assert.Equal(2, paragraphs.Count);
                Assert.Equal(Sum + "," + Average, Join(paragraphs.Select(p => p.Descendants(Ns + "Value").Single().Value)));
                Assert.Equal("¥#,##0|¥#,##0", string.Join("|", paragraphs.Select(p => RunStyle(p, "Format"))));
                Assert.Equal("Bold,Normal", Join(paragraphs.Select(p => RunStyle(p, "FontWeight"))));
                Assert.Equal("Arial|10pt,Arial|10pt", Join(paragraphs.Select(p => RunStyle(p, "FontFamily") + "|" + RunStyle(p, "FontSize"))));
                Assert.Equal("Right,Right", Join(paragraphs.Select(p => p.Element(Ns + "Style")?.Element(Ns + "TextAlign")?.Value)));
            }
        }

        [Fact]
        public void HeadersPrintInTheirFormatAndAlignmentAndTotalLabelsAreNotBold()
        {
            XElement tablix = MapTablix(null);

            XElement year = Header(tablix, "=Fields!OrderYear.Value");
            Assert.Equal("#,##0", RunStyle(year, "Format"));
            Assert.Equal("Left", year.Element(Ns + "Style").Element(Ns + "TextAlign").Value);
            Assert.All(tablix.Descendants(Ns + "TablixHeader").Descendants(Ns + "Paragraph"), p => Assert.Equal("Normal", RunStyle(p, "FontWeight")));
        }

        [Fact]
        public void SizesComeFromCrystalsRowsAndColumnsAndTheCornerHasNoBorders()
        {
            XElement tablix = MapTablix(null);

            XElement body = tablix.Element(Ns + "TablixBody");
            Assert.Equal(Join(new List<string> { Inches(1904), Inches(1759), Inches(2201) }), Join(body.Element(Ns + "TablixColumns").Elements().Select(c => c.Element(Ns + "Width").Value)));
            Assert.All(body.Element(Ns + "TablixRows").Elements(), r => Assert.Equal(Inches(651), r.Element(Ns + "Height").Value));
            Assert.All(tablix.Element(Ns + "TablixRowHierarchy").Descendants(Ns + "TablixHeader"), h => Assert.Equal(Inches(1678), h.Element(Ns + "Size").Value));
            Assert.All(tablix.Element(Ns + "TablixColumnHierarchy").Descendants(Ns + "TablixHeader"), h => Assert.Equal(Inches(421), h.Element(Ns + "Size").Value));
            Assert.All(tablix.Descendants(Ns + "Textbox").Select(t => t.Element(Ns + "Style")), s => Assert.Equal("5pt", s.Element(Ns + "PaddingLeft").Value));

            var corner = tablix.Element(Ns + "TablixCorner").Descendants(Ns + "Textbox").ToList();
            Assert.Equal(4, corner.Count);
            Assert.All(corner, t => Assert.Equal("None", t.Element(Ns + "Style").Element(Ns + "Border")?.Element(Ns + "Style")?.Value ?? "None"));
            Assert.All(tablix.Element(Ns + "TablixBody").Descendants(Ns + "Textbox"), t => Assert.Equal("Solid", t.Element(Ns + "Style").Element(Ns + "Border").Element(Ns + "Style").Value));
        }

        [Fact]
        public void EveryCrossTabPropertyHasALedgerDecision()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                string summary = File.ReadAllText(Path.Combine(fixture.Output, Name + ".mapping-summary.txt"));
                Assert.Contains("Unmapped      0", summary, StringComparison.Ordinal);
                Assert.Contains("Expressions compiled: ", summary, StringComparison.Ordinal);
                Assert.Contains("failed (repaired): 0", summary, StringComparison.Ordinal);
                string csv = File.ReadAllText(Path.Combine(fixture.Output, Name + ".mapping.csv"));
                Assert.Contains("CrossTabDefinition/RowGroups[0]/Subtotal,after,Mapped", csv, StringComparison.Ordinal);
                Assert.Contains("CrossTabDefinition/Columns[0]/Size,1904,Mapped,TablixColumn/Width", csv, StringComparison.Ordinal);
                // Every recovered key is decided by a rule of its own, none by the closing sweep.
                Assert.DoesNotContain("recovered cross-tab definition", csv, StringComparison.Ordinal);
                Assert.Contains("CrossTabDefinition/Summaries[0]/Format,\"¥#,##0\",Mapped", csv, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void TotalsBeforeTheGroupComeFirstAndAGroupWithoutATotalHasNone()
        {
            XElement tablix = MapTablix(definition =>
            {
                Group(definition, "RowGroups", 0).Elements("Value").Single(v => (string)v.Attribute("key") == "Subtotal").Value = "before";
                Value(definition, "RowGrandTotal").Value = "before";
                Group(definition, "ColumnGroups", 0).Elements("Value").Single(v => (string)v.Attribute("key") == "Subtotal").Remove();
            });

            Assert.Equal("S(Total)^After{S()},G(=Fields!ProdCat.Value){S(Total)^After,G(=Fields!SubCat.Value)}", Members(tablix, "TablixRowHierarchy"));
            Assert.Equal("G(=Fields!OrderYear.Value){G(=Fields!OrderQtr.Value)},S(Total){S()}", Members(tablix, "TablixColumnHierarchy"));
            XElement body = tablix.Element(Ns + "TablixBody");
            Assert.Equal(Inches(1904) + "," + Inches(2201), Join(body.Element(Ns + "TablixColumns").Elements().Select(c => c.Element(Ns + "Width").Value)));
            Assert.Equal(3, body.Element(Ns + "TablixRows").Elements().Count());
        }

        [Fact]
        public void DateGroupsGroupSortAndPrintByTheirPeriod()
        {
            // Two column groups on one date field, for each year and for each quarter (as the owner's other report has).
            XElement tablix = MapTablix(definition =>
            {
                XElement table = definition.Document.Descendants("Table").Single();
                XElement fields = table.Elements("List").Single(l => (string)l.Attribute("key") == "DataFields");
                XElement orderDate = new XElement(fields.Elements("Item").First());
                orderDate.Elements("Value").Single(v => (string)v.Attribute("key") == "Name").Value = "OrderDate";
                orderDate.Elements("Value").Single(v => (string)v.Attribute("key") == "Type").Value = "crFieldValueTypeDateTimeField";
                orderDate.Elements("Value").Single(v => (string)v.Attribute("key") == "FormulaForm").Value = "{Command.OrderDate}";
                fields.Add(orderDate);
                for (int i = 0; i < 2; i++)
                {
                    XElement group = Group(definition, "ColumnGroups", i);
                    group.Elements("Value").Single(v => (string)v.Attribute("key") == "Field").Value = "{Command.OrderDate}";
                    group.Elements("Value").Where(v => (string)v.Attribute("key") == "HeaderFormat").Remove();
                    group.Add(new XElement("Value", new XAttribute("key", "DateCondition"), i == 0 ? "Annually" : "Quarterly"),
                        new XElement("Value", new XAttribute("key", "HeaderFormat"), i == 0 ? "yyyy" : "M/yyyy"));
                }
            });

            const string Date = "CDate(Fields!OrderDate.Value)";
            string year = "=DateSerial(Year(" + Date + "), 1, 1)";
            string quarter = "=DateSerial(Year(" + Date + "), (DatePart(\"q\", " + Date + ") - 1) * 3 + 1, 1)";
            Assert.Equal("G(" + year + "){G(" + quarter + "),S(Total)},S(Total){S()}", Members(tablix, "TablixColumnHierarchy"));
            var groups = tablix.Element(Ns + "TablixColumnHierarchy").Descendants(Ns + "TablixMember").Where(m => m.Element(Ns + "Group") != null).ToList();
            Assert.Equal(year + "|" + quarter, string.Join("|", groups.Select(m => m.Element(Ns + "SortExpressions").Descendants(Ns + "Value").Single().Value)));
            Assert.Equal("yyyy", RunStyle(Header(tablix, year), "Format"));
            Assert.Equal("M/yyyy", RunStyle(Header(tablix, quarter), "Format"));
        }

        // ----- Helpers -----------------------------------------------------------------------------------------------------

        /// <summary>Maps the fixture (changed by <paramref name="change"/>, given its CrossTabDefinition) and returns the tablix.</summary>
        private static XElement MapTablix(Action<XElement> change)
        {
            using (var fixture = new Fixture(Name))
            {
                string xml = fixture.Xml;
                if (change != null)
                {
                    XDocument document = XDocument.Load(xml);
                    change(document.Descendants("Object").Single(o => (string)o.Attribute("key") == "CrossTabDefinition"));
                    xml = Path.Combine(fixture.Output, "changed", Name + ".report.xml");
                    Directory.CreateDirectory(Path.GetDirectoryName(xml));
                    document.Save(xml);
                }
                new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder }.ConvertXml(xml, fixture.Output);
                return XDocument.Load(Path.Combine(fixture.Output, Name + ".rdl")).Descendants(Ns + "Tablix").Single(t => (string)t.Attribute("Name") == "CrossTab1");
            }
        }

        private static XElement Value(XElement definition, string key) => definition.Elements("Value").Single(v => (string)v.Attribute("key") == key);

        private static XElement Group(XElement definition, string list, int index) =>
            definition.Elements("List").Single(l => (string)l.Attribute("key") == list).Elements("Item").ElementAt(index);

        /// <summary>A hierarchy as text: G(group expression) or S(header text), ^KeepWithGroup, {children}.</summary>
        private static string Members(XElement tablix, string hierarchy) => Members(tablix.Element(Ns + hierarchy).Element(Ns + "TablixMembers"));

        private static string Members(XElement members) => string.Join(",", members.Elements(Ns + "TablixMember").Select(m =>
        {
            XElement group = m.Element(Ns + "Group");
            string text = group != null
                ? "G(" + group.Descendants(Ns + "GroupExpression").Single().Value + ")"
                : "S(" + m.Element(Ns + "TablixHeader").Descendants(Ns + "TextRun").First().Element(Ns + "Value").Value + ")";
            string keep = m.Element(Ns + "KeepWithGroup") == null ? string.Empty : "^" + m.Element(Ns + "KeepWithGroup").Value;
            XElement children = m.Element(Ns + "TablixMembers");
            return text + keep + (children == null ? string.Empty : "{" + Members(children) + "}");
        }));

        /// <summary>The header paragraph whose value is <paramref name="value"/>.</summary>
        private static XElement Header(XElement tablix, string value) =>
            tablix.Descendants(Ns + "TablixHeader").Descendants(Ns + "Paragraph").First(p => p.Descendants(Ns + "Value").Single().Value == value);

        private static string RunStyle(XElement paragraph, string name) =>
            paragraph.Descendants(Ns + "TextRun").Single().Element(Ns + "Style")?.Element(Ns + name)?.Value;
    }
}
