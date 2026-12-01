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
    /// Manages the conversion workflow: input handling, the per-report proving flow (phases 1-8) and the batch.
    /// </summary>
    partial class Program
    {
        /// <summary>
        /// Default folder name used for generated RDL output when no path is provided.
        /// </summary>
        private const string DefaultOutputFolderName = "ConvertedRdl";

        private const string Usage =
            "Usage: CrystalReportToSSRSConverter[.x86].exe [<report.rpt | folder>] [--out <folder>] [--designer auto|host|desktop|online|none]\n" +
            "                                    [--no-designer] [--data <csv folder>] [--verbose] [--progress]\n" +
            "Without a path the converter asks for one (a single .rpt, or a folder whose .rpt files, subfolders included, are\n" +
            "converted one by one). Each report goes through eight phases; the output folder then holds only the RDL files\n" +
            "(reports that need review in needs-review\\) and summary.html. The working files are deleted after each report.\n" +
            "  --out          output folder (default: ConvertedRdl next to the input)\n" +
            "  --keep-evidence  for development: keep each report's working files in _evidence\\ of the output folder, linked\n" +
            "                 from summary.html (keepEvidence = true in " + Settings.FileName + " does it for every run)\n" +
            "  --designer     where the designer snapshot is taken: auto (host when built, else the desktop designer, else online),\n" +
            "                 host (Bold's designer and viewer on a local host, in a headless browser), desktop, online (Bold\n" +
            "                 Reports' online demo designer; the RDL is uploaded) or none\n" +
            "  --no-designer  the same as --designer none (the report then needs review)\n" +
            "  --data         a folder of CSV files (<table>.csv) the previews read when a report's database cannot be reached\n" +
            "  --verbose      print every phase of every report\n" +
            "  --progress     show the progress line even where the output looks redirected\n" +
            "  --no-ai        convert without the AI assistant even when an Anthropic API key is set\n" +
            "Exit code with a path: 0 when every report was converted or accepted, 2 otherwise, 1 when a tool is missing.\n" +
            "\n" +
            "AI assistant (optional; Dependencies\\tools\\AiAssistant\\RptToRdlAi.exe, settings ai* in " + Settings.FileName + "): with an\n" +
            "Anthropic API key it works on each report that is not 100% (phases 4-8 again with its fixes) and assesses the batch.\n" +
            "It sends the report definitions, the RDL and the snapshot images (the first preview page shows data rows) to\n" +
            "Anthropic. The key is never printed and only the assistant's process gets it. It is read from, in this order:\n" +
            "  ANTHROPIC_API_KEY in the .env file next to this program (builds keep its keys),\n" +
            "  the ANTHROPIC_API_KEY environment variable,\n" +
            "  the key saved encrypted for this Windows user (asked for once when the console runs without a path; a\n" +
            "  skipped key is not asked for again):\n" +
            "  --set-ai-key   save an Anthropic API key (typed in, hidden)\n" +
            "  --clear-ai-key remove the saved Anthropic API key, so the console asks for one again\n" +
            "  --keys         show which keys are set and where they come from (never the keys)\n" +
            "\n" +
            "Keys file: .env next to this program holds BOLD_LICENSE_KEY (required), BOLD_LICENSE_OFFLINE, ANTHROPIC_API_KEY\n" +
            "and DATABASE_LOGONS (one JSON array on one line). The old BoldLicense.txt is still read when .env has no license key.";

        /// <summary>
        /// Converts the report or folder given on the command line, or asks for one until the user stops.
        /// </summary>
        /// <returns>With a path: 0 when every report was converted or accepted, 2 otherwise; 1 when a tool is missing.</returns>
        private static int Run(string[] args)
        {
            if (args.Contains("-h") || args.Contains("--help"))
            {
                Console.WriteLine(Usage);
                return 0;
            }
            Settings settings = Settings.Load();
            string input = null, output = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--out": output = args[++i]; break;
                    case "--no-designer": settings.DesignerMode = "none"; break;
                    case "--designer": settings.DesignerMode = args[++i].ToLowerInvariant(); break;
                    case "--data": settings.DataFolders.Add(Path.GetFullPath(args[++i])); break;
                    case "--verbose": ConsoleUi.Verbose = true; break;
                    case "--progress": ConsoleUi.ForceLive = true; break;
                    case "--no-ai": settings.AiOff = true; break;
                    case "--keep-evidence": settings.KeepEvidence = true; break;
                    case "--keys":
                    case "--set-ai-key":
                    case "--clear-ai-key": break;
                    default: input = args[i]; break;
                }
            }
            int? keyCommand = KeyCommand(args, settings);
            if (keyCommand != null)
            {
                return keyCommand.Value;
            }
            List<string> missing = settings.MissingTools().ToList();
            if (missing.Count > 0)
            {
                Write("Tools not found (build with build-source.bat, or set them in " + Settings.FileName + "):", ConsoleColor.Red);
                missing.ForEach(m => Write("  " + m, ConsoleColor.Red));
                return 1;
            }
            // The AI assistant is held back for this release: its line, its key question and its runs. Without this call
            // settings.AiKey stays null, so AiOn is false and nothing is sent to Anthropic even when a key is set.
            // Uncomment for the next release.
            // PrepareAi(settings, interactive: input == null);

            if (input != null)
            {
                return Convert(settings, Path.GetFullPath(input), output == null ? null : Path.GetFullPath(output)) ? 0 : 2;
            }
            while (true)
            {
                (string inputPath, string folder) = ReadReportPaths();
                Convert(settings, inputPath, folder);

                if (!AskToContinue())
                    return 0;
            }
        }

        /// <summary>The key commands (--set-ai-key, --clear-ai-key, --keys), or null when none is given. Keys are never shown.</summary>
        private static int? KeyCommand(string[] args, Settings settings)
        {
            if (args.Contains("--set-ai-key"))
            {
                string key = KeyStore.ReadSecret(Margin + "Anthropic API key (hidden) › ");
                if (key.Length == 0)
                {
                    Write(Margin + "No key given; nothing saved.", ConsoleColor.Yellow);
                    return 1;
                }
                KeyStore.SaveAi(key);
                Write(Margin + "Anthropic API key saved for this Windows user (encrypted).", ConsoleColor.Green);
                return 0;
            }
            if (args.Contains("--clear-ai-key"))
            {
                KeyStore.ClearAi();
                Write(Margin + "Saved Anthropic API key removed; the console asks for a key again.", ConsoleColor.Yellow);
                return 0;
            }
            if (!args.Contains("--keys"))
            {
                return null;
            }
            string ai = KeyStore.Ai(licenseAiKey, licenseFile)?.source;
            Section("Keys");
            Status(Mark.Ok, "Bold Reports license", "Valid", ConsoleColor.Green, "from " + (licenseFile == null ? "the environment variable " + EnvFile.LicenseKey : "the " + Path.GetFileName(licenseFile) + " file"));
            Status(ai != null ? Mark.On : Mark.Off, "Anthropic API key", ai != null ? "Set" : "Not set", ai != null ? ConsoleColor.Green : ConsoleColor.DarkGray,
                ai != null ? "from " + ai : "optional; without it the conversion is the static one");
            Hint("Looked for in: \"" + EnvFile.JsonAnthropicKey + "\" in the " + EnvFile.Name + " file beside the converter, then the " + KeyStore.AiVariable +
                 " environment variable, then the key saved for this Windows user.");
            if (!File.Exists(settings.AiAssistant))
            {
                Status(Mark.Warn, "AI assistant", "Not installed", ConsoleColor.Yellow);
            }
            return 0;
        }

        /// <summary>
        /// The AI assistant's key for this run (KeyStore.Ai). Without one, a run without a path, with the assistant built,
        /// asks for it once (hidden) and offers to save it encrypted for this Windows user; a skip is remembered, and the
        /// line then says where to add the key. The key goes only to the assistant's process (AiClient); this method shows
        /// where it comes from and what the assistant sends to Anthropic. No path or file content is shown.
        /// </summary>
        private static void PrepareAi(Settings settings, bool interactive)
        {
            const string Label = "AI assistant";
            bool built = File.Exists(settings.AiAssistant);
            (string key, string source)? found = settings.AiOff ? null : KeyStore.Ai(licenseAiKey, licenseFile);
            string key = found?.key, source = found?.source;
            if (key == null && interactive && !settings.AiOff && built && !KeyStore.AiSkipped)
            {
                Status(Mark.Ask, Label, "Optional. It fixes reports that convert below 100%.", ConsoleColor.DarkGray);
                Write(string.Empty, ConsoleColor.Gray);
                Prompt("Anthropic API key", "hidden, Enter to skip", 41, Margin + "  ");
                string typed = KeyStore.ReadSecret(string.Empty);
                if (typed.Length > 0)
                {
                    key = typed;
                    source = "this run only";
                    Prompt("Remember it on this PC", "encrypted, Y/N", 41, Margin + "  ");
                    if (AskYes())
                    {
                        KeyStore.SaveAi(typed);
                        source = "saved for this Windows user";
                    }
                }
                else
                {
                    KeyStore.SkipAi();
                }
                Write(string.Empty, ConsoleColor.Gray);
            }
            if (key != null && !built)
            {
                Status(Mark.Warn, Label, "Off", ConsoleColor.Yellow, "the AI assistant is not installed");
                key = null;
            }
            settings.AiKey = key;
            if (settings.AiOn)
            {
                Status(Mark.On, Label, "On", ConsoleColor.Green, "key " + (source.StartsWith("saved", StringComparison.Ordinal) || source == "this run only" ? source : "from " + source));
                Hint("Sent to Anthropic: report definitions and RDL" + (settings.AiImages ? ", and snapshot images." : "; no images."), ConsoleColor.Yellow);
            }
            else if (built)
            {
                Status(Mark.Off, Label, "Off", ConsoleColor.DarkGray, settings.AiOff ? "--no-ai" : "static conversion");
                if (!settings.AiOff)
                {
                    Hint("To turn it on, add \"" + EnvFile.JsonAnthropicKey + "\" to the " + EnvFile.Name + " file beside the converter.");
                }
            }
        }

        private static bool AskYes()
        {
            string answer = ReadAnswer()?.Trim();
            return answer != null && (answer.Equals("Y", StringComparison.OrdinalIgnoreCase) || answer.Equals("Yes", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Converts one .rpt or every .rpt of a folder (with its subfolders), one by one.</summary>
        /// <returns>True when every report was converted or accepted.</returns>
        private static bool Convert(Settings settings, string input, string output)
        {
            List<string> reports;
            string root;
            if (File.Exists(input) && input.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
            {
                reports = new List<string> { input };
                root = Path.GetDirectoryName(input);
            }
            else if (Directory.Exists(input))
            {
                root = input.TrimEnd('\\');
                string outputRoot = (output ?? Path.Combine(root, DefaultOutputFolderName)).TrimEnd('\\') + "\\";
                // The output folder (ConvertedRdl inside the input by default) holds copies of the .rpt files: not inputs.
                reports = Directory.GetFiles(input, "*.rpt", SearchOption.AllDirectories).Where(r => !r.StartsWith(outputRoot, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
                if (reports.Count == 0)
                {
                    Write("  No .rpt files were found in: " + input, ConsoleColor.Yellow);
                    OTelLogHelper.LogWarning("No .rpt files were found in: " + input, nameof(Convert));
                    return true;
                }
            }
            else
            {
                Write("  Not found (a .rpt file or a folder): " + input, ConsoleColor.Red);
                OTelLogHelper.LogError("Input not found: " + input, null, nameof(Convert));
                return false;
            }
            output = output ?? Path.Combine(root, DefaultOutputFolderName);
            Directory.CreateDirectory(output);
            Section("Conversion result");
            // The results table, filled in report by report (with --verbose, printed at the end instead).
            bool table = BeginTable(reports.Select(Path.GetFileNameWithoutExtension).ToList(), settings.AiOn);

            DateTime started = DateTime.Now;
            var results = new List<JobResult>();
            // The working files: a temporary folder deleted report by report, or _evidence\ of the output (keepEvidence).
            string work = WorkFolders.Create(settings, output);
            string evidence = settings.KeepEvidence ? work : null;
            for (int i = 0; i < reports.Count; i++)
            {
                string rpt = reports[i];
                string name = Path.GetFileNameWithoutExtension(rpt);
                string relative = Path.GetDirectoryName(rpt).Length > root.Length ? Path.GetDirectoryName(rpt).Substring(root.Length).TrimStart('\\') : string.Empty;
                string folder = Path.Combine(work, "reports", relative, name);
                BeginReport(i + 1, reports.Count, name, settings.AiOn);
                OTelLoggerSetup.SetCurrentReportName(name);
                JobResult result;
                try
                {
                    result = new ReportJob(settings, rpt, folder, output, relative).Run();
                }
                catch (Exception ex)
                {
                    // The progress line must end whatever happens; the report then counts as failed.
                    result = new JobResult { Name = name, Source = rpt, Folder = folder, Verdict = "FAILED" };
                    result.Reasons.Add("unexpected error: " + ex.Message);
                    OTelLogHelper.LogError($"Failed to convert report '{Path.GetFileName(rpt)}'", ex, nameof(Convert));
                }
                finally
                {
                    OTelLoggerSetup.ClearCurrentReportName();
                    // The RDL is in the output folder now: the report's working files go (unless they are kept).
                    WorkFolders.Discard(settings, folder);
                }
                results.Add(result);
                EndReport(result);
                if (Verbose)
                {
                    if (result.RdlFiles.Count > 0)
                    {
                        Write("     conversion rate " + result.RateDetail, ConsoleColor.Gray);
                    }
                    result.Reasons.Skip(1).Take(4).ToList().ForEach(reason => Write("     - " + reason, ConsoleColor.Yellow));
                    if (evidence != null)
                    {
                        Write("     evidence: " + Path.Combine(folder, "report.html"), ConsoleColor.DarkGray);
                    }
                }
                HtmlReport.WriteSummary(results, output, evidence);
            }
            if (table)
            {
                EndTable();
            }
            // --verbose with one report: its result line already says what the table would.
            else if (results.Count > 1)
            {
                Write(string.Empty, ConsoleColor.Gray);
                PrintTable(settings, results);
            }
            string assessmentError = null;
            Dictionary<string, object> assessment = settings.AiOn
                ? Busy("AI assistant \u00B7 writing the assessment of the batch", () => Assess(settings, results, work, out assessmentError))
                : null;
            HtmlReport.WriteSummary(results, output, evidence, assessment);
            WorkFolders.Discard(settings, work);
            PrintSummary(settings, results, output, evidence, assessment, assessmentError, DateTime.Now - started);
            OTelLogHelper.ResetTelemetryCounters();
            return results.All(r => r.Converted || r.Accepted);
        }

        /// <summary>
        /// With the AI assistant: its written assessment of the batch (ai-assessment.request.json / .response.json in the
        /// run's working folder). It is given the measured results; every rate in it is the converter's own (the assistant is
        /// told not to compute any). Null, with <paramref name="error"/>, when there is no answer.
        /// </summary>
        internal static Dictionary<string, object> Assess(Settings settings, List<JobResult> results, string output, out string error)
        {
            error = null;
            var request = new Dictionary<string, object>
            {
                ["batch"] = new Dictionary<string, object>
                {
                    ["reports"] = results.Count,
                    ["converted100"] = results.Count(r => r.Converted),
                    ["acceptedBelow100"] = results.Count(r => r.Accepted),
                    ["needsReview"] = results.Count(r => r.Verdict == "NEEDS REVIEW"),
                    ["failed"] = results.Count(r => r.Verdict == "FAILED"),
                    ["conversionRate"] = JobResult.Percent(HtmlReport.CoverageRate(results)),
                    ["acceptRate"] = settings.AcceptRate.ToString("0.#", CultureInfo.InvariantCulture) + "%",
                    ["howRatesAreMeasured"] = "A report's conversion rate is the lowest of its measured shares: mapping (extracted Crystal properties with an RDL mapping), " +
                                              "expressions (expressions that compile and that Bold Reports' engine accepts), design (design checks that match Crystal or differ only " +
                                              "by an approximation the mapping documents, and the design drawings' likeness when below designImageMatch) and, when the report's own " +
                                              "data is available, the first preview page's likeness when below previewMatch. The batch's conversion rate is the average of the reports' rates. A report is accepted below " +
                                              "100% when no check failed outright (RDL check, designer, viewer, preview) and its rate reaches the accepted rate.",
                },
                ["reports"] = results.Select(r => new Dictionary<string, object>
                {
                    ["name"] = r.Name,
                    ["verdict"] = r.Verdict,
                    ["conversionRate"] = r.RdlFiles.Count == 0 ? "-" : JobResult.Percent(r.SuccessRate),
                    ["mapping"] = JobResult.Percent(r.MappingRate),
                    ["expressions"] = JobResult.Percent(r.ExpressionRate),
                    ["design"] = JobResult.Percent(r.DesignRate),
                    ["designer"] = r.Designer == null ? "not run" : r.Designer.Opened && r.Designer.Errors.Count == 0 ? "opened without errors" : "errors",
                    ["viewer"] = r.Designer == null || !r.Designer.ViewerChecked ? "not checked" : r.Designer.ViewerRendered && r.Designer.ViewerErrors.Count == 0 ? "rendered" : "not rendered",
                    ["reasons"] = r.Reasons.Take(8).ToList(),
                    ["failedOutright"] = r.Blockers.Take(5).ToList(),
                    ["attempts"] = r.Attempts.Select(a => a.Label + ": " + JobResult.Percent(a.Rate) + (a.Chosen ? " (kept)" : string.Empty)).ToList(),
                    ["aiFixesUsed"] = r.AiFixes.Count(f => f.Outcome == "used"),
                    ["aiFixesFailed"] = r.AiFixes.Count(f => f.Failed),
                }).ToList(),
            };
            Ai.AiAnswer answer = Ai.AiClient.Ask(settings, "assess", request, output, "ai-assessment");
            if (!answer.Ok)
            {
                error = answer.Error;
                return null;
            }
            return answer.Answer;
        }
    }
}
