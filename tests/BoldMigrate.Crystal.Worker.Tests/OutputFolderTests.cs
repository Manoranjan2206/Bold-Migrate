using System;
using System.IO;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// The customer's output folder holds the RDL files and summary.html only. The working files of a run (snapshots,
    /// previews, extraction, checks, report.html, summary.csv) live under %TEMP%\RptToRdl and are deleted; with
    /// keepEvidence (studio.settings.ini) or --keep-evidence they are kept in _evidence\ of the output folder.
    /// </summary>
    public sealed class OutputFolderTests : IDisposable
    {
        private readonly string _output = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-output-" + Guid.NewGuid().ToString("N"));

        public OutputFolderTests() => Directory.CreateDirectory(_output);

        public void Dispose()
        {
            if (Directory.Exists(_output))
            {
                Directory.Delete(_output, true);
            }
        }

        private static Settings Evidence(bool keep) => Settings.Parse(new[] { "keepEvidence = " + (keep ? "true" : "false") }, @"C:\Converter\", true);

        /// <summary>A converted report delivered to the output folder.</summary>
        private JobResult Delivered(string work)
        {
            var result = new JobResult { Name = "Sales", Source = @"C:\in\Sales.rpt", Folder = Path.Combine(work, "reports", "Sales"), Verdict = "CONVERTED 100%", Converted = true };
            result.RdlFiles.Add(Path.Combine(result.Folder, "4-rdl", "Sales.rdl"));
            result.Mapping.Add(new MappingRow { Report = "(main)", Rdl = "Sales.rdl", Properties = 10, Mapped = 10, CodeOk = "yes", BoldCheck = "ok" });
            result.Expressions = new ExpressionReport();
            result.Design = new DesignComparison();
            string rdl = Path.Combine(_output, "Sales.rdl");
            File.WriteAllText(rdl, "<Report/>");
            result.DeliveredFiles.Add(rdl);
            return result;
        }

        [Fact]
        public void KeepEvidenceIsOffUnlessTheSettingsSayTrue()
        {
            Assert.False(Settings.Parse(Array.Empty<string>(), @"C:\Converter\", true).KeepEvidence);
            Assert.False(Evidence(false).KeepEvidence);
            Assert.True(Settings.Parse(new[] { "KeepEvidence = TRUE" }, @"C:\Converter\", true).KeepEvidence);
        }

        [Fact]
        public void WithoutEvidenceTheWorkingFilesGoToATemporaryRunFolderThatIsDeleted()
        {
            Settings settings = Evidence(false);
            string work = WorkFolders.Create(settings, _output);
            try
            {
                Assert.StartsWith(Path.Combine(Path.GetTempPath(), "RptToRdl") + "\\", work, StringComparison.OrdinalIgnoreCase);
                Assert.False(work.StartsWith(_output, StringComparison.OrdinalIgnoreCase));
                string report = Path.Combine(work, "reports", "Sales");
                Directory.CreateDirectory(report);
                File.WriteAllText(Path.Combine(report, "report.html"), "x");

                WorkFolders.Discard(settings, report);
                Assert.False(Directory.Exists(report));
                WorkFolders.Discard(settings, work);
                Assert.False(Directory.Exists(work));
            }
            finally
            {
                if (Directory.Exists(work))
                {
                    Directory.Delete(work, true);
                }
            }
        }

        [Fact]
        public void OnlyTemporaryFoldersAreEverDeleted()
        {
            string rdl = Path.Combine(_output, "Sales.rdl");
            File.WriteAllText(rdl, "<Report/>");

            WorkFolders.Discard(Evidence(false), _output);

            Assert.True(File.Exists(rdl));
        }

        [Fact]
        public void WithEvidenceTheWorkingFilesAreKeptInTheOutputsEvidenceFolder()
        {
            Settings settings = Evidence(true);
            string work = WorkFolders.Create(settings, _output);

            Assert.Equal(Path.Combine(_output, "_evidence"), work);
            Directory.CreateDirectory(work);
            WorkFolders.Discard(settings, work);
            Assert.True(Directory.Exists(work));
        }

        [Fact]
        public void WithoutEvidenceTheOutputFolderGetsTheRdlAndSummaryHtmlOnly()
        {
            JobResult sales = Delivered(Path.Combine(Path.GetTempPath(), "RptToRdl", "run"));

            HtmlReport.WriteSummary(new[] { sales }, _output, null);

            Assert.Equal(new[] { "Sales.rdl", "summary.html" },
                Directory.GetFiles(_output, "*", SearchOption.AllDirectories).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            string html = File.ReadAllText(Path.Combine(_output, "summary.html"));
            // The RDL column links the delivered file; nothing links working files that are gone.
            Assert.Contains("href=\"Sales.rdl\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("report.html", html, StringComparison.Ordinal);
            Assert.DoesNotContain("_evidence", html, StringComparison.Ordinal);
        }

        [Fact]
        public void WithEvidenceTheSummaryLinksEachReportsPageAndWritesTheCsvToTheEvidenceFolder()
        {
            string evidence = Path.Combine(_output, "_evidence");
            JobResult sales = Delivered(evidence);

            HtmlReport.WriteSummary(new[] { sales }, _output, evidence);

            Assert.True(File.Exists(Path.Combine(evidence, "summary.csv")));
            Assert.False(File.Exists(Path.Combine(_output, "summary.csv")));
            Assert.Contains("_evidence/reports/Sales/report.html", File.ReadAllText(Path.Combine(_output, "summary.html")).Replace('\\', '/'), StringComparison.Ordinal);
        }
    }
}
