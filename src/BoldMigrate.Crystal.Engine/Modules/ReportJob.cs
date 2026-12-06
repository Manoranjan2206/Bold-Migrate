using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Ai;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Data;
using BoldReports.Convertor.CrystalReportToSSRS.Design;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Snapshots;
using static BoldReports.Convertor.CrystalReportToSSRS.ConsoleUi;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Converts one .rpt and proves the result: Crystal design and preview snapshots, extraction, mapping, the
    /// expression check, RDL confirmation, the Bold designer and preview snapshots, the comparison, and delivery of
    /// RDLs that pass every check. Adopted from RptToRdl Studio (ReportJob); the extraction and the mapping run in this
    /// process with the conversion engine, the previews and renders in the tools under Dependencies\tools.
    /// </summary>
    internal sealed class ReportJob
    {
        readonly Settings _settings;
        readonly string _rpt;
        readonly string _folder;
        readonly string _output;
        readonly string _relative;
        readonly IConversionEventSink _sink;
        readonly string _workRoot;
        JobResult _result;
        string _source;

        // Where the time goes. Phases 4-8 repeat per AI attempt, so the clock runs for the whole job and
        // each phase record carries both its own duration and the elapsed time at which it landed.
        readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();
        long _lastPhaseMs;

        // Phases 1-3 run once; phases 4-8 run for the static conversion and again for each AI attempt, each from a copy of
        // the result after phase 3 (_base), with their files in _work (the report folder, or ai-N).
        JobResult _base;
        string _work;
        DesignModel _crystal;
        string _xml;
        Model.Ledger _currentLedger;

        public Model.Ledger LastLedger => _currentLedger;

        /// <param name="reportFolder">the report's working files (a temporary folder, or _evidence\ of the output)</param>
        /// <param name="outputRoot">the output folder, which receives only the RDL files</param>
        /// <param name="relative">the .rpt's subfolder of the input folder, kept in the output folder</param>
        /// <param name="sink">optional event sink for streaming structured progress, logs, findings, and artifacts</param>
        /// <param name="workRoot">optional root used when computing relative artifact paths</param>
        public ReportJob(Settings settings, string rpt, string reportFolder, string outputRoot, string relative, IConversionEventSink sink = null, string workRoot = null)
        {
            _settings = settings;
            _rpt = rpt;
            _folder = reportFolder;
            _output = outputRoot;
            _relative = relative ?? string.Empty;
            _sink = sink;
            _workRoot = string.IsNullOrEmpty(workRoot) ? reportFolder : workRoot;
            _result = new JobResult { Name = Path.GetFileNameWithoutExtension(rpt), Source = rpt, Folder = reportFolder };
        }

        public JobResult Run()
        {
            DateTime start = DateTime.Now;
            _clock.Restart();
            _lastPhaseMs = 0;
            ProcessRunner.ResetLaunchStats();
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
            Directory.CreateDirectory(_folder);
            try
            {
                RunPhases();
            }
            catch (Exception ex)
            {
                string safeMessage = CrystalSecretRedactor.RedactSecrets(ex.Message);
                // Where it happened (the first frames of the stack), and the whole exception in error.log next to the evidence.
                string where = string.Join(" <- ", (ex.StackTrace ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("at ", StringComparison.Ordinal))
                    .Select(l => { int paren = l.IndexOf('('); return paren > 3 ? l.Substring(3, paren - 3) : l; }).Take(3));
                Record("!", "Unexpected error", State.Fail, ex.GetType().Name + ": " + safeMessage + (where.Length > 0 ? " at " + where : string.Empty));
                Block("unexpected error: " + safeMessage + (where.Length > 0 ? " (at " + where + (_settings.KeepEvidence ? "; see error.log" : string.Empty) + ")" : string.Empty));
                _sink?.OnLog("Error", "CR-UNEXPECTED", ex.GetType().Name + ": " + safeMessage);
                try
                {
                    File.WriteAllText(Path.Combine(_folder, "error.log"), DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + "\r\n" + CrystalSecretRedactor.RedactSecrets(ex.ToString()) + "\r\n");
                }
                catch (IOException)
                {
                    // The evidence folder cannot be written: the message above still carries the place.
                }
            }
            AiAttempts();
            _result.Elapsed = DateTime.Now - start;
            _clock.Stop();
            Decide();
            if (_settings.KeepEvidence)
            {
                HtmlReport.WriteReport(_result, Path.Combine(_folder, "report.html"));
            }
            WriteTimings();
            EmitWorkerEvents();
            return _result;
        }

        /// <summary>
        /// Writes 9-timings.csv: where this report's wall-clock time went, by phase and by external tool.
        /// This is the measurement floor the speed work is judged against — without it, "the conversion is
        /// slow" is an impression, and a change that helps one report and hurts another looks the same.
        /// Written unconditionally (it costs a few hundred bytes) and emitted as a TimingsCsv artifact.
        /// </summary>
        void WriteTimings()
        {
            try
            {
                var csv = new StringBuilder();
                csv.AppendLine("section,name,state,count,duration_ms,elapsed_ms,detail");

                foreach (PhaseRecord phase in _result.Phases ?? Enumerable.Empty<PhaseRecord>())
                {
                    string label = string.IsNullOrWhiteSpace(phase.Number) ? phase.Title : (phase.Number + " " + phase.Title);
                    csv.AppendLine(string.Join(",",
                        "phase",
                        Csv.Field(label),
                        Csv.Field(phase.State.ToString()),
                        "1",
                        phase.DurationMs.ToString(CultureInfo.InvariantCulture),
                        phase.ElapsedMs.ToString(CultureInfo.InvariantCulture),
                        Csv.Field(phase.Detail)));
                }

                foreach (ProcessRunner.LaunchStat stat in ProcessRunner.LaunchStats())
                {
                    csv.AppendLine(string.Join(",",
                        "process",
                        Csv.Field(stat.Exe),
                        stat.TimedOut > 0 ? "TimedOut" : "Ok",
                        stat.Launches.ToString(CultureInfo.InvariantCulture),
                        Millis(stat.TotalSeconds),
                        string.Empty,
                        Csv.Field("slowest " + Millis(stat.SlowestSeconds) + " ms"
                            + (stat.TimedOut > 0 ? "; " + stat.TimedOut.ToString(CultureInfo.InvariantCulture) + " timed out" : string.Empty))));
                }

                string totalMs = ((long)_result.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                csv.AppendLine(string.Join(",",
                    "total",
                    Csv.Field(_result.Name),
                    Csv.Field(_result.Verdict ?? string.Empty),
                    "1",
                    totalMs,
                    totalMs,
                    string.Empty));

                File.WriteAllText(Path.Combine(_folder, "9-timings.csv"), csv.ToString(), Encoding.UTF8);
            }
            catch (Exception)
            {
                // Measurement must never fail a conversion.
            }
        }

        static string Millis(double seconds) =>
            ((long)(seconds * 1000)).ToString(CultureInfo.InvariantCulture);

        void RunPhases()
        {
            string name = _result.Name;
            string extraction = Path.Combine(_folder, "3-extraction");
            string rdlFolder = Path.Combine(_folder, "4-rdl");

            // 1. Crystal design snapshot: the engine reads the .rpt with the Crystal runtime and maps it in one call (it has
            // no separate extraction entry point); its extraction moves to 3-extraction and the design is drawn from it.
            // Phase 4 reports the mapping it wrote.
            Running("1.", "Crystal design snapshot");
            try
            {
                _source = SourceCopy();
            }
            catch (Exception ex)
            {
                Record("1.", "Crystal design snapshot", State.Fail, "the .rpt could not be opened: " + ex.Message +
                       (ex is IOException ? " (it is open in another program; close it there and run again)" : string.Empty));
                Block("the .rpt could not be opened");
                return;
            }
            IReadOnlyList<RdlResult> converted = null;
            Exception failure = null;
            string output = ConsoleUi.Captured(() =>
            {
                try
                {
                    // With the AI assistant the engine also writes <name>.ai-context.json (its names, for the requests).
                    var engine = new CrystalReportToSSRSConverterEngine
                    {
                        WriteAiContext = _settings.AiOn,
                        DataFolders = DataFolders(),
                        MarkerStyle = _settings.MarkerStyle,
                        EventSink = _sink,
                        // The host probes the license once and warns; a missing one must not stop
                        // the conversion, which runs unlicensed with watermarked previews.
                        AllowUnlicensed = true,
                    };
                    converted = engine.ConvertWithResults(_source, Path.Combine(rdlFolder, name + ".rdl"));
                    _currentLedger = engine.LastLedger;
                }
                catch (Exception ex)
                {
                    // Also an access violation inside the Crystal runtime (App.config: legacyCorruptedStateExceptionsPolicy).
                    failure = ex;
                }
            });
            if (Directory.Exists(Path.Combine(rdlFolder, "extraction")))
            {
                MoveFolder(Path.Combine(rdlFolder, "extraction"), extraction);
            }
            string xml = Directory.Exists(extraction) ? Directory.GetFiles(extraction, "*.report.xml", SearchOption.AllDirectories).FirstOrDefault() : null;
            if (xml == null)
            {
                Record("1.", "Crystal design snapshot", State.Fail, "the .rpt could not be read: " + (failure != null ? failure.GetType().Name + ": " + failure.Message : ErrorLine(output)));
                Block("the Crystal Reports runtime could not read the report");
                return;
            }
            DesignModel crystal = CrystalDesignReader.Read(xml);
            _result.CrystalDesign = Path.Combine(_folder, "1-crystal-design.png");
            DesignRenderer.Render(crystal, _result.CrystalDesign, name + ".rpt  -  Crystal Reports design");
            Record("1.", "Crystal design snapshot", State.Ok, crystal.Bands.Count + " sections, " + crystal.Bands.Sum(b => b.Items.Count) + " objects -> " + Path.GetFileName(_result.CrystalDesign));

            // 2. Crystal preview snapshot. It costs one or two CrystalPreview.exe starts, so the
            // cheaper evidence tiers skip it and say so: the design comparison still decides.
            if (_settings.FullEvidence)
            {
                Running("2.", "Crystal preview snapshot");
                CrystalPreviewStep(xml);
            }
            else
            {
                _result.CrystalMode = "skipped";
                Record("2.", "Crystal preview snapshot", State.Skip,
                       "not produced (evidence = " + _settings.Evidence + "); prove this report to capture it");
            }

            // 3. Extraction summary.
            ExtractionStep(output, xml);

            _crystal = crystal;
            _xml = xml;
            _base = _result.Fork();
            _work = _folder;
            ConvertAndProve(null, converted, failure != null ? failure.GetType().Name + ": " + failure.Message : LastLine(output));
        }

        /// <summary>
        /// Steps 4-8 into _work: mapping, expressions, RDL confirmation, the Bold snapshots and the comparison. The static
        /// conversion records what the engine wrote in phase 1 (<paramref name="converted"/>); an AI attempt maps the
        /// extraction again with the assistant's fixes (<paramref name="overrides"/>), in this process, without reading the
        /// .rpt again.
        /// </summary>
        void ConvertAndProve(string overrides, IReadOnlyList<RdlResult> converted, string problem)
        {
            string name = _result.Name;
            DesignModel crystal = _crystal;
            string rdlFolder = Path.Combine(_work, "4-rdl");

            // 4. Mapping to RDL, with its ledger counts and checks.
            Running("4.", "Map to RDL");
            if (overrides != null)
            {
                converted = MapAgain(Path.Combine(rdlFolder, name + ".rdl"), overrides, out problem);
            }
            _result.Mapping = (converted ?? new RdlResult[0]).Select(MappingRow.From).ToList();
            if (_result.Mapping.Count == 0)
            {
                Record("4.", "Map to RDL", State.Fail, "no RDL was written: " + problem);
                Block("the converter wrote no RDL");
                return;
            }
            MappingStep();
            string mainRdl = converted.First(r => r.Report == "(main)").RdlPath;
            List<string> subreports = converted.Where(r => r.Report != "(main)").Select(r => r.RdlPath).ToList();
            _result.RdlFiles = new[] { mainRdl }.Concat(subreports).ToList();
            if (_settings.AiOn)
            {
                string written = Path.Combine(_work, "4-rdl-as-written");
                Directory.CreateDirectory(written);
                _result.RdlAsWritten = _result.RdlFiles.Where(File.Exists).Select(f =>
                {
                    string copy = Path.Combine(written, Path.GetFileName(f));
                    File.Copy(f, copy, true);
                    return copy;
                }).ToList();
            }

            // 5. Expressions: compiled by the converter, then checked (and repaired) with Bold's engine.
            Running("5.", "Expression validation");
            ExpressionStep(mainRdl, subreports);

            // 6. RDL confirmation.
            RdlStep();

            // 7. Bold designer and preview snapshots, and the RDL design drawn like the Crystal one.
            // The first two are where most of a report's wall-clock time goes — a designer host, a
            // headless browser and cold BoldRender starts — so they are what the cheaper tiers drop.
            // The RDL design below is read in-process and costs nothing, so it is always drawn.
            if (_settings.FullEvidence)
            {
                DesignerStep(mainRdl);
                Running("   ", "Bold preview snapshot");
                BoldPreviewStep(mainRdl);
            }
            else
            {
                _result.DesignerNote = "no Bold designer snapshot (evidence = " + _settings.Evidence + ")";
                Record("7.", "Bold snapshots", State.Skip,
                       "the designer and preview snapshots were not produced (evidence = " + _settings.Evidence +
                       "); prove this report to capture them");
            }
            DesignModel rdl = RdlDesignReader.Read(mainRdl, crystal);
            _result.RdlDesign = Path.Combine(_work, "7-rdl-design.png");
            DesignRenderer.Render(rdl, _result.RdlDesign, name + ".rdl  -  RDL design");

            // 8. Comparison.
            CompareStep(crystal, rdl, BoldReports.Convertor.CrystalReportToSSRS.Compare.Ledger.Load(Path.Combine(rdlFolder, name + ".mapping.csv")));
        }

        /// <summary>
        /// Moves a folder the converter has just written. A virus scanner or the search indexer can still hold one of its
        /// files for a moment ("Access to the path is denied"): the move is tried again for a few seconds.
        /// </summary>
        static void MoveFolder(string source, string target)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(source, target);
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 10)
                {
                    System.Threading.Thread.Sleep(500 * attempt);
                }
            }
        }

        void CrystalPreviewStep(string xml)
        {
            string pdf = Path.Combine(_folder, "2-crystal-preview.pdf"), json = Path.Combine(_folder, "2-crystal-preview.json");
            string parameters = string.Concat(DefaultParameters(xml).Select(p => " --param " + ProcessRunner.Quote(p.name + "=" + p.value)));
            string saved = Path.Combine(_folder, "2-crystal-saved-data.xml");
            ProcessRunner.Run run = ProcessRunner.Start(_settings.CrystalPreview, ProcessRunner.Quote(_source) + " " + ProcessRunner.Quote(pdf) + " --json " + ProcessRunner.Quote(json) + parameters +
                                                        " --saved-data " + ProcessRunner.Quote(saved) + " --pages " + _settings.PreviewPages, _settings.TimeoutSeconds);
            _result.SavedData = File.Exists(saved) ? saved : null;
            _result.HasSubreports = SafeCrystalXml.LoadFile(xml).Root.Elements("Subreport").Any();
            Dictionary<string, object> info = File.Exists(json) ? new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(json)) : new Dictionary<string, object>();
            _result.CrystalMode = info.TryGetValue("mode", out object mode) ? mode as string : "failed";
            if (run.TimedOut)
            {
                _result.CrystalMode = "failed";
                _result.CrystalProblem = "the Crystal export took longer than " + _settings.TimeoutSeconds + " s";
            }
            else if (_result.CrystalMode == "failed" || !File.Exists(pdf))
            {
                _result.CrystalMode = "failed";
                _result.CrystalProblem = info.TryGetValue("error", out object error) ? error as string : LastLine(run.Output);
            }
            // Without the report's database (or with only the main report's saved records when it has subreports),
            // both previews read CSV data: the data folders' files, else dummy rows.
            bool folderData = _settings.DataFolders.Count > 0 && PreviewData.Read(xml).Any(t => _settings.DataFolders.Any(d => File.Exists(Path.Combine(d, t.Name + ".csv"))));
            if (_result.CrystalMode == "failed" || (_result.CrystalMode == "saved" && (_result.HasSubreports || folderData)))
            {
                string reason = _result.CrystalMode == "failed" ? _result.CrystalProblem
                    : _result.HasSubreports ? "the subreports' saved records cannot be read" : "the data folder holds the report's tables";
                if (CsvData(xml, parameters, pdf, json))
                {
                    _result.PreviewNote = "CSV data instead of the database: " + reason;
                }
            }
            if (_csvProblem != null)
            {
                _result.CrystalProblem = _result.CrystalMode == "failed" ? _result.CrystalProblem + "; " + _csvProblem : _csvProblem;
            }
            if (_result.CrystalMode == "failed")
            {
                Record("2.", "Crystal preview snapshot", State.Skip, "no preview: " + _result.CrystalProblem);
                return;
            }
            _result.CrystalPages = PdfRaster.Render(_settings, pdf, Path.Combine(_folder, "2-crystal-preview"), _settings.PreviewPages, out _result.CrystalPageCount);
            string data = _result.CrystalMode == "static" ? "report without database" : _result.CrystalMode == "live" ? "live database data"
                : _result.CrystalMode == "csv" ? "CSV data (" + _result.CsvNote + ")"
                : "data saved in the .rpt" + (_result.SavedData != null ? " (" + SafeCrystalXml.LoadFile(_result.SavedData).Root.Elements("Row").Count() + " records)" : string.Empty);
            Record("2.", "Crystal preview snapshot", _csvProblem == null ? State.Ok : State.Warn, "first " + _result.CrystalPageCount + " page(s), " + data +
                   (_csvProblem != null ? " (" + _csvProblem + ")" : string.Empty) + " -> " + Path.GetFileName(_result.CrystalPages.FirstOrDefault() ?? pdf));
        }

        /// <summary>
        /// Prepares the CSV data (2-data: the data folders' files, else dummy rows), loads it into LocalDB for the Bold
        /// preview and exports the Crystal preview again from it.
        /// </summary>
        bool CsvData(string xml, string parameters, string pdf, string json)
        {
            string folder = Path.Combine(_folder, "2-data");
            try
            {
                List<PreviewTable> tables = PreviewData.Read(xml);
                if (tables.Count == 0)
                {
                    return false;
                }
                (int fromFolder, int dummy) = PreviewData.Write(xml, tables, _settings.DataFolders, folder);
                _result.CsvDummy = dummy;
                if (!DatabaseProbe.LocalDbInstalled)
                {
                    // Said at once: a connection to a LocalDB that is not installed takes 15 s to fail.
                    _csvProblem = "CSV data could not be prepared: SQL Server LocalDB is not installed (the Bold preview reads the CSV data from it)";
                    return false;
                }
                PreviewData.Load(folder, tables);
                _result.CsvNote = (fromFolder > 0 ? fromFolder + " table(s) from the data folder" : string.Empty) +
                                  (fromFolder > 0 && dummy > 0 ? ", " : string.Empty) + (dummy > 0 ? dummy + " table(s) of dummy rows" : string.Empty);
            }
            catch (Exception ex)
            {
                _csvProblem = "CSV data could not be prepared: " + ex.Message;
                return false;
            }
            ProcessRunner.Run run = ProcessRunner.Start(_settings.CrystalPreview, ProcessRunner.Quote(_source) + " " + ProcessRunner.Quote(pdf) + " --json " + ProcessRunner.Quote(json) + parameters +
                                                        " --csv " + ProcessRunner.Quote(folder) + " --pages " + _settings.PreviewPages, _settings.TimeoutSeconds);
            Dictionary<string, object> info = File.Exists(json) ? new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(json)) : new Dictionary<string, object>();
            if (!run.TimedOut && info.TryGetValue("mode", out object mode) && mode as string == "csv" && File.Exists(pdf))
            {
                _result.CrystalMode = "csv";
                _result.CsvData = folder;
                _result.CrystalProblem = null;
                return true;
            }
            _csvProblem = "the Crystal preview with CSV data failed: " + (run.TimedOut ? "timed out" : info.TryGetValue("error", out object error) ? error as string : LastLine(run.Output));
            return false;
        }

        string _csvProblem;

        /// <summary>
        /// The value each main-report parameter gets in the RDL as its default (the converter's rule: the initial
        /// value, else the value saved with the report), so the Crystal preview runs with the same values as the Bold one.
        /// </summary>
        static IEnumerable<(string name, string value)> DefaultParameters(string xml)
        {
            XElement parameters = SafeCrystalXml.LoadFile(xml).Root.Element("MainReport")?.Element("Parameters");
            foreach (XElement p in parameters?.Elements("Parameter") ?? Enumerable.Empty<XElement>())
            {
                string Value(XElement e, string key) => e.Elements().FirstOrDefault(c => (string)c.Attribute("key") == key)?.Value;
                if (Value(p, "ParameterType") != "crParameterFieldTypeReportParameter")
                {
                    continue;
                }
                string FirstOf(string list) => p.Elements("List").FirstOrDefault(l => (string)l.Attribute("key") == list)?.Elements("Item")
                    .Select(i => Value(i, "Value")).FirstOrDefault(v => v != null);
                string value = FirstOf("InitialValues") ?? FirstOf("CurrentValues");
                if (value != null)
                {
                    yield return ((string)p.Attribute("name"), value);
                }
            }
        }

        void ExtractionStep(string output, string xml)
        {
            Match stats = Regex.Match(output ?? string.Empty, @"objects: (\d+), properties: (\d+).*?extraction errors: (\d+)");
            XDocument xmlDoc = SafeCrystalXml.LoadFile(xml);
            XElement main = xmlDoc.Root.Element("MainReport");
            int items = main.Descendants("ReportItem").Count(), formulas = main.Element("Formulas")?.Elements().Count() ?? 0;
            int parameters = main.Element("Parameters")?.Elements().Count() ?? 0, subreports = xmlDoc.Root.Elements("Subreport").Count();
            string detail = (stats.Success ? int.Parse(stats.Groups[2].Value, CultureInfo.InvariantCulture).ToString("N0", CultureInfo.InvariantCulture) + " properties, " : string.Empty) +
                            items + " objects, " + formulas + " formulas, " + parameters + " parameters, " + subreports + " subreports";
            bool errors = stats.Success && stats.Groups[3].Value != "0";
            Record("3.", "Extract properties", errors ? State.Warn : State.Ok, detail + (errors ? " (" + stats.Groups[3].Value + " extraction errors)" : string.Empty));
        }

        void MappingStep()
        {
            int props = _result.Properties, unmapped = _result.Mapping.Sum(m => m.Unmapped), none = _result.Mapping.Sum(m => m.NoEquivalent);
            string detail = (_result.MappedShare * 100).ToString("0.0", CultureInfo.InvariantCulture) + "% mapped (" + props.ToString("N0", CultureInfo.InvariantCulture) + " properties: " +
                            _result.Mapping.Sum(m => m.Mapped) + " mapped, " + _result.Mapping.Sum(m => m.Approximated) + " approximated, " + _result.Mapping.Sum(m => m.NotApplicable) +
                            " n/a, " + none + " no equivalent, " + unmapped + " unmapped) in " + _result.Mapping.Count + " RDL file(s)";
            bool full = unmapped == 0 && none == 0;
            Record("4.", "Map to RDL", full ? State.Ok : State.Fail, detail);
            if (!full)
            {
                _result.Reasons.Add("mapping is not 100%: " + unmapped + " unmapped, " + none + " without an RDL equivalent");
            }
        }

        void ExpressionStep(string mainRdl, List<string> subreports)
        {
            int compiled = _result.Mapping.Sum(m => m.Expressions), failed = _result.Mapping.Sum(m => m.ExpressionFailures);
            bool code = _result.Mapping.All(m => m.CodeOk == "yes");
            _result.Expressions = new ExpressionValidator(_settings, _work).Validate(mainRdl, subreports);
            ExpressionReport x = _result.Expressions;
            WriteExpressions(Path.Combine(_work, "5-expressions.csv"), x);
            var parts = new List<string> { x.Entries.Count + " expressions", "compile " + (failed == 0 && code ? "ok" : failed + " failed" + (code ? string.Empty : ", report code failed")), "Bold engine " + (x.Pass ? "ok" : "errors") };
            if (x.Repaired > 0) parts.Add(x.Repaired + " repaired");
            if (x.DataDependentErrors.Count > 0) parts.Add("sample-data notes " + x.DataDependentErrors.Count);
            if (x.Loops > 0) parts.Add(x.Loops + " loop(s)");
            bool ok = failed == 0 && code && x.Pass;
            Record("5.", "Expression validation", ok ? State.Ok : State.Fail, string.Join(", ", parts));
            if (!ok)
            {
                _result.Reasons.Add("expressions: " + (failed > 0 ? failed + " do not compile; " : string.Empty) + (!code ? "report code does not compile; " : string.Empty) +
                                    (x.Failed > 0 ? x.Failed + " rejected by Bold Reports; " : string.Empty) + (x.RemainingErrors.Count > 0 ? "render errors: " + Shorten(x.RemainingErrors[0], 160) : string.Empty));
            }
        }

        void RdlStep()
        {
            var problems = new List<string>();
            var files = new List<string>();
            foreach (string path in _result.RdlFiles)
            {
                if (!File.Exists(path))
                {
                    problems.Add(Path.GetFileName(path) + " missing");
                    continue;
                }
                files.Add(Path.GetFileName(path) + " (" + Math.Max(1, new FileInfo(path).Length / 1024) + " KB)");
                try
                {
                    XDocument doc = SafeCrystalXml.LoadFile(path);
                    XNamespace ns = doc.Root.Name.Namespace;
                    if (ns.NamespaceName != "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition")
                    {
                        problems.Add(Path.GetFileName(path) + ": not RDL 2016/01");
                    }
                    string[] items = { "Textbox", "Rectangle", "Line", "Image", "Subreport", "Tablix", "Chart", "GaugePanel", "CustomReportItem" };
                    int unstyled = doc.Root.Descendants().Count(e => items.Contains(e.Name.LocalName) && e.Element(ns + "Style")?.Element(ns + "Border") == null);
                    if (unstyled > 0)
                    {
                        problems.Add(Path.GetFileName(path) + ": " + unstyled + " items without Style/Border (the designer needs them)");
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(Path.GetFileName(path) + ": " + ex.Message);
                }
            }
            foreach (MappingRow m in _result.Mapping.Where(m => m.BoldCheck != "ok"))
            {
                problems.Add(m.Rdl + ": Bold Reports load check " + m.BoldCheck);
            }
            Record("6.", "RDL confirmation", problems.Count == 0 ? State.Ok : State.Fail,
                problems.Count == 0 ? string.Join(", ", files) + "; RDL 2016/01, Bold load ok, designer shape ok" : string.Join("; ", problems));
            _result.RdlProblems = problems;
            if (problems.Count > 0)
            {
                Block("RDL check: " + problems[0]);
            }
        }

        void DesignerStep(string mainRdl)
        {
            string mode = Settings.NormalizeDesignerMode(_settings.DesignerMode);
            if (mode == "none")
            {
                _result.DesignerNote = "the Report Designer snapshot was switched off (designerMode = none)";
                Record("7.", "Bold designer snapshot", State.Skip, "switched off (designerMode = none)");
                if (_sink == null)
                {
                    Block("the Report Designer snapshot was switched off");
                }
                return;
            }
            if (mode != "host" && mode != "desktop")
            {
                // The headless designer (no desktop app, nothing leaves the machine) when it is built and a browser is there;
                // else desktop Report Designer if installed; else skip safely (never upload to an external online demo).
                mode = File.Exists(_settings.BoldHost) && (_settings.Browser ?? HostedDesigner.FindBrowser()) != null ? "host"
                    : File.Exists(_settings.Designer) ? "desktop" : "unavailable";
            }
            if (mode == "unavailable")
            {
                _result.DesignerNote = "no headless browser/host or desktop Report Designer is available on this machine";
                Record("7.", "Bold designer snapshot", State.Skip, "not checked: " + _result.DesignerNote);
                return;
            }
            Running("7.", "Bold designer snapshot");
            _result.DesignerPng = Path.Combine(_work, "7-bold-designer.png");
            if (mode == "host")
            {
                HostedDesignerStep(mainRdl);
                return;
            }
            _result.Designer = BoldDesignerSnapshot.Capture(_settings.Designer, mainRdl, _result.DesignerPng, _settings.DesignerSeconds);
            _result.DesignerWhere = "Bold Reports Report Designer (desktop)";
            DesignerResult d = _result.Designer;
            if (!d.Captured)
            {
                _result.DesignerPng = null;
                if (DesignerUnavailable(d.Problem))
                {
                    // The designer cannot run on this machine (no browser, the host does not start, no internet for the online
                    // designer): nothing was learned about the report, so nothing counts against it.
                    _result.DesignerNote = "the Report Designer could not run here (" + Shorten(d.Problem, 140) + ")";
                    Record("7.", "Bold designer snapshot", State.Skip, "not checked: " + Shorten(d.Problem, 200));
                }
                else
                {
                    Record("7.", "Bold designer snapshot", State.Fail, d.Problem);
                    Block("Report Designer: " + d.Problem);
                }
            }
            else if (d.Errors.Count > 0)
            {
                Record("7.", "Bold designer snapshot", State.Fail, d.Errors.Count + " designer error(s): " + Shorten(d.Errors[0], 160));
                Block("the Report Designer reported errors for the report");
            }
            else
            {
                Record("7.", "Bold designer snapshot", State.Ok, "opened in " + _result.DesignerWhere + ", 0 errors -> " + Path.GetFileName(d.Png));
            }
        }

        /// <summary>
        /// Opens the report in Bold's Report Designer and previews it in the Report Viewer, both in a headless browser
        /// over a local host (BoldDesignerHost): no desktop designer, nothing uploaded. The report is first staged (with
        /// the data sources of the preview's data mode, its subreports referred to by full path) into 7-host\.
        /// </summary>
        void HostedDesignerStep(string mainRdl)
        {
            string data = DataMode(out string extra);
            string stage = Path.Combine(_work, "7-host");
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, true);
            }
            RenderResult staged = BoldRenderer.Render(_settings, mainRdl, Path.Combine(stage, "unused.pdf"), data, Path.Combine(_work, "render-work"), (extra ?? string.Empty) + " --stage " + ProcessRunner.Quote(stage));
            string report = Path.GetFileName(mainRdl);
            if (!File.Exists(Path.Combine(stage, report)))
            {
                Record("7.", "Bold designer snapshot", State.Fail, "the report could not be prepared for the designer: " + (staged.Errors.FirstOrDefault() ?? "no output"));
                Block("Report Designer: the report could not be prepared");
                _result.DesignerPng = null;
                return;
            }
            string viewerPng = Path.Combine(_work, "7-bold-viewer.png");
            // Except with live data, the staged report reads its rows from LocalDB: without it the viewer only waits out the
            // connection timeout to show a data error, so it is not opened. A report without a dataset reads no data at all.
            bool readsData = Directory.GetFiles(stage, "*.rdl").Any(f => SafeCrystalXml.LoadFile(f).Descendants().Any(e => e.Name.LocalName == "DataSet"));
            bool viewer = data == "live" || !readsData || DatabaseProbe.LocalDbInstalled;
            // The license key is in this process's environment (from the key file or another source); the host inherits it.
            _result.Designer = HostedDesigner.Capture(_settings.BoldHost, _settings.Browser, null, stage, report, _result.DesignerPng, viewerPng, viewer, _settings.DesignerSeconds,
                ViewerParameters(Path.Combine(stage, report)));
            _result.DesignerWhere = "Bold Reports Report Designer and Viewer (headless browser, local host)";
            DesignerResult d = _result.Designer;
            if (!viewer && d.Captured && d.Problem == null)
            {
                d.Problem = "the Report Viewer reads the sample data from SQL Server LocalDB, which is not installed";
            }
            if (!d.Captured)
            {
                _result.DesignerPng = null;
                if (DesignerUnavailable(d.Problem))
                {
                    // The designer cannot run on this machine (no browser, the host does not start, no internet for the online
                    // designer): nothing was learned about the report, so nothing counts against it.
                    _result.DesignerNote = "the Report Designer could not run here (" + Shorten(d.Problem, 140) + ")";
                    Record("7.", "Bold designer snapshot", State.Skip, "not checked: " + Shorten(d.Problem, 200));
                }
                else
                {
                    Record("7.", "Bold designer snapshot", State.Fail, d.Problem);
                    Block("Report Designer: " + d.Problem);
                }
                return;
            }
            if (d.ViewerText != null)
            {
                File.WriteAllText(Path.Combine(_work, "7-bold-viewer.txt"), d.ViewerText);
            }
            string viewerDetail = d.ViewerRendered ? "viewer rendered" + (string.IsNullOrEmpty(d.ViewerPages) ? string.Empty : " (" + d.ViewerPages + " page(s))") : "viewer NOT rendered";
            if (!d.Opened || d.Errors.Count > 0)
            {
                Record("7.", "Bold designer snapshot", State.Fail, (d.Errors.Count == 0 ? "the designer did not open the report" : d.Errors.Count + " designer error(s): " + Shorten(d.Errors[0], 160)) + "; " + viewerDetail);
                Block("the Report Designer reported errors for the report");
            }
            else if (!d.ViewerChecked)
            {
                // The viewer step did not complete (the host or the browser stopped): the preview is unproven.
                string why = d.Problem ?? "the viewer step did not run";
                if (!viewer)
                {
                    // The viewer was not opened because its data needs LocalDB, which this machine lacks: a tool missing here,
                    // not a fault of the report. The Bold preview step that follows renders the report's records with Bold
                    // Reports' engine, and blocks the report if that fails.
                    Record("7.", "Bold designer snapshot", State.Ok, "opened in the headless designer, 0 errors; viewer not opened: " + Shorten(why, 160) +
                           " (the Bold preview renders the report)");
                }
                else if (!_result.RealData && StandInIssue(why))
                {
                    // Without the report's own data the viewer shows nothing about the RDL: its being out of reach here does not count.
                    _result.PreviewNote = "the Report Viewer could not run here (" + Shorten(why, 120) + "); the design comparison decides";
                    Record("7.", "Bold designer snapshot", State.Ok, "opened in the headless designer, 0 errors; viewer not checked: " + Shorten(why, 160));
                }
                else
                {
                    Record("7.", "Bold designer snapshot", State.Fail, "designer opened the report, but the viewer was not reached: " + Shorten(why, 200));
                    Block("the Report Viewer was not reached: " + Shorten(why, 160));
                }
            }
            else if (!_result.RealData && (d.ViewerErrors.Count > 0 || !d.ViewerRendered) && d.ViewerErrors.All(StandInIssue))
            {
                // The viewer needs the report's data, which is not available here: the designer (layout only) decides.
                Record("7.", "Bold designer snapshot", State.Ok, "opened in the headless designer, 0 errors; viewer not checked: the report's data is not available here (" +
                       Shorten(d.ViewerErrors.FirstOrDefault() ?? "it did not render", 140) + ")");
            }
            else if (!d.ViewerRendered || d.ViewerErrors.Count > 0)
            {
                Record("7.", "Bold designer snapshot", State.Fail, "designer opened the report, but the viewer failed: " + Shorten(d.ViewerErrors.FirstOrDefault() ?? "not rendered", 200));
                Block("the Report Viewer could not preview the report: " + Shorten(d.ViewerErrors.FirstOrDefault() ?? "not rendered", 160));
            }
            else
            {
                Record("7.", "Bold designer snapshot", State.Ok, "opened in the headless designer, 0 errors; " + viewerDetail + " -> " + Path.GetFileName(d.Png));
            }
        }

        /// <summary>
        /// Values for the viewer's parameters that have no default (a required prompt would keep the viewer waiting for
        /// input), as the JSON the viewer takes; null when every parameter has a default. Dates cover a wide range so
        /// the preview has rows; the others get a sample of their type.
        /// </summary>
        internal static string ViewerParameters(string rdlFile)
        {
            var items = new List<string>();
            XDocument doc = SafeCrystalXml.LoadFile(rdlFile);
            XNamespace ns = doc.Root.GetDefaultNamespace();
            foreach (XElement parameter in doc.Descendants(ns + "ReportParameter"))
            {
                if (parameter.Element(ns + "DefaultValue") != null || parameter.Element(ns + "Hidden")?.Value == "true")
                {
                    continue;
                }
                string name = (string)parameter.Attribute("Name");
                string type = parameter.Element(ns + "DataType")?.Value;
                string value;
                switch (type)
                {
                    case "DateTime": value = name.EndsWith("_To", StringComparison.Ordinal) ? "12/31/2030 12:00:00 AM" : name.EndsWith("_From", StringComparison.Ordinal) ? "1/1/2000 12:00:00 AM" : "1/1/2026 12:00:00 AM"; break;
                    case "Integer":
                    case "Float": value = "1"; break;
                    case "Boolean": value = "true"; break;
                    default: value = "Sample 1"; break;
                }
                string quoted = "\"" + value + "\"";
                items.Add("{\"name\":\"" + name + "\",\"labels\":[" + quoted + "],\"values\":[" + quoted + "],\"nullable\":false}");
            }
            return items.Count == 0 ? null : "[" + string.Join(",", items) + "]";
        }

        /// <summary>The data the previews use: live data when Crystal could read the database, CSV data, the records saved in the .rpt, else sample rows.</summary>
        string DataMode(out string extra)
        {
            string data = _result.CrystalMode == "live" ? "live" : _result.CrystalMode == "csv" ? "csv" : _result.CrystalMode == "saved" && _result.SavedData != null ? "saved" : "sample";
            extra = data == "csv" ? " --csv " + ProcessRunner.Quote(_result.CsvData) : null;
            if (data == "saved")
            {
                extra = " --saved " + ProcessRunner.Quote(_result.SavedData) + string.Concat(SafeCrystalXml.LoadFile(_result.SavedData).Root.Elements("Parameter")
                    .Select(p => " --param " + ProcessRunner.Quote(Formula.RdlNames.Parameter((string)p.Attribute("name")) + "=" + (string)p.Attribute("value"))));
            }
            return data;
        }

        void BoldPreviewStep(string mainRdl)
        {
            // The same records as the Crystal preview: live data when Crystal could read the database, the records
            // saved in the .rpt when it showed those (with the parameter values saved with them), else sample rows.
            string data = DataMode(out string extra);
            string pdf = Path.Combine(_work, "7-bold-preview.pdf");
            _result.BoldPreview = BoldRenderer.Render(_settings, mainRdl, pdf, data, Path.Combine(_work, "render-work"), extra);
            RenderResult r = _result.BoldPreview;
            if (File.Exists(pdf) && new FileInfo(pdf).Length > 0)
            {
                _result.BoldPages = PdfRaster.Render(_settings, pdf, Path.Combine(_work, "7-bold-preview"), _settings.PreviewPages, out _result.BoldPageCount);
            }
            string dataText = data == "live" ? "live database data" : data == "csv" ? "the same CSV data (LocalDB " + PreviewData.DatabaseFor(Path.Combine(_folder, "2-data")) + ")"
                : data == "saved" ? "the records saved in the .rpt" + (_result.HasSubreports ? " (subreports: sample data)" : string.Empty)
                : _result.CrystalMode == "static" ? "report without database" : "sample data";
            if (r.Ok)
            {
                Record("   ", "Bold preview snapshot", State.Ok, _result.BoldPageCount + " page(s), " + dataText + " -> " + Path.GetFileName(_result.BoldPages.FirstOrDefault() ?? pdf) +
                       (r.Notes.Count > 0 ? "; " + r.Notes[0] : string.Empty));
                if (r.Notes.Count > 0)
                {
                    _result.PreviewNote = r.Notes[0];
                }
            }
            else if (!_result.RealData && (r.Errors.Count > 0 || r.TimedOut) && r.Errors.All(StandInIssue))
            {
                // The report's database is not available here and the stand-in rows do not fit its query: the preview
                // shows nothing about the RDL, so it does not count (the expressions were checked with sample rows).
                string said = r.Errors.FirstOrDefault() ?? "it took too long";
                _result.PreviewNote = "the report's data is not available here; the Bold preview could not be made with stand-in data: " + Shorten(said, 160);
                Record("   ", "Bold preview snapshot", State.Skip, "not checked: the report's data is not available here (" + Shorten(said, 140) + ")");
            }
            else
            {
                string traced = r.Errors.Count == 0 ? null : Trace(mainRdl, data, extra, r.Errors[0]);
                Record("   ", "Bold preview snapshot", State.Fail, (r.Errors.Count == 0 ? "no output" : r.Errors.Count + " error(s): " + Shorten(r.Errors[0], 160)) + traced);
                Block("Bold Reports preview: " + (r.Errors.FirstOrDefault() ?? "no output"));
            }
        }

        /// <summary>
        /// A preview problem that says nothing about the RDL when the report's own data is not available: reading the data
        /// failed (<see cref="DataError"/>), or the preview could not be made here (the machine's LocalDB, browser or designer
        /// host did not answer, a time limit passed, a path was too long). With the report's own data these are not excused:
        /// there a hang or error points at the RDL.
        /// </summary>
        static bool DesignerUnavailable(string problem) =>
            Regex.IsMatch(problem ?? string.Empty, @"no Edge or Chrome|did not start|debugging port|is the internet reachable|could not be started|not installed|scripts come from", RegexOptions.IgnoreCase);

        /// <summary>
        /// An error that blames the environment rather than the RDL, so the phase is skipped instead of failed.
        /// One case is deliberately not excused: the CSV sandbox is ours and we just loaded it, so an error that
        /// names it means the data was there and then became unreachable. That is the failure a single shared
        /// sandbox used to cause by evicting a concurrent report mid-render, and excusing it is what let it go
        /// unnoticed — it degraded the evidence instead of failing.
        /// </summary>
        bool StandInIssue(string error)
        {
            if (!string.IsNullOrEmpty(error) && string.Equals(_result.CrystalMode, "csv", StringComparison.OrdinalIgnoreCase))
            {
                string sandbox = PreviewData.DatabaseFor(Path.Combine(_folder, "2-data"));
                if (error.IndexOf(sandbox, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }
            return IsEnvironmentIssue(error);
        }

        static bool IsEnvironmentIssue(string error) =>
            DataError(error) ||
            Regex.IsMatch(error ?? string.Empty, @"took longer than|timed out|Timeout Expired|timeout period|wrote no result|did not start|stopped answering|debugging port|" +
                                                 @"no Edge or Chrome|scripts come from|page did not load|did not render the report within|did not run|LocalDB|SQL Server Express|" +
                                                 @"Could not find a part of the path|PathTooLong|being used by another process", RegexOptions.IgnoreCase);

        /// <summary>An error about reading data (the connection, the query, a table), not about the RDL's layout or expressions.</summary>
        static bool DataError(string error) =>
            Regex.IsMatch(error ?? string.Empty, @"data/connection string|Data cannot be retrieved|Invalid object name|Invalid column name|Login failed|Cannot open database|" +
                                                 @"network-related|server was not found|SqlException|OleDb|ODBC|connection (string|could not|failed|refused)|" +
                                                 // PostgreSQL (Npgsql), MySQL (MySqlConnector), Oracle (ODP.NET) and the Access engine's drivers.
                                                 @"Failed to connect to|Unable to connect to any of the specified MySQL hosts|Oracle Communication|\bORA-\d+|" +
                                                 @"password authentication failed|Access denied for user|No such host is known|could not find file|" +
                                                 @"relation "".*"" does not exist|Table '.*' doesn't exist", RegexOptions.IgnoreCase);

        /// <summary>
        /// The expression behind a preview error, found by bisecting with the preview's data (the expression check used
        /// sample rows): it is recorded as failed in the expression results, so the expression share counts it and the AI
        /// assistant is told which expression fails and why. Returns a note for the phase line.
        /// </summary>
        string Trace(string mainRdl, string data, string extra, string error)
        {
            if (_result.Expressions == null)
            {
                return string.Empty;
            }
            ExpressionEntry culprit = new ExpressionValidator(_settings, _work).Locate(mainRdl, _result.RdlFiles.Skip(1), data, extra, error);
            if (culprit == null)
            {
                return "; not traced to one expression";
            }
            ExpressionEntry entry = _result.Expressions.Entries.FirstOrDefault(e => e.File == culprit.File && e.Item == culprit.Item && e.Element == culprit.Element && e.Expression == culprit.Expression);
            if (entry == null)
            {
                _result.Expressions.Entries.Add(culprit);
                entry = culprit;
            }
            entry.Status = "failed";
            entry.Note = culprit.Note;
            WriteExpressions(Path.Combine(_work, "5-expressions.csv"), _result.Expressions);
            return "; traced to " + entry.Item + "/" + entry.Element + ": " + Shorten(entry.Expression, 120);
        }

        void CompareStep(DesignModel crystal, DesignModel rdl, BoldReports.Convertor.CrystalReportToSSRS.Compare.Ledger ledger)
        {
            _result.Design = DesignComparer.Compare(crystal, rdl, ledger);
            DesignComparison d = _result.Design;
            WriteChecks(Path.Combine(_work, "8-design-checks.csv"), d);
            // The design drawings, compared with their items only: the section bars and the marks of suppressed sections
            // only explain the picture (a box spanning sections covers the bars in Crystal's drawing, not in the RDL's).
            string drawings;
            if (_settings.CompareDesignImages)
            {
                string crystalItems = Path.Combine(_work, "8-design-crystal-items.png"), rdlItems = Path.Combine(_work, "8-design-rdl-items.png");
                DesignRenderer.Render(crystal, crystalItems, string.Empty, itemsOnly: true);
                DesignRenderer.Render(rdl, rdlItems, string.Empty, itemsOnly: true);
                _result.DesignDiff = Path.Combine(_work, "8-design-diff.png");
                _result.DesignImageScore = ImageComparer.Compare(crystalItems, rdlItems, _result.DesignDiff).Score;
                _result.DesignImagePass = _result.DesignImageScore >= _settings.DesignImageMatch;
                drawings = (_result.DesignImageScore * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            }
            else
            {
                // -1 is the "not measured" value DesignRate already understands, so the drawings
                // drop out of the score rather than counting as a zero.
                _result.DesignImageScore = -1;
                _result.DesignImagePass = true;
                drawings = "not measured (evidence = none)";
            }
            string designDetail = (d.Score * 100).ToString("0.0", CultureInfo.InvariantCulture) + "% (" + d.Matched + "/" + d.Total + " checks" +
                                  (d.Documented > 0 ? ", " + d.Documented + " documented approximation(s)" : string.Empty) + (d.Unexplained > 0 ? ", " + d.Unexplained + " unexplained" : string.Empty) +
                                  "), drawings " + drawings + " alike";
            Record("8.", "Compare design", d.Pass && _result.DesignImagePass ? State.Ok : State.Fail, designDetail);
            if (!d.Pass)
            {
                DesignCheck first = d.Checks.First(c => !c.Ok && !c.Documented);
                _result.Reasons.Add("design differs: " + d.Unexplained + " unexplained difference(s), first " + first.Item + " " + first.Attribute + " (" + first.Crystal + " vs " + first.Rdl + ")");
            }
            if (!_result.DesignImagePass)
            {
                _result.Reasons.Add("design drawings differ: " + drawings + " alike (at least " + (_settings.DesignImageMatch * 100).ToString("0.#", CultureInfo.InvariantCulture) +
                                    "% needed; 8-design-diff.png: red only in Crystal, blue only in the RDL)");
            }

            // The previews: only the first page, and only when both show the report's own data.
            // A cheaper evidence tier produced no previews at all, which is a different thing from
            // having produced them and found them incomparable. Say which, so "prove this report"
            // is read as the next step rather than as a problem with the report.
            if (!_settings.FullEvidence)
            {
                _result.PreviewNote = "no previews were produced (evidence = " + _settings.Evidence +
                                      "): the design comparison decides. Prove this report to capture them.";
                Record("   ", "Compare preview", State.Skip,
                       "not produced (evidence = " + _settings.Evidence + "); the design comparison decides");
                return;
            }
            if (_settings.ComparePreview == "false")
            {
                _result.PreviewNote = "the previews are not compared (comparePreview = false): the design comparison decides";
                Record("   ", "Compare preview", State.Skip, "switched off (comparePreview = false); the previews are shown as evidence");
                return;
            }
            bool sameData = _settings.ComparePreview == "true"
                ? _result.CrystalMode == "static" || _result.CrystalMode == "live" || _result.CrystalMode == "csv" || (_result.CrystalMode == "saved" && _result.SavedData != null && !_result.HasSubreports)
                : _result.RealData;
            bool comparable = sameData && _result.CrystalPages.Count > 0 && _result.BoldPages.Count > 0;
            if (!comparable)
            {
                _result.PreviewNote = _result.CrystalMode == "failed" ? "no Crystal preview (" + _result.CrystalProblem + "); the design comparison decides"
                    : !sameData ? "the report's own data is not available here (" + (_result.CrystalMode == "csv" ? "the previews show stand-in rows"
                        : _result.CrystalMode == "saved" && _result.HasSubreports ? "the saved records of its subreports cannot be read" : "its database cannot be reached") +
                      "): the previews are kept as evidence, the design comparison decides"
                    : "no Bold preview";
                Record("   ", "Compare preview", State.Skip, "not compared: " + _result.PreviewNote);
                return;
            }
            // The first page of each: a long report's other pages and its page count are not compared.
            const int pages = 1;
            bool missingPages = _result.BoldPages.Count < pages;
            for (int i = 0; i < pages; i++)
            {
                string diff = Path.Combine(_work, "8-preview-diff-p" + (i + 1) + ".png");
                _result.PreviewDiffs.Add(diff);
                ImageComparison page = ImageComparer.Compare(_result.CrystalPages[i], _result.BoldPages[i], diff, _settings.PreviewRadius, alignStrips: true);
                _result.PreviewScores.Add(page.Score);
                _result.PreviewDrift = Math.Max(_result.PreviewDrift, page.Drift);
            }
            double worst = _result.PreviewScores.Min();
            bool pass = _result.ComparePreview(_settings.PreviewMatch, missingPages);
            Record("   ", "Compare preview", pass ? State.Ok : State.Fail,
                (_result.PreviewScores.Average() * 100).ToString("0.0", CultureInfo.InvariantCulture) + "% alike (lowest page " + (worst * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%, threshold " +
                (_settings.PreviewMatch * 100).ToString("0", CultureInfo.InvariantCulture) + "%, within " + _settings.PreviewRadius + " px" + (_result.PreviewDrift > 0 ? ", row drift up to " + _result.PreviewDrift + " px aligned" : string.Empty) +
                "), first page compared; Bold has " + _result.BoldPageCount + " page(s) in all");
        }

        /// <summary>
        /// An AI attempt's mapping: the extraction XML of phase 1 mapped again into <paramref name="rdl"/> with the
        /// assistant's fixes, by the engine in this process (ConvertXmlWithResults; the .rpt is not read again). The
        /// engine's "AI fix" lines say what it applied of them (as the improved tool read them from RptToRdl.exe).
        /// </summary>
        IReadOnlyList<RdlResult> MapAgain(string rdl, string overrides, out string problem)
        {
            IReadOnlyList<RdlResult> converted = null;
            Exception failure = null;
            string output = ConsoleUi.Captured(() =>
            {
                try
                {
                    var engine = new CrystalReportToSSRSConverterEngine
                    {
                        WriteAiContext = true,
                        DataFolders = DataFolders(),
                        MarkerStyle = _settings.MarkerStyle,
                        EventSink = _sink,
                        AllowUnlicensed = true,
                    };
                    converted = engine.ConvertXmlWithResults(_xml, rdl, overrides);
                    _currentLedger = engine.LastLedger;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            _result.AiApplied = output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("AI fix", StringComparison.Ordinal))
                .Select(l => l.Substring("AI fix".Length).Trim()).ToList();
            problem = failure != null ? failure.GetType().Name + ": " + failure.Message : LastLine(output);
            return converted;
        }

        /// <summary>
        /// With an Anthropic API key, while the conversion is not 100%: the AI assistant gets the whole report (the
        /// Crystal report as extracted, the RDL, the snapshots) with everything still wrong, proposes fixes, and phases
        /// 4-8 run again with them - up to aiAttempts times, and within aiBudgetSeconds, until the report is 100%, the assistant
        /// has nothing new to propose, or aiStall attempts in a row bring no better measured result. Each attempt starts
        /// from the best result so far; an attempt that measures worse has its new fixes rejected, with the reason, so
        /// the next one starts without them. The best attempt is kept - fewest checks failed outright, then the highest
        /// conversion rate, then the highest other shares, and on a tie the earlier one - so a fix that makes things
        /// worse is never delivered. Adopted from RptToRdl Studio.
        /// </summary>
        void AiAttempts()
        {
            if (!_settings.AiOn)
            {
                _result.AiState = "off: static conversion";
                return;
            }
            if (_base == null || _xml == null || (_result.RdlFiles.Count > 0 && _result.Reasons.Count == 0))
            {
                _result.AiState = _result.RdlFiles.Count > 0 && _result.Reasons.Count == 0
                    ? "on; not needed: the static conversion is 100%"
                    : "on; nothing to work on: the .rpt extraction XML could not be produced";
                return;
            }
            if (_result.RdlFiles.Count == 0 && _result.Reasons.Count == 0)
            {
                _result.Reasons.Add("Crystal conversion failed before writing RDL.");
            }
            var session = new AiSession(_settings, _result.Name, _folder, _xml);
            // The budget is wall clock across the whole loop, checked between attempts. An attempt
            // takes minutes, so stopping mid-attempt would throw away a measured result; stopping
            // before starting one always leaves the best so far in hand.
            var aiClock = Stopwatch.StartNew();
            var attempts = new List<JobResult> { _result };
            var attemptLedgers = new List<Model.Ledger> { _currentLedger };
            var attemptWorks = new List<string> { _work };
            var fixes = new List<int> { 0 };
            JobResult best = _result, basis = _result;
            int stall = 0;
            string stopped = null;
            try
            {
                for (int attempt = 1; attempt <= _settings.AiAttempts; attempt++)
                {
                    if (aiClock.Elapsed.TotalSeconds >= _settings.AiBudgetSeconds)
                    {
                        stopped = "the AI time budget (aiBudgetSeconds = " + _settings.AiBudgetSeconds + ") was spent after " +
                                  (attempt - 1) + " attempt(s)";
                        Record("AI", "Attempt " + attempt + ": not started", State.Warn, stopped + "; the best attempt so far is kept");
                        break;
                    }

                    string title = "Attempt " + attempt + " of " + _settings.AiAttempts + ": AI fixes";
                    string work = Path.Combine(_folder, "ai-" + attempt);
                    Running("AI", title);
                    string overrides = session.Propose(basis, _crystal, attempt, work, out string asked);
                    if (overrides == null)
                    {
                        Record("AI", title, State.Warn, asked + "; no new fixes, so no new attempt");
                        stopped = "the assistant had nothing new to propose";
                        break;
                    }
                    _result = _base.Fork();
                    _result.Work = "ai-" + attempt + "/";
                    _work = work;
                    Record("AI", title, State.Ok, asked + "; phases 4-8 run again with " + session.Active + " fix(es) (the extraction is reused: the .rpt is unchanged)");
                    ConvertAndProve(overrides, null, null);
                    session.Review(_result);
                    attempts.Add(_result);
                    attemptLedgers.Add(_currentLedger);
                    attemptWorks.Add(_work);
                    fixes.Add(session.Active);
                    int order = Compare(_result, best);
                    string worse = order < 0 ? Worse(_result, best) : null;
                    if (worse != null)
                    {
                        // The next attempt starts from the best result again, without this attempt's new fixes.
                        session.Reject(attempt, "with it the report measured worse (" + worse + ")");
                    }
                    if (order > 0)
                    {
                        best = _result;
                        stall = 0;
                    }
                    else
                    {
                        stall++;
                    }
                    basis = worse != null ? best : _result;
                    Record("AI", "Attempt " + attempt + ": measured", _result.Reasons.Count == 0 ? State.Ok : State.Warn,
                        "conversion rate " + _result.RateDetail + (_result.Blockers.Count > 0 ? "; failed outright: " + Shorten(_result.Blockers[0], 140) : string.Empty) +
                        (order > 0 ? "; the best so far" : worse != null ? "; worse than the best (" + worse + "): its new fixes are dropped" : "; no better than the best") +
                        "; " + Tokens(session));
                    if (_result.Reasons.Count == 0)
                    {
                        stopped = "100% reached";
                        break;
                    }
                    if (stall >= _settings.AiStall)
                    {
                        stopped = "no better result in " + stall + " attempt(s) in a row";
                        break;
                    }
                }
                stopped = stopped ?? "the attempt limit (aiAttempts = " + _settings.AiAttempts + ") was reached";
            }
            catch (Exception ex)
            {
                // The attempt that stopped is incomplete and is not among the ones to choose from (an attempt is added
                // only once it is measured).
                session.Notes.Add("the AI attempts stopped: " + ex.GetType().Name + ": " + ex.Message);
                stopped = "an error stopped the attempts: " + ex.Message;
            }

            var bestPair = attempts.Select((a, i) => (a, i)).OrderByDescending(p => p.a, Comparer<JobResult>.Create(Compare)).ThenBy(p => p.i).First();
            best = bestPair.a;
            _currentLedger = attemptLedgers[bestPair.i] ?? _currentLedger;
            _work = attemptWorks[bestPair.i] ?? _work;
            List<AttemptRecord> records = attempts.Select((a, i) => new AttemptRecord
            {
                Label = i == 0 ? "static conversion" : "AI attempt " + i,
                Folder = a.Work,
                Mapping = a.MappingRate,
                Expressions = a.ExpressionRate,
                Design = a.DesignRate,
                Rate = a.SuccessRate,
                Blocker = a.Blockers.FirstOrDefault(),
                Fixes = fixes[i],
                Chosen = a == best,
            }).ToList();
            _result = best;
            _result.Attempts = records;
            _result.AiFixes = session.All.ToList();
            _result.AiNotes = session.Notes.ToList();
            _result.AiUsage = Tokens(session) + " (" + _settings.AiModel + ")";
            AttemptRecord chosen = records.First(r => r.Chosen);
            _result.AiState = "on; " + (attempts.Count - 1) + " AI attempt(s), stopped: " + stopped + "; kept: " + chosen.Label;
            Record("AI", "Kept attempt", best.Reasons.Count == 0 ? State.Ok : State.Warn, chosen.Label + ", conversion rate " + best.RateDetail + "; stopped: " + stopped + "; " + _result.AiUsage);
        }

        static string Tokens(AiSession session) =>
            session.InputTokens.ToString("N0", CultureInfo.InvariantCulture) + " input tokens (" + session.CacheRead.ToString("N0", CultureInfo.InvariantCulture) + " read from the cache) and " +
            session.OutputTokens.ToString("N0", CultureInfo.InvariantCulture) + " output tokens so far";

        /// <summary>
        /// Orders two measured conversions: fewer checks failed outright first, then the higher conversion rate (the
        /// lowest share), then the higher sum of the three shares.
        /// </summary>
        internal static int Compare(JobResult a, JobResult b)
        {
            // Producing valid RDL always beats a failed conversion with no RDL output.
            int rdlOrder = (a.RdlFiles.Count > 0).CompareTo(b.RdlFiles.Count > 0);
            if (rdlOrder != 0)
            {
                return rdlOrder;
            }
            int order = b.Blockers.Count.CompareTo(a.Blockers.Count);
            if (order == 0)
            {
                order = Math.Round(a.SuccessRate, 6).CompareTo(Math.Round(b.SuccessRate, 6));
            }
            if (order == 0)
            {
                order = Math.Round(a.MappingRate + a.ExpressionRate + a.DesignRate, 6).CompareTo(Math.Round(b.MappingRate + b.ExpressionRate + b.DesignRate, 6));
            }
            return order;
        }

        /// <summary>How a conversion measured worse than the best one, in a few words.</summary>
        static string Worse(JobResult attempt, JobResult best)
        {
            List<string> added = attempt.Blockers.Where(b => !best.Blockers.Any(o => Similar(o, b))).ToList();
            return added.Count > 0 ? "new problem: " + Shorten(added[0], 160)
                : attempt.Blockers.Count > best.Blockers.Count ? attempt.Blockers.Count + " checks failed outright instead of " + best.Blockers.Count
                : "conversion rate " + JobResult.Percent(attempt.SuccessRate) + " instead of " + JobResult.Percent(best.SuccessRate);
        }

        static bool Similar(string a, string b) => Regex.Replace(a, @"\d+", "#").Split(':')[0] == Regex.Replace(b, @"\d+", "#").Split(':')[0];

        /// <summary>
        /// The verdict (<see cref="JobResult.Decide"/>); converted and accepted RDL files go to the output folder itself,
        /// the others to its needs-review\ (the .rpt's subfolder kept). A report with subreports gets a folder of its own
        /// there, as subreport names repeat across reports. The output folder gets nothing else.
        /// </summary>
        void Decide()
        {
            _result.Decide(_settings.AcceptRate, _settings.DesignTarget);
            if (_result.RdlFiles.Count == 0)
            {
                return;
            }
            string name = _result.Name;
            string delivered = Path.Combine(_output, _relative), review = Path.Combine(_output, "needs-review", _relative);
            // An earlier run's RDL of this report (in either place): only its own file and folder of RDL files.
            foreach (string place in new[] { delivered, review })
            {
                string file = Path.Combine(place, name + ".rdl"), folder = Path.Combine(place, name);
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
                if (Directory.Exists(folder) && Directory.GetFiles(folder, "*", SearchOption.AllDirectories).All(f => f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)))
                {
                    Directory.Delete(folder, true);
                }
            }
            string target = _result.Converted || _result.Accepted ? delivered : review;
            if (_result.RdlFiles.Count > 1)
            {
                target = Path.Combine(target, name);
            }
            Directory.CreateDirectory(target);
            var copies = new List<string>();
            foreach (string rdl in _result.RdlFiles.Where(File.Exists))
            {
                string copy = Path.Combine(target, Path.GetFileName(rdl));
                File.Copy(rdl, copy, true);
                copies.Add(copy);
            }
            // The parent finds its children by full path: the copies point at each other where they are delivered (only
            // this report's files: other reports' RDLs share the output folder).
            copies.ForEach(copy => SubreportPaths.Relink(copy, target));
            _result.DeliveredTo = target;
            _result.DeliveredFiles = copies;
        }

        /// <summary>A reason the success rate does not measure: the report needs review whatever its rate.</summary>
        void Block(string reason)
        {
            string safe = CrystalSecretRedactor.RedactSecrets(reason);
            _result.Reasons.Add(safe);
            _result.Blockers.Add(safe);
        }

        void Record(string number, string title, State state, string detail)
        {
            string safeDetail = CrystalSecretRedactor.RedactSecrets(detail);
            long elapsedMs = _clock.ElapsedMilliseconds;
            long durationMs = elapsedMs - _lastPhaseMs;
            _lastPhaseMs = elapsedMs;
            _result.Phases.Add(new PhaseRecord
            {
                Number = number.Trim(),
                Title = title,
                State = state,
                Detail = safeDetail,
                ElapsedMs = elapsedMs,
                DurationMs = durationMs,
            });
            Phase(number, title, state, safeDetail);
            if (_sink != null)
            {
                string phaseLabel = string.IsNullOrWhiteSpace(number) ? title : (number.Trim() + " " + title);
                _sink.OnPhase(phaseLabel, safeDetail);
                _sink.OnProgress(phaseLabel, PhasePercent(number, title), safeDetail);
            }
        }

        static int PhasePercent(string number, string title)
        {
            switch (number.Trim())
            {
                case "1.": return 15;
                case "2.": return 25;
                case "3.": return 35;
                case "4.": return 50;
                case "5.": return 65;
                case "6.": return 75;
                case "7.": return 85;
                case "8.": return 95;
                default:
                    if (title != null && title.IndexOf("Bold preview", StringComparison.OrdinalIgnoreCase) >= 0) return 90;
                    if (title != null && title.IndexOf("Compare preview", StringComparison.OrdinalIgnoreCase) >= 0) return 97;
                    if (title != null && title.IndexOf("Attempt", StringComparison.OrdinalIgnoreCase) >= 0) return 98;
                    if (title != null && title.IndexOf("Kept", StringComparison.OrdinalIgnoreCase) >= 0) return 99;
                    return 50;
            }
        }

        void EmitWorkerEvents()
        {
            if (_sink == null)
            {
                return;
            }

            if (_currentLedger != null)
            {
                foreach (LedgerEntry entry in _currentLedger.Entries)
                {
                    string path = string.IsNullOrEmpty(entry.Name)
                        ? entry.Report + "/" + entry.Element + "/" + entry.Property
                        : entry.Report + "/" + entry.Element + "[" + entry.Name + "]/" + entry.Property;
                    string construct = string.IsNullOrEmpty(entry.Element)
                        ? entry.Property
                        : entry.Element + "/" + entry.Property;
                    string detail = CrystalSecretRedactor.RedactSecrets(entry.Note);
                    string excerpt = CrystalSecretRedactor.RedactSecrets(entry.CrystalValue);
                    if (excerpt.Length > 240)
                    {
                        excerpt = excerpt.Substring(0, 240) + "...";
                    }
                    string articleUrl = (entry.Status == Model.MapStatus.NoEquivalent || entry.Status == Model.MapStatus.Unmapped)
                        ? ResolveArticleUrl(entry)
                        : null;
                    _sink.OnFinding(path, construct, entry.Status, detail, articleUrl, excerpt);
                }
            }

            string workFolder = _work ?? _folder;
            string name = _result.Name;
            EmitArtifactFile("CrystalDesignPng", _result.CrystalDesign);
            EmitArtifactFile("CrystalPreviewPdf", Path.Combine(_folder, "2-crystal-preview.pdf"));
            foreach (string png in _result.CrystalPages ?? Enumerable.Empty<string>())
            {
                EmitArtifactFile("CrystalPreviewPng", png);
            }
            EmitArtifactFile("ExtractionXml", _xml);
            EmitArtifactFile("BoldDesignerPng", _result.DesignerPng);
            EmitArtifactFile("BoldViewerPng", _result.Designer?.ViewerPng);
            EmitArtifactFile("BoldPreviewPdf", Path.Combine(workFolder, "7-bold-preview.pdf"));
            foreach (string png in _result.BoldPages ?? Enumerable.Empty<string>())
            {
                EmitArtifactFile("BoldPreviewPng", png);
            }
            EmitArtifactFile("RdlDesignPng", _result.RdlDesign);
            EmitArtifactFile("DesignDiffPng", _result.DesignDiff);
            foreach (string png in _result.PreviewDiffs ?? Enumerable.Empty<string>())
            {
                EmitArtifactFile("PreviewDiffPng", png);
            }
            EmitArtifactFile("DesignCrystalItemsPng", Path.Combine(workFolder, "8-design-crystal-items.png"));
            EmitArtifactFile("DesignRdlItemsPng", Path.Combine(workFolder, "8-design-rdl-items.png"));
            EmitArtifactFile("ExpressionsCsv", Path.Combine(workFolder, "5-expressions.csv"));
            EmitArtifactFile("DesignChecksCsv", Path.Combine(workFolder, "8-design-checks.csv"));
            EmitArtifactFile("MappingCsv", Path.Combine(workFolder, "4-rdl", name + ".mapping.csv"));
            EmitArtifactFile("MappingSummaryTxt", Path.Combine(workFolder, "4-rdl", name + ".mapping-summary.txt"));
            EmitArtifactFile("TimingsCsv", Path.Combine(_folder, "9-timings.csv"));
            EmitArtifactFile("ReportHtml", Path.Combine(_folder, "report.html"));
            EmitArtifactFile("AiAssessmentJson", Path.Combine(_folder, "ai-assessment.response.json"));
            EmitArtifactFile("AiAssessmentJson", Path.Combine(workFolder, "ai-assessment.response.json"));
        }

        void EmitArtifactFile(string kind, string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
            {
                return;
            }
            try
            {
                var info = new FileInfo(fullPath);
                _sink.OnArtifact(kind, MakeRelativePath(_workRoot, fullPath), info.Length);
            }
            catch (Exception)
            {
                // Skip unreadable artifact metadata without failing the run.
            }
        }

        internal static string MakeRelativePath(string rootDir, string filePath)
        {
            if (string.IsNullOrEmpty(rootDir))
            {
                return Path.GetFileName(filePath);
            }
            string normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string normalizedFile = Path.GetFullPath(filePath);
            if (normalizedFile.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFile.Substring(normalizedRoot.Length).Replace('\\', '/');
            }
            return Path.GetFileName(normalizedFile);
        }

        static string ResolveArticleUrl(LedgerEntry entry)
        {
            string element = entry.Element ?? string.Empty;
            string prop = entry.Property ?? string.Empty;
            string note = entry.Note ?? string.Empty;
            if (element.Equals("Subreport", StringComparison.OrdinalIgnoreCase) || element.Equals("SubreportLink", StringComparison.OrdinalIgnoreCase))
            {
                return "https://support.boldreports.com/kb/subreports";
            }
            if (prop.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0 || note.IndexOf("map", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "https://support.boldreports.com/kb/maps";
            }
            if (element.Equals("FormulaField", StringComparison.OrdinalIgnoreCase)
                || element.Equals("SQLExpressionField", StringComparison.OrdinalIgnoreCase)
                || element.Equals("RunningTotalField", StringComparison.OrdinalIgnoreCase)
                || element.Equals("CustomFunction", StringComparison.OrdinalIgnoreCase)
                || prop.IndexOf("Formula", StringComparison.OrdinalIgnoreCase) >= 0
                || prop.Equals("DataSource", StringComparison.OrdinalIgnoreCase))
            {
                return "https://support.boldreports.com/kb/crystal-reports-formulas";
            }
            return "https://support.boldreports.com/kb/unsupported-types";
        }

        static void WriteExpressions(string path, ExpressionReport report)
        {
            var lines = new List<string> { "File,Item,Element,Status,Expression,Note" };
            lines.AddRange(report.Entries.Select(e => string.Join(",", new[] { e.File, e.Item, e.Element, e.Status, e.Expression, e.Note }.Select(Csv.Field))));
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
        }

        static void WriteChecks(string path, DesignComparison comparison)
        {
            var lines = new List<string> { "Section,Object,Attribute,Crystal,RDL,Result,Note" };
            lines.AddRange(comparison.Checks.Select(c => string.Join(",", new[] { c.Band, c.Item, c.Attribute, c.Crystal, c.Rdl, c.Ok ? "match" : c.Documented ? "documented approximation" : "DIFFERENT", c.Note }.Select(Csv.Field))));
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
        }

        /// <summary>
        /// Where the engine looks for a data file (Excel workbook, Access database, XML document) that is not at the path
        /// the report stores: the original .rpt's folder (the engine reads a copy), then the data folders of the settings.
        /// </summary>
        List<string> DataFolders() => new[] { Path.GetDirectoryName(Path.GetFullPath(_rpt)) }.Concat(_settings.DataFolders).ToList();

        /// <summary>
        /// The tools read a copy of the .rpt (0-source\), taken with shared access: a report open in Crystal Reports'
        /// designer is locked against ordinary reads, and the original is never touched.
        /// </summary>
        string SourceCopy()
        {
            string copy = Path.Combine(_folder, "0-source", Path.GetFileName(_rpt));
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            using (var input = new FileStream(_rpt, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (FileStream output = File.Create(copy))
            {
                input.CopyTo(output);
            }
            return copy;
        }

        /// <summary>The error a tool printed: its exception message when it threw, else its last line.</summary>
        static string ErrorLine(string output)
        {
            List<string> lines = (output ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            string exception = lines.FirstOrDefault(l => Regex.IsMatch(l, @"^(Unhandled Exception: )?([\w.]+\.)?\w+(Exception|Error): "));
            return exception == null ? lines.LastOrDefault() ?? "(no output)" : Regex.Replace(exception, @"^(Unhandled Exception: )?([\w.]+\.)?(\w+(Exception|Error)): ", "$3: ");
        }

        static string LastLine(string output) => (output ?? string.Empty).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "(no output)";

        static string Shorten(string text, int length) => text == null || text.Length <= length ? text : text.Substring(0, length) + "...";
    }
}
