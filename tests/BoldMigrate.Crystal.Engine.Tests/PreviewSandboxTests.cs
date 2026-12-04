using System;
using System.IO;
using BoldReports.Convertor.CrystalReportToSSRS.Data;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Every report used to load its CSV preview data into one shared LocalDB database. At the default
    /// MaxParallel of 2 that is a live defect: loading report B drops and recreates the database report A
    /// is rendering from, and the resulting error was excused as "the report's data is not available here".
    /// The sandbox name is now derived per CSV folder.
    /// </summary>
    public class PreviewSandboxTests
    {
        [Fact]
        public void DatabaseFor_IsStableForTheSameFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "bm-sandbox", "Invoice", "2-data");

            Assert.Equal(PreviewData.DatabaseFor(folder), PreviewData.DatabaseFor(folder));
        }

        [Fact]
        public void DatabaseFor_IgnoresPathSpellingSoARerunReusesItsOwnSandbox()
        {
            string folder = Path.Combine(Path.GetTempPath(), "bm-sandbox", "Invoice", "2-data");
            string sameFolderSpeltDifferently = Path.Combine(
                Path.GetTempPath(), "bm-sandbox", "Statements", "..", "Invoice", "2-data");

            Assert.Equal(PreviewData.DatabaseFor(folder), PreviewData.DatabaseFor(sameFolderSpeltDifferently));
        }

        [Fact]
        public void DatabaseFor_DiffersBetweenConcurrentReports()
        {
            string a = Path.Combine(Path.GetTempPath(), "bm-sandbox", "Invoice", "2-data");
            string b = Path.Combine(Path.GetTempPath(), "bm-sandbox", "Statement", "2-data");

            Assert.NotEqual(PreviewData.DatabaseFor(a), PreviewData.DatabaseFor(b));
        }

        [Fact]
        public void DatabaseFor_IsAPlainIdentifier()
        {
            // The value is concatenated into a connection string and into CREATE DATABASE, and BoldRender
            // re-reads it from _database.txt, where it is accepted only if it looks like this.
            string name = PreviewData.DatabaseFor(Path.Combine(Path.GetTempPath(), "bm sandbox", "a-b.c", "2-data"));

            Assert.StartsWith(PreviewData.DatabasePrefix + "_", name, StringComparison.Ordinal);
            Assert.True(name.Length <= 128);
            foreach (char c in name)
            {
                Assert.True(char.IsLetterOrDigit(c) || c == '_', "Unexpected character '" + c + "' in " + name);
            }
        }
    }
}
