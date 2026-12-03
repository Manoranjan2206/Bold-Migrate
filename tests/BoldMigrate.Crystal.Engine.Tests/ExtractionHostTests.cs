using System;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Pins the parts of the ported extractor that differ from the improved tool because the engine is a library used by
    /// both the x86 and the x64 console: the GAC folders it scans, and the opt-in child-process host for the print-engine
    /// recoveries.
    /// </summary>
    public class ExtractionHostTests
    {
        [Fact]
        public void A32BitProcessScansMsilAndGac32Only()
        {
            string[] roots = CrystalRuntime.GacRoots(@"C:\Windows", is64BitProcess: false);

            Assert.Contains(@"C:\Windows\Microsoft.NET\assembly\GAC_32", roots);
            Assert.Contains(@"C:\Windows\Microsoft.NET\assembly\GAC_MSIL", roots);
            Assert.DoesNotContain(roots, r => r.EndsWith("GAC_64", StringComparison.Ordinal));
        }

        [Fact]
        public void A64BitProcessScansMsilAndGac64Only()
        {
            string[] roots = CrystalRuntime.GacRoots(@"C:\Windows", is64BitProcess: true);

            Assert.Contains(@"C:\Windows\assembly\GAC_64", roots);
            Assert.Contains(@"C:\Windows\assembly\GAC_MSIL", roots);
            Assert.DoesNotContain(roots, r => r.EndsWith("GAC_32", StringComparison.Ordinal));
        }

        // Arguments joined with '|'; an empty string is an empty command line.
        [Theory]
        [InlineData("")]
        [InlineData(@"C:\reports\Sales.rpt")]
        [InlineData("--recover-crosstabs|only-one-argument")]
        [InlineData("--recover-groupnames|a.rpt|out.xml")]
        public void AnOrdinaryCommandLineIsNotARecovery(string commandLine)
        {
            string[] args = commandLine.Length == 0 ? Array.Empty<string>() : commandLine.Split('|');

            Assert.False(RecoveryHost.TryRun(args, out int exitCode));
            Assert.Equal(0, exitCode);
        }

        [Fact]
        public void ANullCommandLineIsNotARecovery()
        {
            Assert.False(RecoveryHost.TryRun(null, out _));
        }

        [Fact]
        public void WithoutAHostTheRecoveriesAreSkippedWithAReason()
        {
            string previous = RecoveryHost.ExecutablePath;
            try
            {
                RecoveryHost.ExecutablePath = null;
                var error = Assert.Throws<InvalidOperationException>(() => RecoveryHost.Executable);
                Assert.Contains("RecoveryHost.ExecutablePath", error.Message, StringComparison.Ordinal);
            }
            finally
            {
                RecoveryHost.ExecutablePath = previous;
            }
        }

        [Fact]
        public void TheWorldMapIsEmbeddedUnderTheEngineNamespace()
        {
            string[] resources = typeof(CrystalReportToSSRSConverterEngine).Assembly.GetManifestResourceNames();

            Assert.Contains("BoldReports.Convertor.CrystalReportToSSRS.WorldMap.xml", resources);
            Assert.DoesNotContain(resources, r => r.StartsWith("RptToRdl.", StringComparison.Ordinal));
        }
    }
}
