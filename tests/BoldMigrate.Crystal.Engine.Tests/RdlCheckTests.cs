using System;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// The RDL the engine writes: its namespace, and the checks before writing that repair an expression which would
    /// stop the report from running.
    /// </summary>
    public class RdlCheckTests
    {
        private const string RdlNamespace = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        [Theory]
        [InlineData("G01 Report Items")]
        [InlineData("G10 Subreports")]
        public void EveryRdlWrittenIsAnRdl2016Report(string name)
        {
            using (var fixture = new Fixture(name))
            {
                Pipeline pipeline = fixture.Map();

                Assert.NotEmpty(pipeline.Results);
                foreach (RdlResult result in pipeline.Results)
                {
                    XElement root = XDocument.Load(result.RdlPath).Root;
                    Assert.Equal(XName.Get("Report", RdlNamespace), root.Name);
                }
            }
        }

        [Fact]
        public void AnExpressionThatDoesNotCompileIsRepairedAndReported()
        {
            XNamespace ns = RdlNamespace;
            var rdl = new XDocument(
                new XElement(ns + "Report",
                    new XElement(ns + "ReportSections", new XElement(ns + "ReportSection", new XElement(ns + "Body", new XElement(ns + "ReportItems",
                        new XElement(ns + "Textbox", new XAttribute("Name", "Amount"),
                            new XElement(ns + "Paragraphs", new XElement(ns + "Paragraph", new XElement(ns + "TextRuns", new XElement(ns + "TextRun",
                                // Known bad: "+*" is not VB. A value cannot fall back to a default, so it is emptied.
                                new XElement(ns + "Value", "=Fields!Amount.Value +* 2"),
                                new XElement(ns + "Style",
                                    // Known bad: a comparison with no right-hand side. A style property is removed.
                                    new XElement(ns + "Color", "=IIf(Fields!Amount.Value >, \"Red\", \"Black\")"),
                                    new XElement(ns + "FontWeight", "=IIf(Fields!Amount.Value > 0, \"Bold\", \"Normal\")")))))))))))));

            XDocument repaired = RdlChecks.Check(rdl, null, out RdlCheckResult result);

            Assert.Equal(3, result.Expressions);
            Assert.Equal(new[] { "Emptied", "Removed (default applies)" }, result.ExpressionFailures.Select(f => f.Repair).OrderBy(r => r, StringComparer.Ordinal));
            Assert.All(result.ExpressionFailures, f => Assert.False(string.IsNullOrEmpty(f.Error)));

            XElement run = repaired.Descendants(ns + "TextRun").Single();
            Assert.Equal("=\"\"", run.Element(ns + "Value").Value);
            Assert.Null(run.Element(ns + "Style").Element(ns + "Color"));
            Assert.Equal("=IIf(Fields!Amount.Value > 0, \"Bold\", \"Normal\")", run.Element(ns + "Style").Element(ns + "FontWeight").Value);
            Assert.Null(result.CodeError);
        }

        [Fact]
        public void TheWrittenBytesAreUtf8WithoutAByteOrderMark()
        {
            var rdl = new XDocument(new XElement(XName.Get("Report", RdlNamespace)));

            byte[] bytes = RdlChecks.Bytes(rdl);

            Assert.Equal((byte)'<', bytes[0]);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
            Assert.Contains("xmlns=\"" + RdlNamespace + "\"", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        }
    }
}
