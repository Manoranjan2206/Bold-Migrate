using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;
using static BoldReports.Convertor.CrystalReportToSSRS.ConsoleUi;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Provides console presentation helpers for conversion output and summaries.
    /// </summary>
    partial class Program
    {
        /// <summary>One row per report: its name, status, conversion rate and time (and, with the AI assistant, the attempt kept).</summary>
        private static void PrintTable(Settings settings, List<JobResult> results)
        {
            bool ai = settings.AiOn;
            string[] headers = TableHeaders(ai);
            List<string[]> rows = results.Select((r, i) =>
            {
                var row = new List<string> { (i + 1).ToString(CultureInfo.InvariantCulture), r.Name, Status(r), Rate(r), Clock(r.Elapsed) };
                if (ai)
                {
                    row.Add(AiCell(r));
                }
                return row.ToArray();
            }).ToList();
            bool[] right = headers.Select(h => h == "#" || h == "Conversion %" || h == "Time").ToArray();
            Table(headers, rows, right, (row, column) => column == 2 || column == 3 ? Color(results[row]) : column == 1 ? ConsoleColor.White : ConsoleColor.Gray);
        }

        /// <summary>
        /// The batch: its conversion rate (the average of the reports' measured rates), the counts, the AI assistant's
        /// assessment when it took part, and where the files are.
        /// </summary>
        /// <param name="evidence">The kept working files (keepEvidence), or null.</param>
        private static void PrintSummary(Settings settings, List<JobResult> results, string output, string evidence, Dictionary<string, object> assessment, string assessmentError, TimeSpan elapsed)
        {
            int converted = results.Count(r => r.Converted), accepted = results.Count(r => r.Accepted), failed = results.Count(r => r.Verdict == "FAILED");
            int review = results.Count - converted - accepted - failed;
            double rate = HtmlReport.CoverageRate(results);
            ConsoleColor rateColor = rate >= 1 ? ConsoleColor.Green : rate * 100 >= settings.AcceptRate ? ConsoleColor.Cyan : ConsoleColor.Yellow;
            void Label(string text) => Write(Margin + text.PadRight(15), ConsoleColor.Gray, false);

            Section("Conversion summary");
            Label("Conversion");
            Write(JobResult.Percent(rate).PadRight(8), rateColor, false);
            Bar(rate, 20, rateColor);
            // The counts: "1 converted · 0 need review · 0 failed" (accepted only when there are some), beside the bar, or
            // on the next line where they do not fit.
            var counts = new List<(int n, string text, ConsoleColor color)> { (converted, "converted", ConsoleColor.Green) };
            if (accepted > 0)
            {
                counts.Add((accepted, "accepted (≥ " + settings.AcceptRate.ToString("0.#", CultureInfo.InvariantCulture) + "%)", ConsoleColor.Cyan));
            }
            counts.Add((review, "need review", ConsoleColor.Yellow));
            counts.Add((failed, "failed", ConsoleColor.Red));
            int countsLength = counts.Sum(c => c.n.ToString(CultureInfo.InvariantCulture).Length + 1 + c.text.Length + 3) - 1;
            if (Margin.Length + 15 + 8 + 20 + countsLength > Width)
            {
                Write(string.Empty, ConsoleColor.Gray);
                Write(new string(' ', Margin.Length + 15 - 2), ConsoleColor.Gray, false);
            }
            for (int i = 0; i < counts.Count; i++)
            {
                Write((i == 0 ? "  " : " · ") + counts[i].n.ToString(CultureInfo.InvariantCulture) + " " + counts[i].text, counts[i].n > 0 ? counts[i].color : ConsoleColor.DarkGray, false);
            }
            Write(string.Empty, ConsoleColor.Gray);

            // Reports whose previews could not be compared (their data or the preview was not available): judged on mapping,
            // expressions and design, which need no data. Shown so the 100% is read for what it covers.
            int uncompared = results.Count(r => r.Verdict != "FAILED" && r.PreviewScores.Count == 0);
            if (uncompared > 0)
            {
                Label("Previews");
                Write(uncompared.ToString(CultureInfo.InvariantCulture) + " of " + results.Count.ToString(CultureInfo.InvariantCulture) +
                      " not compared (no data or preview here): judged on mapping, expressions and design", ConsoleColor.DarkGray);
            }
            // The AI assistant is held back for this release (see PrepareAi in RDLConverter.cs). Uncomment for the next release.
            // Label("AI assistant");
            // Write(settings.AiOn ? "On (" + settings.AiModel + ")" : "Off (static conversion)", settings.AiOn ? ConsoleColor.Green : ConsoleColor.DarkGray);
            Label("Total time");
            Write(Clock(elapsed), ConsoleColor.Gray);

            if (assessment != null)
            {
                Section("AI assessment");
                Hint(Ai.AiClient.Text(assessment, "summary"), ConsoleColor.Gray);
                foreach (string risk in Ai.AiClient.Strings(assessment, "risks").Take(6))
                {
                    Hint("! " + risk, ConsoleColor.Yellow);
                }
                foreach (string step in Ai.AiClient.Strings(assessment, "recommendations").Take(6))
                {
                    Hint("→ " + step, ConsoleColor.Gray);
                }
            }
            else if (assessmentError != null)
            {
                Write(string.Empty, ConsoleColor.Gray);
                Write(Margin + "AI assessment not available: " + assessmentError, ConsoleColor.Yellow);
            }

            Section("Output & logs");
            int width = Width - 19;
            if (converted + accepted > 0)
            {
                Label("RDL files");
                Write(FitPath(output, width), ConsoleColor.Gray);
            }
            if (review > 0)
            {
                Label("Needs review");
                Write(FitPath(Path.Combine(output, "needs-review"), width), ConsoleColor.Gray);
            }
            Label("Summary page");
            Write(FitPath(Path.Combine(output, "summary.html"), width), ConsoleColor.Gray);
            if (evidence != null)
            {
                Label("Evidence");
                Write(FitPath(evidence, width) + "  (keepEvidence)", ConsoleColor.DarkGray);
            }
            Label("Log file");
            Write(FitPath(LocalOTelFileExporter.logFilePath, width - 26), ConsoleColor.Gray, false);
            Write("   " + OTelLogHelper.WarningCount.ToString(CultureInfo.InvariantCulture) + " warnings · " +
                  OTelLogHelper.ErrorCount.ToString(CultureInfo.InvariantCulture) + " errors", ConsoleColor.DarkGray);
        }

        /// <summary>
        /// Writes the ASCII logo and application banner to the console.
        /// </summary>
        internal static void PrintLogo()
        {
            Write(@"   ____  ____ _____        ____  ____  _
  |  _ \|  _ \_   _|      |  _ \|  _ \| |
  | |_) | |_) || |    ->  | |_) | | | | |
  |  _ <|  __/ | |    ->  |  _ <| |_| | |___
  |_| \_\_|    |_|        |_| \_\____/|_____|
", ConsoleColor.Cyan);
            Write(Margin + "CrystalReports to SSRS Converter by ©BoldReports", ConsoleColor.Cyan, false);
            Write("   v1.1.1-beta.RELEASE", ConsoleColor.DarkGray);
        }

        /// <summary>
        /// Asks whether to convert another report.
        /// </summary>
        /// <returns>True if the user wants to convert another report; otherwise false.</returns>
        private static bool AskToContinue()
        {
            Write(string.Empty, ConsoleColor.Gray);
            while (true)
            {
                Write(Margin + "Convert another report? (Y/N)", ConsoleColor.Yellow, false);
                Write(" › ", ConsoleColor.Cyan, false);
                string response = ReadAnswer()?.Trim();

                if (string.IsNullOrEmpty(response))
                    return false;

                if (response.Equals("Y", StringComparison.OrdinalIgnoreCase) || response.Equals("Yes", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (response.Equals("N", StringComparison.OrdinalIgnoreCase) || response.Equals("No", StringComparison.OrdinalIgnoreCase))
                    return false;

                Hint("Please enter Y or N.", ConsoleColor.Yellow);
            }
        }

        /// <summary>The width of the questions' labels and hints, so the answers line up.</summary>
        private const int ReportPromptWidth = 51;

        /// <summary>The width of a question's label ("Crystal report"), so the hints line up.</summary>
        private const int ReportLabelWidth = 18;

        /// <summary>
        /// Asks for the report (a .rpt file or a folder) and the output folder, one row each; an empty output
        /// folder is the default one (ConvertedRdl next to the report, or inside the folder), shown under Output &amp; logs.
        /// </summary>
        private static (string input, string output) ReadReportPaths()
        {
            Section("Reports to convert");
            string input;
            while (true)
            {
                Prompt("Crystal report".PadRight(ReportLabelWidth), "single file or folder", ReportPromptWidth);
                string value = ReadAnswer()?.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    input = Path.GetFullPath(value);
                    break;
                }
                Hint("Enter the path of a .rpt file, or of a folder of .rpt files.", ConsoleColor.Yellow);
            }
            Prompt("Save RDL files to".PadRight(ReportLabelWidth), "Enter: ConvertedRdl beside it", ReportPromptWidth);
            string folder = ReadAnswer()?.Trim().Trim('"');
            return (input, string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(folder));
        }
    }
}
