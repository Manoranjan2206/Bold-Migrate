using System;
using System.IO;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// The checked-in extraction fixtures (Fixtures\&lt;name&gt;\&lt;name&gt;.report.xml, copied to the test output) and
    /// a scratch output folder per test.
    /// </summary>
    internal sealed class Fixture : IDisposable
    {
        /// <summary>The folder every subreport reference points at, on both sides of the golden comparison.</summary>
        internal const string SubreportFolder = @"C:\T011Golden";

        internal Fixture(string name)
        {
            Name = name;
            Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", name);
            Output = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Output);
        }

        internal string Name { get; }

        internal string Folder { get; }

        /// <summary>The extraction XML the improved tool's goldens were mapped from.</summary>
        internal string Xml => Path.Combine(Folder, Name + ".report.xml");

        /// <summary>What the improved RptToRdl wrote for <see cref="Xml"/>: the RDL files and the mapping summary.</summary>
        internal string Golden => Path.Combine(Folder, "golden");

        /// <summary>A new, empty folder for this test's output.</summary>
        internal string Output { get; }

        /// <summary>Maps <see cref="Xml"/> with the ported pipeline, Bold Reports load check skipped (as for the goldens).</summary>
        internal Pipeline Map(string reportName = null)
        {
            var pipeline = new Pipeline(Output, null) { SubreportFolder = SubreportFolder };
            pipeline.ConvertXml(Xml, Output, reportName);
            return pipeline;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Output, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp folder is not a test failure.
            }
        }
    }
}
