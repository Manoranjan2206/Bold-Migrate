using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    public sealed class CrystalEngineHardeningTests
    {
        [Fact]
        public void SecretRedactorMasksConnectionStringsTokensAndKeys()
        {
            const string raw =
                "Server=db;Password=MyP@ssw0rd!;Authorization: Bearer abcdef1234567890; " +
                "{\"licenseKey\":\"BOLD-SECRET-KEY\",\"anthropicApiKey\":\"sk-ant-api03-secretvalue12345\"}";

            string redacted = CrystalSecretRedactor.RedactSecrets(raw);

            Assert.DoesNotContain("MyP@ssw0rd!", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("abcdef1234567890", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("BOLD-SECRET-KEY", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-ant-api03-secretvalue12345", redacted, StringComparison.Ordinal);
            Assert.Contains("[redacted]", redacted, StringComparison.Ordinal);
        }

        private sealed class UnlicensedEngine : CrystalReportToSSRSConverterEngine
        {
            public override bool LicenseValidation() => false;
        }

        [Fact]
        public void ConvertWithResultsThrowsCrystalConversionAbortExceptionInsteadOfExitingOnInvalidLicense()
        {
            var engine = new UnlicensedEngine();
            CrystalConversionAbortException ex = Assert.Throws<CrystalConversionAbortException>(
                () => engine.ConvertWithResults("missing.rpt", Path.Combine(Path.GetTempPath(), "out.rdl")));

            Assert.Equal("LIC-001", ex.ErrorCode);
        }

        [Fact]
        public void ConvertWithResultsRunsUnlicensedWhenTheHostAllowsIt()
        {
            // A Bold Reports license is recommended, not required: the worker probes it, warns, and
            // sets AllowUnlicensed so an evaluation can still convert. The conversion then fails for
            // its own reason (the .rpt below does not exist) rather than on LIC-001.
            var engine = new UnlicensedEngine { AllowUnlicensed = true };

            Exception ex = Record.Exception(
                () => engine.ConvertWithResults("missing.rpt", Path.Combine(Path.GetTempPath(), "out.rdl")));

            Assert.NotNull(ex);
            Assert.False(ex is CrystalConversionAbortException abort && abort.ErrorCode == "LIC-001",
                "A missing license must no longer abort the conversion.");
        }

        [Fact]
        public void XmlDataFileAndDataMapperRejectDtdEntities()
        {
            string tempXml = Path.Combine(Path.GetTempPath(), "xxe-probe-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tempXml, "<!DOCTYPE root [<!ENTITY test \"abc\">]><root><row><id>1</id></row></root>");

                Assert.Null(XmlDataFile.Read(tempXml));
                Assert.Null(DataMapper.XmlElementPath(tempXml, "row"));
            }
            finally
            {
                if (File.Exists(tempXml))
                {
                    File.Delete(tempXml);
                }
            }
        }

        [Theory]
        [InlineData("None", "=Nothing", false)]
        [InlineData("Annotation", "=Nothing", true)]
        [InlineData("Visible", "=\"[BOLDMIGRATE: formula not converted — see fidelity report]\"", true)]
        public void MarkerStyleControlsUntranslatedFormulaPlaceholderAndAnnotation(string markerStyle, string expectedValue, bool expectAttribute)
        {
            using (var fixture = new Fixture("G02 Field Formats"))
            {
                XDocument doc = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
                XElement main = doc.Root.Element("MainReport");
                XElement field = main.Descendants("ReportItem")
                    .First(i => (string)i.Attribute("kind") == "crReportObjectKindField");
                field.Elements("Value").First(v => (string)v.Attribute("key") == "DataSource").Value = "{@NonExistentBrokenFormula}";

                string modifiedXml = Path.Combine(fixture.Output, "MarkerInput.report.xml");
                string rdlPath = Path.Combine(fixture.Output, "MarkerOut.rdl");
                doc.Save(modifiedXml);

                var results = CrystalReportToSSRSConverterEngine.MapXml(
                    modifiedXml,
                    rdlPath,
                    aiOverridesPath: null,
                    writeAiContext: false,
                    boldAssembly: CrystalReportToSSRSConverterEngine.BoldAssemblyPath,
                    dataFolders: null,
                    markerStyle: markerStyle,
                    out _);

                Assert.Single(results);
                Assert.True(string.IsNullOrEmpty(results[0].Checks.BoldError), results[0].Checks.BoldError);

                XDocument outDoc = XDocument.Load(rdlPath);
                XNamespace ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
                XNamespace rd = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";

                XElement textbox = outDoc.Descendants(ns + "Textbox")
                    .FirstOrDefault(e => e.Descendants(ns + "Value").Any(v => v.Value == expectedValue));
                Assert.NotNull(textbox);

                XAttribute markerAttr = textbox.Attribute(rd + "BoldMigrateMarker");
                Assert.Equal(expectAttribute, markerAttr != null);
            }
        }

        [Fact]
        public async Task OTelReportContextUsesAsyncLocalPerExecutionFlow()
        {
            OTelLoggerSetup.ClearCurrentReportName();
            string seenA = null;
            string seenB = null;

            await Task.WhenAll(
                Task.Run(async () =>
                {
                    OTelLoggerSetup.SetCurrentReportName("ReportA");
                    await Task.Delay(25);
                    seenA = OTelLoggerSetup.GetCurrentReportName();
                }),
                Task.Run(async () =>
                {
                    OTelLoggerSetup.SetCurrentReportName("ReportB");
                    await Task.Delay(25);
                    seenB = OTelLoggerSetup.GetCurrentReportName();
                }));

            Assert.Equal("ReportA", seenA);
            Assert.Equal("ReportB", seenB);
        }

        [Fact]
        public void SafeCrystalXmlAndConvertersRejectDtdEntities()
        {
            const string xxeRdl =
                "<!DOCTYPE Report [<!ENTITY secret SYSTEM \"file:///etc/passwd\">]>" +
                "<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\">" +
                "<Name>&secret;</Name></Report>";
            byte[] xxeBytes = System.Text.Encoding.UTF8.GetBytes(xxeRdl);

            Assert.Throws<XmlException>(() => SafeCrystalXml.Parse(xxeRdl));
            Assert.Throws<XmlException>(() => SafeCrystalXml.LoadBytes(xxeBytes));
            Assert.Throws<XmlException>(() => Formula.RdlExpressionValidator.ValidateAndRepair(xxeBytes, out _));

            string tempXml = Path.Combine(Path.GetTempPath(), "xxe-file-" + Guid.NewGuid().ToString("N") + ".rdl");
            try
            {
                File.WriteAllBytes(tempXml, xxeBytes);
                Assert.Throws<XmlException>(() => SafeCrystalXml.LoadFile(tempXml));
            }
            finally
            {
                if (File.Exists(tempXml)) File.Delete(tempXml);
            }

            var overrides = new AiOverrides();
            overrides.Edits.Add(new AiOverrides.TextEdit
            {
                Id = "xxe-edit",
                Report = "(main)",
                Find = "<Report>",
                Replace = "<!DOCTYPE x [<!ENTITY e \"1\">]><Report>"
            });
            string applied = overrides.ApplyEdits("<Report><Width>6in</Width></Report>", "(main)");
            Assert.Null(applied);
            Assert.Contains(overrides.Log, l => l.Contains("not applied", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void ProcessRunnerHandlesLargeConcurrentStdoutAndStderrWithoutDeadlock()
        {
            // Write >64 KB across both stdout and stderr to verify async stream draining never deadlocks.
            var cmd = "/c \"for /L %i in (1,1,800) do @(echo STDOUT_PAYLOAD_ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789_%i & echo STDERR_PAYLOAD_ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789_%i 1>&2)\"";
            var run = ProcessRunner.Start("cmd.exe", cmd, timeoutSeconds: 20);

            Assert.False(run.TimedOut, "ProcessRunner deadlocked or timed out while draining stdout/stderr.");
            Assert.Equal(0, run.ExitCode);
            Assert.Contains("STDOUT_PAYLOAD_", run.Output, StringComparison.Ordinal);
            Assert.Contains("STDERR_PAYLOAD_", run.Output, StringComparison.Ordinal);
        }

        [Fact]
        public void HostedDesignerClipAndViewportHelpersClampToDesignPanel()
        {
            var smallMetrics = new System.Collections.Generic.Dictionary<string, object>
            {
                ["cw"] = 1320, ["ch"] = 700, ["sw"] = 1320, ["sh"] = 700, ["vw"] = 1600, ["vh"] = 1000
            };
            Assert.False(Snapshots.HostedDesigner.ComputeExpandedDesignerViewport(smallMetrics, out _, out _));

            var overflowingMetrics = new System.Collections.Generic.Dictionary<string, object>
            {
                ["cw"] = 1320, ["ch"] = 700, ["sw"] = 1900, ["sh"] = 1500, ["vw"] = 1600, ["vh"] = 1000
            };
            Assert.True(Snapshots.HostedDesigner.ComputeExpandedDesignerViewport(overflowingMetrics, out int expandedW, out int expandedH));
            Assert.Equal(2212, expandedW);
            Assert.Equal(1832, expandedH);

            var clip = Snapshots.HostedDesigner.BuildDesignerPanelClip(new System.Collections.Generic.Dictionary<string, object>
            {
                ["left"] = 216.4, ["top"] = 88.2, ["right"] = 1039.8, ["bottom"] = 430.1
            });
            Assert.NotNull(clip);
            Assert.Equal(216.0, clip["x"]);
            Assert.Equal(88.0, clip["y"]);
            Assert.Equal(824.0, clip["width"]);
            Assert.Equal(343.0, clip["height"]);
            Assert.Equal(1.0, clip["scale"]);

            Assert.Null(Snapshots.HostedDesigner.BuildDesignerPanelClip(new System.Collections.Generic.Dictionary<string, object>
            {
                ["left"] = 10, ["top"] = 10, ["right"] = 20, ["bottom"] = 15
            }));
        }
    }
}
