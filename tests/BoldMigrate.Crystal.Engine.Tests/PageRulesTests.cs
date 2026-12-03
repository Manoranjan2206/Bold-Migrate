using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// A vertical line from the page header down to the page footer (SLI.rpt's page frame and column lines): Crystal draws
    /// it on every page, through the space below the last row. RDL items stay in their band, so the part in the page
    /// header section is a line there, and each row of the data table below it and the page footer draw it on their
    /// background images: the table's column borders, which move with the rows (a background over the whole body did not
    /// line up with the rows in Bold Reports' web viewer). Checked in Bold Reports with SLI.rpt: the frame and the column
    /// lines run through the column titles and every goods line, as in Crystal.
    /// </summary>
    public class PageRulesTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        /// <summary>G02 with a vertical line at 1in from the page header section's top into the page footer section.</summary>
        private static XDocument Map(Fixture fixture, double footerBottom)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            XElement line = new XElement(xml.Descendants("ReportItem").First(i => (string)i.Attribute("name") == "Line3"));
            void Set(string key, object value) => line.Elements("Value").Single(v => (string)v.Attribute("key") == key).Value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            line.SetAttributeValue("name", "Rule1");
            Set("Name", "Rule1");
            Set("Left", 1440);
            Set("Right", 1440);
            Set("Width", 0);
            Set("Top", 0);
            Set("Height", 2000);
            Set("Bottom", footerBottom);
            Set("LineThickness", 20);
            Set("LineColor", 0);
            Set("EndSectionName", "PageFooterSection1");
            xml.Descendants("ReportItem").First(i => (string)i.Attribute("name") == "Line3").AddAfterSelf(line);
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null).ConvertXml(copy, fixture.Output, fixture.Name);
            return XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));
        }

        private static Bitmap Image(XDocument rdl, XElement owner)
        {
            string name = owner.Element(Ns + "Style").Element(Ns + "BackgroundImage").Element(Ns + "Value").Value;
            XElement embedded = rdl.Descendants(Ns + "EmbeddedImage").Single(e => (string)e.Attribute("Name") == name);
            Assert.Equal("image/png", embedded.Element(Ns + "MIMEType").Value);
            return new Bitmap(new MemoryStream(Convert.FromBase64String(embedded.Element(Ns + "ImageData").Value)));
        }

        private static bool Dark(Bitmap image, int x, int y) => Enumerable.Range(x - 3, 7).Any(px => px >= 0 && px < image.Width && image.GetPixel(px, y).GetBrightness() < 0.5f);

        [Fact]
        public void TheLineIsALineInThePageHeaderAndTheBackgroundOfEveryRowBelowItAndOfTheFooter()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument rdl = Map(fixture, footerBottom: 200);

                // The part in the page header section is a line item there; none is in the rows or the page footer.
                Assert.Single(rdl.Descendants(Ns + "Line"), l => ((string)l.Attribute("Name")).StartsWith("Rule1", StringComparison.Ordinal));
                XElement footer = rdl.Descendants(Ns + "PageFooter").Single();
                Assert.DoesNotContain(footer.Descendants(Ns + "Line"), l => ((string)l.Attribute("Name")).StartsWith("Rule1", StringComparison.Ordinal));
                // The body itself has no background: the rows carry the line.
                Assert.Null(rdl.Descendants(Ns + "Body").Single().Element(Ns + "Style")?.Element(Ns + "BackgroundImage"));

                // Every row below the page header section draws it over its full height, repeated down a row that grows.
                foreach (string section in new[] { "DetailSection1", "DetailArea1Section1", "DetailArea1Section2" })
                {
                    XElement row = rdl.Descendants(Ns + "Rectangle").Single(r => (string)r.Attribute("Name") == section);
                    Assert.Equal("RepeatY", row.Element(Ns + "Style").Element(Ns + "BackgroundImage").Element(Ns + "BackgroundRepeat").Value);
                    using (Bitmap image = Image(rdl, row))
                    {
                        Assert.True(Dark(image, 96, 0));
                        Assert.True(Dark(image, 96, image.Height - 1));
                        Assert.False(Dark(image, 192, 0));
                    }
                }
                // The page header section has no background: its part is the line item.
                Assert.Null(rdl.Descendants(Ns + "Rectangle").Single(r => (string)r.Attribute("Name") == "PageHeaderSection2").Element(Ns + "Style")?.Element(Ns + "BackgroundImage"));

                // The page footer's image draws it at 1in from the footer's top to where it ends (200 twips), not below. It is
                // 96 dpi, as Bold's designer draws a background image pixel for pixel: 1in is 96 pixels there and in the PDF.
                using (Bitmap foot = Image(rdl, footer))
                {
                    // PNG stores dots per metre: 96 dpi reads back as 95.999.
                    Assert.Equal(96, Math.Round(foot.HorizontalResolution));
                    Assert.True(Dark(foot, 96, 2));
                    Assert.False(Dark(foot, 192, 2));
                    Assert.False(Dark(foot, 96, foot.Height - 2));
                    // One pixel wide (1pt).
                    Assert.Equal(1, Enumerable.Range(90, 13).Count(px => foot.GetPixel(px, 2).GetBrightness() < 0.5f));
                }
                Assert.Contains(File.ReadAllLines(Path.Combine(fixture.Output, fixture.Name + ".mapping.csv")),
                    l => l.StartsWith("(main),ReportItem,Rule1,EndSectionName,", StringComparison.Ordinal) && l.Contains(",Approximated,") && l.Contains("in each row below it"));
            }
        }

        [Fact]
        public void WithoutSuchALineNeitherBandHasABackgroundImage()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                fixture.Map();
                XDocument rdl = XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));

                Assert.Empty(rdl.Descendants(Ns + "BackgroundImage"));
            }
        }
    }
}
