using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Extraction;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>One RDL file written for a report or subreport.</summary>
    public sealed class RdlResult
    {
        public string Source { get; set; }
        public string Report { get; set; }
        public string RdlPath { get; set; }
        public RdlCheckResult Checks { get; set; }
        public Dictionary<MapStatus, int> Counts { get; set; }
        public List<FormulaFailure> FormulaFailures { get; set; }
    }

    /// <summary>.rpt → extraction XML → RDL (+ mapping report), per file.</summary>
    internal sealed class Pipeline
    {
        readonly string _output;
        readonly string _boldAssembly;
        CrystalRuntime _runtime;
        string _runtimeError;
        ReportExtractor _extractor;

        /// <summary>The folder the subreports' RDL files are (or will be) in; null: the folder they are written to.</summary>
        public string SubreportFolder { get; set; }

        /// <summary>
        /// Where a data file (Excel workbook, Access database, XML document) that is not at the path the report stores is
        /// looked for, in order; null: nowhere. <see cref="ConvertRpt"/> looks in the .rpt's own folder first.
        /// </summary>
        public IReadOnlyList<string> DataFolders { get; set; }

        /// <summary>Fixes proposed by RptToRdl Studio's AI assistant (--ai-overrides), or null.</summary>
        public AiOverrides Overrides { get; set; }

        /// <summary>Writes &lt;name&gt;.ai-context.json: what the AI assistant needs to translate formulas (--ai-context).</summary>
        public bool WriteAiContext { get; set; }

        /// <summary>Controls how untranslated formula placeholders appear in RDL: "None" | "Annotation" | "Visible".</summary>
        public string MarkerStyle { get; set; } = "None";

        /// <summary>Optional sink for worker protocol events.</summary>
        public IConversionEventSink EventSink { get; set; }

        internal Ledger LastLedger { get; private set; }

        public Pipeline(string output, string boldAssembly)
        {
            _output = output;
            _boldAssembly = boldAssembly;
        }

        static string NormalizeMarkerStyle(string value)
        {
            if (string.Equals(value, "Visible", StringComparison.OrdinalIgnoreCase)) return "Visible";
            if (string.Equals(value, "Annotation", StringComparison.OrdinalIgnoreCase)) return "Annotation";
            return "None";
        }

        public List<RdlResult> Results { get; } = new List<RdlResult>();

        /// <summary>
        /// Extracts a .rpt with the Crystal runtime, then maps its XML. <paramref name="reportName"/> names the output
        /// files (&lt;reportName&gt;.rdl, ...); null: the .rpt's name.
        /// </summary>
        public void ConvertRpt(string rptPath, string relativeDirectory, string reportName = null)
        {
            if (_extractor == null)
            {
                _runtime = CrystalRuntime.TryLoad(null, out _runtimeError);
                if (_runtime == null)
                {
                    throw new InvalidOperationException(_runtimeError);
                }
                _runtime.LoadAllAssemblies();
                Console.WriteLine($"Crystal Reports runtime {_runtime.Version}: {_runtime.Assemblies.Count} assemblies loaded");
                _extractor = new ReportExtractor(_runtime, new ExtractorOptions { OutputDirectory = Path.Combine(_output, "extraction") });
            }

            Console.WriteLine();
            Console.WriteLine("Extract  " + rptPath);
            _extractor.Extract(rptPath, _runtimeError, relativeDirectory);
            string xml = Path.Combine(_output, "extraction", relativeDirectory, Path.GetFileNameWithoutExtension(rptPath) + ".report.xml");
            if (!File.Exists(xml))
            {
                Console.WriteLine("  ! no extraction XML was written");
                return;
            }
            IReadOnlyList<string> folders = DataFolders;
            DataFolders = new[] { Path.GetDirectoryName(Path.GetFullPath(rptPath)) }.Concat(folders ?? Enumerable.Empty<string>()).ToList();
            try
            {
                ConvertXml(xml, Path.Combine(_output, relativeDirectory), reportName);
            }
            finally
            {
                DataFolders = folders;
            }
        }

        /// <summary>
        /// Maps an extraction XML (&lt;name&gt;.report.xml) to RDL files in <paramref name="outputDirectory"/>.
        /// <paramref name="reportName"/> names the output files; null: the XML's &lt;name&gt;.
        /// </summary>
        public void ConvertXml(string xmlPath, string outputDirectory, string reportName = null)
        {
            Directory.CreateDirectory(outputDirectory);
            string baseName = Path.GetFileName(xmlPath);
            baseName = reportName ?? (baseName.EndsWith(".report.xml", StringComparison.OrdinalIgnoreCase) ? baseName.Substring(0, baseName.Length - ".report.xml".Length) : Path.GetFileNameWithoutExtension(baseName));
            Console.WriteLine("Map      " + xmlPath);

            // Whitespace is kept: a value can be only spaces (a date-time separator of two spaces, a thousands symbol).
            // The indentation between elements is removed again.
            XDocument extraction = SafeCrystalXml.LoadFile(xmlPath, LoadOptions.PreserveWhitespace);
            foreach (XText indentation in extraction.DescendantNodes().OfType<XText>().Where(t => t.Parent != null && t.Parent.HasElements && string.IsNullOrWhiteSpace(t.Value)).ToList())
            {
                indentation.Remove();
            }
            XElement root = extraction.Root;
            XElement main = root.Element("MainReport");
            if (main == null)
            {
                Console.WriteLine("  ! the XML has no MainReport");
                return;
            }
            var ledger = new Ledger();
            LastLedger = ledger;
            ledger.Register(main, "(main)");
            List<XElement> subreports = root.Elements("Subreport").ToList();
            foreach (XElement sub in subreports)
            {
                ledger.Register(sub, (string)sub.Attribute("name"));
            }
            var images = new ImageCatalog(root, Path.GetDirectoryName(xmlPath), ledger);

            string rdlBase = baseName;
            string markerStyle = NormalizeMarkerStyle(MarkerStyle);
            var subreportNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rdlBase };
            foreach (XElement sub in subreports)
            {
                string name = (string)sub.Attribute("name");
                // The .rpt an imported subreport came from (RAS SubreportObject.SubreportLocation), on the main report's object.
                string location = main.Descendants("ReportItem").Where(i => Value(i, "SubreportName") == name).Select(i => Value(i, "SubreportLocation"))
                    .FirstOrDefault(l => !string.IsNullOrEmpty(l));
                subreportNames[name] = RdlNames.Unique(SubreportFileName(name, location), usedFileNames);
            }
            // A subreport is found by the full path of its RDL file: the Bold Reports designer and viewer do not search
            // the parent's folder for a bare name. The folder is where the converter writes the files unless
            // --subreport-folder names the place the child reports will be kept (it can differ from the parent's).
            string subreportFolder = Path.GetFullPath(SubreportFolder ?? outputDirectory);
            string SubreportName(string name) =>
                Path.Combine(subreportFolder, (name != null && subreportNames.TryGetValue(name, out string file) ? file : SubreportFileName(name, null)) + ".rdl");

            var mainNode = new CNode(main, ledger);
            CNode information = mainNode.Obj("ReportInformation");
            var print = mainNode.Obj("PrintOptions");

            var documents = new List<(string report, string file, XDocument rdl, FormulaService formulas)>();
            var mainContext = new MapContext
            {
                Ledger = ledger,
                Report = mainNode,
                ReportName = "(main)",
                Information = information,
                Images = images,
                SubreportReportName = SubreportName,
                Overrides = Overrides,
                DataFolders = DataFolders,
                MarkerStyle = markerStyle,
            };
            documents.Add(("(main)", rdlBase, new ReportMapper(mainContext).Map(print), mainContext.Formulas));

            foreach (XElement sub in subreports)
            {
                string name = (string)sub.Attribute("name");
                var context = new MapContext
                {
                    Ledger = ledger,
                    Report = new CNode(sub, ledger),
                    ReportName = name,
                    IsSubreport = true,
                    Information = information,
                    Images = images,
                    SubreportReportName = SubreportName,
                    Overrides = Overrides,
                    DataFolders = DataFolders,
                    MarkerStyle = markerStyle,
                };
                documents.Add((name, subreportNames[name], new ReportMapper(context).Map(print), context.Formulas));
            }

            SubreportFrames.Fit(documents.Select(d => (d.file, d.rdl)).ToList());
            foreach ((string report, string file, XDocument rdl, FormulaService formulas) in documents)
            {
                DesignerShape.Apply(rdl.Root);
                BoldExpressions.Apply(rdl.Root);
                Overrides?.ApplyTo(rdl.Root, report);
                XDocument checkedRdl = RdlChecks.Check(rdl, _boldAssembly, out RdlCheckResult checks);
                if (Overrides != null && Overrides.HasEdits(report))
                {
                    // The assistant's text edits are made on the RDL as it is written (the text it was shown), and the
                    // edited RDL goes through the same checks.
                    string edited = Overrides.ApplyEdits(Encoding.UTF8.GetString(RdlChecks.Bytes(checkedRdl)), report);
                    if (edited != null)
                    {
                        checkedRdl = RdlChecks.Check(SafeCrystalXml.Parse(edited, LoadOptions.PreserveWhitespace), _boldAssembly, out checks);
                    }
                }
                Overrides?.NoteProperties(ledger, report);
                string path = Path.Combine(outputDirectory, file + ".rdl");
                File.WriteAllBytes(path, RdlChecks.Bytes(checkedRdl));
                var result = new RdlResult
                {
                    Source = baseName,
                    Report = report,
                    RdlPath = path,
                    Checks = checks,
                    Counts = ledger.Counts(report),
                    FormulaFailures = formulas.Failures,
                };
                Results.Add(result);
                Print(result);
            }

            if (Overrides != null)
            {
                Overrides.Note(ledger);
                foreach (string line in Overrides.Log)
                {
                    Console.WriteLine("  AI fix   " + line);
                }
            }

            if (WriteAiContext)
            {
                var context = documents.ToDictionary(d => d.report, d =>
                {
                    Dictionary<string, object> described = d.formulas.Context.Describe(d.formulas.DataSetName);
                    described["rdl"] = d.file + ".rdl";
                    return (object)described;
                });
                File.WriteAllText(Path.Combine(outputDirectory, baseName + ".ai-context.json"),
                    new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(context), new UTF8Encoding(false));
            }

            // Values outside any report (embedded objects) are counted with the main report's file.
            ledger.WriteCsv(Path.Combine(outputDirectory, baseName + ".mapping.csv"));
            // Reports with the same name in different folders are told apart by their output folder.
            WriteSummary(Path.Combine(outputDirectory, baseName + ".mapping-summary.txt"), baseName, ledger,
                Results.Where(r => r.Source == baseName && string.Equals(Path.GetDirectoryName(r.RdlPath), Path.GetFullPath(outputDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList());
        }

        static string Value(XElement item, string key) => item.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == key)?.Value;

        static readonly Regex DeviceName = new Regex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The name of a subreport's RDL file (without ".rdl"): the base name of the .rpt it was imported from when that
        /// file is there, else the subreport's own name without a trailing ".rpt". Characters Windows does not allow in a
        /// file name become '_'.
        /// </summary>
        internal static string SubreportFileName(string name, string importedFrom)
        {
            string file = !string.IsNullOrWhiteSpace(importedFrom) && File.Exists(importedFrom) ? Path.GetFileNameWithoutExtension(importedFrom) : (name ?? string.Empty).TrimEnd();
            if (file.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
            {
                file = file.Substring(0, file.Length - ".rpt".Length);
            }
            char[] invalid = Path.GetInvalidFileNameChars();
            file = new string(file.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
            return file.Length == 0 ? "Subreport" : DeviceName.IsMatch(file) ? "_" + file : file;
        }

        static void Print(RdlResult r)
        {
            int total = r.Counts.Values.Sum();
            int done = r.Counts[MapStatus.Mapped] + r.Counts[MapStatus.Approximated] + r.Counts[MapStatus.NotApplicable];
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  {0,-48} props {1,5}  mapped {2,5}  approx {3,4}  n/a {4,5}  no-equiv {5,4}  unmapped {6,4}  | expr {7,4} fail {8,2} | code {9} | bold {10}",
                Path.GetFileName(r.RdlPath), total, r.Counts[MapStatus.Mapped], r.Counts[MapStatus.Approximated], r.Counts[MapStatus.NotApplicable],
                r.Counts[MapStatus.NoEquivalent], r.Counts[MapStatus.Unmapped], r.Checks.Expressions, r.Checks.ExpressionFailures.Count,
                r.Checks.CodeError == null ? "ok" : "FAIL",
                !r.Checks.BoldChecked ? "skipped" : r.Checks.BoldError != null ? "FAIL" : r.Checks.BoldUnknown.Count == 0 ? "ok" : r.Checks.BoldUnknown.Count + " unknown"));
        }

        static void WriteSummary(string path, string source, Ledger ledger, List<RdlResult> results)
        {
            var text = new StringBuilder();
            text.AppendLine("Mapping summary for " + source);
            text.AppendLine(new string('=', 60));
            foreach (RdlResult r in results)
            {
                text.AppendLine();
                text.AppendLine(Path.GetFileName(r.RdlPath) + "  (" + r.Report + ")");
                foreach (KeyValuePair<MapStatus, int> c in r.Counts)
                {
                    text.AppendLine("  " + c.Key.ToString().PadRight(14) + c.Value);
                }
                text.AppendLine("  Expressions compiled: " + r.Checks.Expressions + ", failed (repaired): " + r.Checks.ExpressionFailures.Count);
                foreach (RdlExpressionFailure f in r.Checks.ExpressionFailures)
                {
                    text.AppendLine("    ! " + f.Location + ": " + f.Error + " -> " + f.Repair + "   " + f.Expression);
                }
                text.AppendLine("  Report code: " + (r.Checks.CodeError ?? "ok"));
                if (r.Checks.DuplicateNames.Count > 0)
                {
                    text.AppendLine("  Duplicate names: " + string.Join(", ", r.Checks.DuplicateNames));
                }
                text.AppendLine("  Bold Reports load check: " + (!r.Checks.BoldChecked ? "skipped (" + r.Checks.BoldError + ")" : r.Checks.BoldError ?? (r.Checks.BoldUnknown.Count == 0 ? "ok" : "unknown: " + string.Join("; ", r.Checks.BoldUnknown))));
                foreach (FormulaFailure f in r.FormulaFailures)
                {
                    text.AppendLine("  Formula not translated (" + f.Where + "): " + f.Reason);
                }
            }
            text.AppendLine();
            foreach (MapStatus status in new[] { MapStatus.Unmapped, MapStatus.NoEquivalent, MapStatus.Approximated })
            {
                List<LedgerEntry> entries = ledger.Entries.Where(e => e.Status == status).ToList();
                text.AppendLine(status + " (" + entries.Count + ")");
                foreach (var g in entries.GroupBy(e => e.Element + " " + e.Property + " — " + e.Note).OrderByDescending(g => g.Count()))
                {
                    text.AppendLine("  " + g.Count().ToString(CultureInfo.InvariantCulture).PadLeft(4) + "  " + g.Key);
                }
                text.AppendLine();
            }
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        }

        public void WriteRunSummary()
        {
            if (Results.Count == 0)
            {
                return;
            }
            var csv = new StringBuilder("Source,Report,Rdl,Properties,Mapped,Approximated,NotApplicable,NoEquivalent,Unmapped,Expressions,ExpressionFailures,CodeOk,BoldCheck\r\n");
            foreach (RdlResult r in Results)
            {
                string Quoted(string text) => "\"" + (text ?? string.Empty).Replace("\"", "\"\"") + "\"";
                csv.AppendLine(string.Join(",", Quoted(r.Source), Quoted(r.Report), Quoted(Path.GetFileName(r.RdlPath)), r.Counts.Values.Sum(),
                    r.Counts[MapStatus.Mapped], r.Counts[MapStatus.Approximated], r.Counts[MapStatus.NotApplicable], r.Counts[MapStatus.NoEquivalent], r.Counts[MapStatus.Unmapped],
                    r.Checks.Expressions, r.Checks.ExpressionFailures.Count, r.Checks.CodeError == null ? "yes" : "no",
                    !r.Checks.BoldChecked ? "skipped" : r.Checks.BoldError != null ? "fail" : r.Checks.BoldUnknown.Count == 0 ? "ok" : r.Checks.BoldUnknown.Count + " unknown"));
            }
            File.WriteAllText(Path.Combine(_output, "run-summary.csv"), csv.ToString(), new UTF8Encoding(true));

            int total = Results.Sum(r => r.Counts.Values.Sum());
            int mapped = Results.Sum(r => r.Counts[MapStatus.Mapped]);
            int approx = Results.Sum(r => r.Counts[MapStatus.Approximated]);
            int na = Results.Sum(r => r.Counts[MapStatus.NotApplicable]);
            int none = Results.Sum(r => r.Counts[MapStatus.NoEquivalent]);
            int unmapped = Results.Sum(r => r.Counts[MapStatus.Unmapped]);
            Console.WriteLine();
            Console.WriteLine($"RDL files: {Results.Count}   extracted properties: {total}");
            Console.WriteLine($"  mapped {mapped}, approximated {approx}, not applicable {na}, no RDL equivalent {none}, unmapped {unmapped}");
            Console.WriteLine($"  expressions: {Results.Sum(r => r.Checks.Expressions)} compiled, {Results.Sum(r => r.Checks.ExpressionFailures.Count)} repaired");
            Console.WriteLine("Output: " + _output);
        }
    }
}
