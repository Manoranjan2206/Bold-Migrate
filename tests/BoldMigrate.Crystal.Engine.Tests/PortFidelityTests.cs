using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Port fidelity without the Crystal runtime: each checked-in extraction XML is mapped by the ported pipeline and
    /// every file must be byte-identical to what the improved RptToRdl (built from its current source) wrote for the
    /// same XML, with the Bold Reports load check skipped on both sides.
    /// </summary>
    /// <remarks>
    /// The one difference allowed: <c>rd:ReportID</c> and <c>rd:DataSourceID</c> are new random GUIDs on every run of
    /// either tool, so both sides have them blanked before the comparison. One deliberate departure (T-071): a subreport's
    /// RDL is named by the subreport alone, so G10's golden children are CountrySummary.rdl, CustomerOrders.rdl and
    /// Products.rdl (the improved tool wrote "G10 Subreports_&lt;name&gt;.rdl"), and the main report's ReportName paths
    /// and the mapping summary's file headers follow. A second one (T-071): a suppressed section written as a hidden
    /// tablix row is hidden on its rectangle as well, so the DetailSection1 rectangle in the hidden row of G10's
    /// CountrySummary.rdl and Products.rdl and of G11 Charts.rdl has <c>Visibility/Hidden</c> true. A third one (T-072):
    /// datasets are named as Crystal names the tables. The report's dataset (was "Main") is named after its first table
    /// (Customers, Orders, Products) in every DataSetName, HideDuplicates and scoped aggregate. It selects only the fields
    /// the report uses: a field named only by its own table definition is no longer counted as used, so 4 ledger values
    /// of each such field move from Mapped to NotApplicable in the summaries. Every other table has its own dataset (G02
    /// and G11 Customers, CountrySummary Customers, Products Categories): its used columns, or every column when the
    /// report uses none, which makes those fields Mapped.
    /// <para>
    /// The goldens were written again after the November 2026 changes, each checked in Bold Reports when it was made:
    /// the report header moves once into the RDL page header, without page-1 copies of page header items (G01, G10); a
    /// data report's page header section is a header row of its data table, repeated on every page (G02, G10, G11); a
    /// formula is written in full where it is used, as IIf where both results are safe, not as a calculated field (G02,
    /// G10 CustomerOrders); a table the report uses no field of is left out of the report's query, as Crystal leaves it
    /// out (G02, G11); a one-value bar chart is one series with its bars in the palette's colours (G11); a body rectangle that
    /// reaches the printable width ends 0.01in inside it, its Crystal width kept as RptToRdl.Width (G01, G10, G11: Bold
    /// Reports printed a full-width rectangle holding a bordered box as a page and a blank page).
    /// </para>
    /// </remarks>
    public class PortFidelityTests
    {
        private static readonly Regex DesignerIds = new Regex(
            "(<rd:(?:ReportID|DataSourceID)>)[0-9a-fA-F-]{36}(</rd:(?:ReportID|DataSourceID)>)", RegexOptions.CultureInvariant);

        [Theory]
        [InlineData("G01 Report Items")]
        [InlineData("G02 Field Formats")]
        [InlineData("G10 Subreports")]
        [InlineData("G11 Charts")]
        public void EveryFileMatchesTheImprovedToolByteForByte(string name)
        {
            // SystemDateTimePattern reads CultureInfo.CurrentCulture.DateTimeFormat; goldens were captured under en-US.
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            try
            {
                using (var fixture = new Fixture(name))
                {
                    fixture.Map();

                    string[] golden = Directory.GetFiles(fixture.Golden).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                    string[] written = Directory.GetFiles(fixture.Output, "*.rdl").Concat(Directory.GetFiles(fixture.Output, "*.mapping-summary.txt"))
                        .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                    Assert.Equal(golden, written);

                    foreach (string file in golden)
                    {
                        byte[] expected = File.ReadAllBytes(Path.Combine(fixture.Golden, file));
                        byte[] actual = BlankDesignerIds(File.ReadAllBytes(Path.Combine(fixture.Output, file)));
                        Assert.True(expected.SequenceEqual(actual), file + " differs from the improved tool's output at byte " + FirstDifference(expected, actual));
                    }
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Fact]
        public void TheOnlyBlankedValuesAreTheTwoDesignerGuids()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                fixture.Map();

                // One ReportID per report and one DataSourceID per data source: nothing else is touched.
                string main = File.ReadAllText(Path.Combine(fixture.Output, "G10 Subreports.rdl"));
                Assert.Equal(2, DesignerIds.Matches(main).Count);
            }
        }

        private static byte[] BlankDesignerIds(byte[] rdl) =>
            Encoding.UTF8.GetBytes(DesignerIds.Replace(Encoding.UTF8.GetString(rdl), "${1}00000000-0000-0000-0000-000000000000${2}"));

        private static int FirstDifference(byte[] a, byte[] b)
        {
            int length = Math.Min(a.Length, b.Length);
            for (int i = 0; i < length; i++)
            {
                if (a[i] != b[i])
                    return i;
            }
            return length;
        }
    }
}
