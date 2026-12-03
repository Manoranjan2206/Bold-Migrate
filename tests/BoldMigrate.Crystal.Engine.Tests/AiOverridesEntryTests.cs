using System;
using System.IO;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// The engine entry the console's AI attempts use (<see cref="CrystalReportToSSRSConverterEngine.ConvertXmlWithResults"/>,
    /// through its license-free core <see cref="CrystalReportToSSRSConverterEngine.MapXml"/>): an existing extraction XML
    /// mapped again with the AI assistant's overrides file.
    /// </summary>
    public class AiOverridesEntryTests
    {
        // G02's formula {@SignedFreight} is "{Orders.Freight} - 250"; the converter writes it in full where it is used.
        private const string Converted = "<Value>=(Fields!Freight.Value - 250)</Value>";
        private const string Overridden = "<Value>=(Fields!Freight.Value - 999)</Value>";

        private const string Overrides =
            "{\"Formulas\":[{\"Report\":\"(main)\",\"Name\":\"SignedFreight\",\"Expression\":\"=Fields!Freight.Value - 999\",\"Exact\":true,\"Note\":\"test\"}]}";

        [Fact]
        public void WithoutOverridesTheConvertersOwnExpressionIsWritten()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                string rdl = Path.Combine(fixture.Output, "G02.rdl");

                CrystalReportToSSRSConverterEngine.MapXml(fixture.Xml, rdl, null, false, null);

                string text = File.ReadAllText(rdl);
                Assert.Contains(Converted, text, StringComparison.Ordinal);
                Assert.DoesNotContain(Overridden, text, StringComparison.Ordinal);
                Assert.False(File.Exists(Path.Combine(fixture.Output, "G02.ai-context.json")));
            }
        }

        [Fact]
        public void AFormulaOverrideChangesTheWrittenRdlAndIsNotedInTheLedger()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                string overrides = Path.Combine(fixture.Output, "ai-overrides.json");
                File.WriteAllText(overrides, Overrides);
                string rdl = Path.Combine(fixture.Output, "attempt", "G02.rdl");

                var results = CrystalReportToSSRSConverterEngine.MapXml(fixture.Xml, rdl, overrides, false, null);

                string text = File.ReadAllText(rdl);
                Assert.Contains(Overridden, text, StringComparison.Ordinal);
                Assert.DoesNotContain(Converted, text, StringComparison.Ordinal);
                Assert.Equal(rdl, results[0].RdlPath);
                Assert.Contains("AI-assisted translation", File.ReadAllText(Path.Combine(fixture.Output, "attempt", "G02.mapping.csv")), StringComparison.Ordinal);
            }
        }

        [Fact]
        public void WriteAiContextWritesTheNamesFileNextToTheRdl()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                CrystalReportToSSRSConverterEngine.MapXml(fixture.Xml, Path.Combine(fixture.Output, "G02.rdl"), null, true, null);

                string context = File.ReadAllText(Path.Combine(fixture.Output, "G02.ai-context.json"));
                Assert.Contains("\"(main)\":", context, StringComparison.Ordinal);
                Assert.Contains("\"rdl\":\"G02.rdl\"", context, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void AMissingOverridesFileIsAnErrorNotASilentPlainConversion()
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                Assert.Throws<FileNotFoundException>(() =>
                    CrystalReportToSSRSConverterEngine.MapXml(fixture.Xml, Path.Combine(fixture.Output, "G02.rdl"), Path.Combine(fixture.Output, "missing.json"), false, null));
            }
        }
    }
}
