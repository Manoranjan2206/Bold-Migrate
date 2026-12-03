using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// A page header whose sections show on page 1 only ("PageNumber &lt;&gt; 1" suppresses them) or on the later pages only
    /// ("PageNumber = 1"), as BOL_w_PC_Count.rpt's: Crystal prints page 1's block and the column headers on page 1, and a
    /// compact header with the column headers on the pages after it. RDL keeps the space of a hidden page-header item and
    /// Bold's PDF draws nothing of a rectangle in a repeated row, so page 1's sections and the column headers are the data
    /// table's first rows, printed once, and the page header (the later pages' sections and a copy of the column headers)
    /// is not printed on page 1. Checked in Bold Reports: the customer's report prints 2 pages, as in Crystal.
    /// </summary>
    public class PageHeaderSplitTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        /// <summary>A copy of G02's page header section (its items renamed) suppressed by <paramref name="formula"/>.</summary>
        private static XElement Copy(XElement section, string name, string formula)
        {
            XElement copy = new XElement(section);
            copy.SetAttributeValue("name", name);
            copy.Elements("Value").Single(v => (string)v.Attribute("key") == "Name").Value = name;
            foreach (XElement item in copy.Descendants("ReportItem"))
            {
                string renamed = (string)item.Attribute("name") + "_" + name;
                item.SetAttributeValue("name", renamed);
                foreach (XElement own in item.Elements("Value").Where(v => (string)v.Attribute("key") == "Name"))
                {
                    own.Value = renamed;
                }
            }
            XElement format = copy.Elements("Object").Single(o => (string)o.Attribute("key") == "Format");
            format.Elements("Value").Single(v => (string)v.Attribute("key") == "EnableSuppress").Value = "true";
            format.Add(new XElement("Object", new XAttribute("key", "ConditionFormulas"),
                new XElement("Object", new XAttribute("key", "crSectionAreaConditionFormulaTypeEnableSuppress"),
                    new XElement("Value", new XAttribute("key", "Syntax"), "crFormulaSyntaxCrystal"),
                    new XElement("Value", new XAttribute("key", "Text"), formula))));
            return copy;
        }

        private static XDocument Map(Fixture fixture, bool laterPages)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            XElement section = xml.Descendants("Section").Single(s => (string)s.Attribute("name") == "PageHeaderSection2");
            // Page 1's block, then (optionally) the later pages' header, then the column headers (shown on every page).
            section.AddBeforeSelf(Copy(section, "PageOne", "PageNumber <> 1"));
            if (laterPages)
            {
                section.AddBeforeSelf(Copy(section, "LaterPages", "PageNumber = 1"));
            }
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null).ConvertXml(copy, fixture.Output, fixture.Name);
            return XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));
        }

        private static XElement Named(XDocument rdl, string name) => rdl.Descendants().Single(e => (string)e.Attribute("Name") == name);

        [Fact]
        public void PageOnesSectionsAndTheColumnHeadersAreTheTablesFirstRowsPrintedOnce()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument rdl = Map(fixture, laterPages: true);

                XElement tablix = rdl.Descendants(Ns + "Tablix").Single();
                Assert.Same(tablix, Named(rdl, "PageOne").Ancestors(Ns + "Tablix").Single());
                Assert.Same(tablix, Named(rdl, "PageHeaderSection2").Ancestors(Ns + "Tablix").Single());
                // Printed once: not repeated, and page 1's block has no page-number condition (none is evaluated in the body).
                Assert.Empty(tablix.Descendants(Ns + "RepeatOnNewPage"));
                Assert.DoesNotContain("Globals!PageNumber", tablix.ToString(), StringComparison.Ordinal);
            }
        }

        [Fact]
        public void ThePageHeaderHoldsTheLaterPagesSectionsAndTheColumnHeadersAndSkipsPageOne()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument rdl = Map(fixture, laterPages: true);

                XElement header = rdl.Descendants(Ns + "PageHeader").Single();
                Assert.Equal("false", header.Element(Ns + "PrintOnFirstPage").Value);
                Assert.Equal(new[] { "LaterPages", "PageHeaderSection2_Pages" },
                    header.Element(Ns + "ReportItems").Elements(Ns + "Rectangle").Select(r => (string)r.Attribute("Name")));
                // The copy's items have names of their own.
                Assert.DoesNotContain(rdl.Descendants().Where(e => e.Attribute("Name") != null && e.Name != Ns + "CustomProperty" && e.Name != Ns + "Group")
                    .GroupBy(e => (string)e.Attribute("Name") + "|" + e.Name.LocalName), g => g.Count() > 1);
                Assert.Contains(File.ReadAllLines(Path.Combine(fixture.Output, fixture.Name + ".mapping.csv")),
                    l => l.StartsWith("(main),Section,PageOne,Height,", StringComparison.Ordinal) && l.Contains("printed once, below the report header"));
            }
        }

        [Fact]
        public void WithoutAPageOneSectionTheColumnHeadersRepeatAsBefore()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                fixture.Map();
                XDocument rdl = XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));

                Assert.Equal("true", rdl.Descendants(Ns + "RepeatOnNewPage").Single().Value);
            }
        }
    }
}
