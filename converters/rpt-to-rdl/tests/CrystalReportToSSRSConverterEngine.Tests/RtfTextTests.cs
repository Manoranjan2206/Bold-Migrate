using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;
using Microsoft.VisualBasic;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// A field whose value Crystal interprets as RTF (StringFormat/TextFormat = crTextFormatRTFText), without the Crystal
    /// runtime: edited copies of the G02 Field Formats extraction with Field35 ({Orders.Status}) and Field38 (the report
    /// title) set to RTF. The run is written with MarkupType HTML and its value goes through the report-code function
    /// Code.RtfToHtml, which converts the RTF to the HTML subset Bold Reports renders; the second half of the class
    /// compiles that generated function and runs it on sample RTF.
    /// </summary>
    public class RtfTextTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "G02 Field Formats";
        private const string StatusField = "Field35";
        private const string TitleField = "Field38";

        /// <summary>Maps a copy of G02 with the given fields' text format set to RTF; returns the main RDL's path.</summary>
        private static string MapRtf(Fixture fixture, bool wordWrap = true, params string[] fields)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            foreach (string name in fields)
            {
                XElement field = xml.Descendants("ReportItem").Single(e => (string)e.Attribute("name") == name);
                XElement textFormat = Value(field, "TextFormat");
                Assert.Equal("crTextFormatStandardText", textFormat.Value);
                textFormat.Value = "crTextFormatRTFText";
                if (!wordWrap)
                {
                    Value(field, "EnableWordWrap").Value = "false";
                }
            }
            string copy = Path.Combine(fixture.Output, "edited", Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder };
            pipeline.ConvertXml(copy, fixture.Output, Name);
            return Path.Combine(fixture.Output, Name + ".rdl");
        }

        private static XElement Value(XElement owner, string key) =>
            owner.Descendants("Value").Single(v => (string)v.Attribute("key") == key);

        private static XElement Run(XDocument rdl, string field) =>
            rdl.Descendants(Ns + "Textbox").Single(t => (string)t.Attribute("Name") == field).Descendants(Ns + "TextRun").Single();

        private static string TextFormatLedgerLine(Fixture fixture, string field) =>
            File.ReadAllLines(Path.Combine(fixture.Output, Name + ".mapping.csv"))
                .Single(l => l.Contains("," + field + ",") && l.Contains("StringFormat/TextFormat"));

        /// <summary>
        /// Reads the RDL through Bold Reports' RDL object model (as RdlChecks does) and returns what it does not know.
        /// RdlChecks keeps the first load outcome for the process, and the fixture mappings load without the Bold
        /// assembly, so the test loads the model itself.
        /// </summary>
        private static List<string> BoldUnknown(string rdlPath)
        {
            Assembly bold = Assembly.LoadFrom(CrystalReportToSSRSConverterEngine.BoldAssemblyPath);
            var serializer = new XmlSerializer(bold.GetType("BoldReports.RDL.DOM.ReportDefinition", throwOnError: true), Ns.NamespaceName);
            var unknown = new List<string>();
            serializer.UnknownElement += (s, e) => unknown.Add("element " + e.Element.Name);
            serializer.UnknownAttribute += (s, e) =>
            {
                if (e.Attr.NamespaceURI != "http://www.w3.org/2000/xmlns/" && e.Attr.NamespaceURI != "http://www.w3.org/2001/XMLSchema-instance")
                {
                    unknown.Add("attribute " + e.Attr.Name);
                }
            };
            using (XmlReader reader = XmlReader.Create(rdlPath))
            {
                Assert.NotNull(serializer.Deserialize(reader));
            }
            return unknown.Where(u => !u.Contains("rd:")).ToList();
        }

        // ----- The mapping -------------------------------------------------------------------------------------------

        [Fact]
        public void AnRtfFieldIsAnHtmlRunWhoseValueGoesThroughTheReportCodeConverter()
        {
            using (var fixture = new Fixture(Name))
            {
                XDocument rdl = XDocument.Load(MapRtf(fixture, true, StatusField));

                XElement run = Run(rdl, StatusField);
                Assert.Equal("HTML", run.Element(Ns + "MarkupType").Value);
                Assert.Equal("=Code.RtfToHtml(Fields!Status.Value)", run.Element(Ns + "Value").Value);
                string line = TextFormatLedgerLine(fixture, StatusField);
                Assert.Contains(",crTextFormatRTFText,Approximated,", line, StringComparison.Ordinal);
                Assert.Contains("MarkupType (HTML)", line, StringComparison.Ordinal);
                Assert.Contains("font names, paragraph alignment", line, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void TheReportCodeHoldsTheConverterOnceForEveryRtfField()
        {
            using (var fixture = new Fixture(Name))
            {
                XDocument rdl = XDocument.Load(MapRtf(fixture, true, StatusField, TitleField));

                Assert.Equal("=Code.RtfToHtml(Fields!Status.Value)", Run(rdl, StatusField).Element(Ns + "Value").Value);
                // The report title is fixed text: it goes through the converter too (RTF text in it is still RTF).
                Assert.Equal("=Code.RtfToHtml(\"Field Formats\")", Run(rdl, TitleField).Element(Ns + "Value").Value);
                Assert.Equal("HTML", Run(rdl, TitleField).Element(Ns + "MarkupType").Value);
                string code = rdl.Root.Element(Ns + "Code").Value;
                Assert.Single(code.Split(new[] { "Public Function RtfToHtml(" }, StringSplitOptions.None).Skip(1));
            }
        }

        [Fact]
        public void TheReportWithRtfPassesTheChecksAndBoldReportsReadsIt()
        {
            using (var fixture = new Fixture(Name))
            {
                string path = MapRtf(fixture, true, StatusField, TitleField);

                RdlChecks.Check(XDocument.Load(path, LoadOptions.PreserveWhitespace), null, out RdlCheckResult result);
                Assert.Null(result.CodeError);
                Assert.Empty(result.ExpressionFailures);
                Assert.Empty(result.DuplicateNames);
                Assert.Empty(BoldUnknown(path));
            }
        }

        [Fact]
        public void AnRtfFieldWithoutWordWrapKeepsItsTagsAndMakesOnlyItsTextSpacesNonBreaking()
        {
            using (var fixture = new Fixture(Name))
            {
                XDocument rdl = XDocument.Load(MapRtf(fixture, false, StatusField));

                // The plain-text rule (Replace the spaces of the whole value) would break the HTML tags.
                Assert.Equal("=Code.RtfToHtml(Fields!Status.Value, True)", Run(rdl, StatusField).Element(Ns + "Value").Value);
            }
        }

        [Fact]
        public void AnHtmlFieldIsUnchanged()
        {
            using (var fixture = new Fixture(Name))
            {
                XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
                Value(xml.Descendants("ReportItem").Single(e => (string)e.Attribute("name") == StatusField), "TextFormat").Value = "crTextFormatHTMLText";
                string copy = Path.Combine(fixture.Output, "edited", Name + ".report.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                xml.Save(copy, SaveOptions.DisableFormatting);
                new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder }.ConvertXml(copy, fixture.Output, Name);
                XDocument rdl = XDocument.Load(Path.Combine(fixture.Output, Name + ".rdl"));

                XElement run = Run(rdl, StatusField);
                Assert.Equal("HTML", run.Element(Ns + "MarkupType").Value);
                Assert.Equal("=Fields!Status.Value", run.Element(Ns + "Value").Value);
                Assert.DoesNotContain("RtfToHtml", rdl.Root.Element(Ns + "Code").Value, StringComparison.Ordinal);
            }
        }

        // ----- The conversion (the generated VB function, compiled and run) ------------------------------------------

        private static readonly Lazy<object> ReportCode = new Lazy<object>(CompileReportCode);

        /// <summary>
        /// Compiles the &lt;Code&gt; of a mapped report the way the report-code check does (Option Strict Off, System and
        /// Microsoft.VisualBasic) and returns an instance of it.
        /// </summary>
        private static object CompileReportCode()
        {
            string code;
            using (var fixture = new Fixture(Name))
            {
                code = XDocument.Load(MapRtf(fixture, true, StatusField)).Root.Element(Ns + "Code").Value;
            }
            string source = "Option Strict Off\nOption Explicit On\nImports System\nImports Microsoft.VisualBasic\nPublic Class ReportCode\n" +
                            code.Replace("\r\n", "\n") + "\nEnd Class\n";
            using (var provider = new VBCodeProvider())
            {
                var options = new CompilerParameters { GenerateInMemory = true, GenerateExecutable = false };
                options.ReferencedAssemblies.Add("System.dll");
                options.ReferencedAssemblies.Add("Microsoft.VisualBasic.dll");
                CompilerResults compiled = provider.CompileAssemblyFromSource(options, source);
                Assert.Empty(compiled.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Select(e => e.Line + ": " + e.ErrorText));
                return Activator.CreateInstance(compiled.CompiledAssembly.GetType("ReportCode"));
            }
        }

        private static object ToHtml(object value, bool oneLine = false) =>
            ReportCode.Value.GetType().GetMethod("RtfToHtml").Invoke(ReportCode.Value, new[] { value, oneLine });

        [Theory]
        // Paragraphs: \par ends one (the last one's \par adds no line); an empty paragraph is an empty line.
        [InlineData(@"{\rtf1\ansi First paragraph\par Second paragraph\par}", "First paragraph<br>Second paragraph")]
        [InlineData(@"{\rtf1\ansi a\par\par b}", "a<br><br>b")]
        // \line breaks the line inside a paragraph; \tab is a tab.
        [InlineData(@"{\rtf1 a\line b\tab c}", "a<br>b\tc")]
        // Bold, italic, underline and strikethrough runs; a control word's delimiting space is not text.
        [InlineData(@"{\rtf1\ansi Normal \b bold\b0  and \i italic\i0  and \ul under\ulnone  and \strike struck\strike0 .}",
                    "Normal <b>bold</b> and <i>italic</i> and <u>under</u> and <span style=\"text-decoration:line-through\">struck</span>.")]
        // Colours from the colour table (\cf0 is the automatic colour).
        [InlineData(@"{\rtf1{\colortbl ;\red255\green0\blue0;\red0\green128\blue0;}Plain \cf1 red\cf2  green\cf0  auto}",
                    "Plain <span style=\"color:#FF0000\">red</span><span style=\"color:#008000\"> green</span> auto")]
        // Font size in half-points.
        [InlineData(@"{\rtf1 \fs28 Big \fs21 half}", "<span style=\"font-size:14pt\">Big </span><span style=\"font-size:10.5pt\">half</span>")]
        // \'hh (Windows-1252) and \uN with its replacement character skipped.
        [InlineData(@"{\rtf1 Caf\'e9 and caf\u233?, \'93q\'94}", "Caf\u00e9 and caf\u00e9, \u201cq\u201d")]
        // \uc0: no replacement character; a negative \u is the code minus 65536.
        [InlineData(@"{\rtf1\uc0\u8364 5 \u-3913 }", "\u20ac5 \uf0b7")]
        // Escaped backslash and braces; HTML special characters escaped.
        [InlineData(@"{\rtf1 a\\b \{c\}}", "a\\b {c}")]
        [InlineData(@"{\rtf1 1 < 2 & 3 > 2}", "1 &lt; 2 &amp; 3 &gt; 2")]
        // Nested groups scope the formatting and restore it when they end.
        [InlineData(@"{\rtf1 a {\b b {\i c} d} e}", "a <b>b </b><b><i>c</i></b><b> d</b> e")]
        // A WordPad/Crystal header: font table, colour table and \* destinations are skipped.
        [InlineData(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033{\fonttbl{\f0\fnil\fcharset0 Arial;}}{\colortbl ;\red0\green0\blue255;}" +
                    @"{\*\generator Riched20 10.0.19041;}\viewkind4\uc1\pard\f0\fs20 Hello \cf1\b World\cf0\b0\par}",
                    "<span style=\"font-size:10pt\">Hello </span><span style=\"font-size:10pt;color:#0000FF\"><b>World</b></span>")]
        // \plain resets the character formatting.
        [InlineData(@"{\rtf1 \b\i x\plain y}", "<b><i>x</i></b>y")]
        // A value that is not RTF is plain text: escaped, line ends as line breaks.
        [InlineData("Tom & Jerry <3\r\nNext", "Tom &amp; Jerry &lt;3<br>Next")]
        public void RtfBecomesTheHtmlBoldReportsRenders(string rtf, string html)
        {
            Assert.Equal(html, ToHtml(rtf));
        }

        [Fact]
        public void NothingAndDbNullStayNothing()
        {
            Assert.Null(ToHtml(null));
            Assert.Null(ToHtml(DBNull.Value));
        }

        [Fact]
        public void WithoutWordWrapOnlyTheTextSpacesBecomeNonBreaking()
        {
            Assert.Equal("a\u00a0<b>b\u00a0c</b>", ToHtml(@"{\rtf1 a \b b c}", oneLine: true));
            Assert.Equal("a\u00a0b", ToHtml("a b", oneLine: true));
        }
    }
}
