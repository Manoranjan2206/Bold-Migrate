using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Snapshots;

namespace BoldReports.Convertor.CrystalReportToSSRS.Expressions
{
    internal sealed class ExpressionEntry
    {
        public string File;
        public string Item;
        public string Element;
        public string Expression;

        /// <summary>valid, repaired or failed.</summary>
        public string Status = "valid";
        public string Note;
        internal XElement Node;
    }

    internal sealed class ExpressionReport
    {
        public List<ExpressionEntry> Entries = new List<ExpressionEntry>();
        public int Loops;
        public int Repaired => Entries.Count(e => e.Status == "repaired");
        public int Failed => Entries.Count(e => e.Status == "failed");
        public List<string> RemainingErrors = new List<string>();
        public List<string> DataDependentErrors = new List<string>();
        public List<string> Log = new List<string>();
        public bool Pass => Failed == 0 && RemainingErrors.Count == 0;
    }

    /// <summary>
    /// Checks every expression of a converted report with Bold Reports' engine and repairs the ones it rejects:
    /// <list type="number">
    /// <item>The report (with its subreports) is rendered with sample data.</item>
    /// <item>Errors that go away with numeric sample text are about the sample data (a formula reading a number out of
    /// text), not about an expression.</item>
    /// <item>For every other error, the expressions of the item it names (or all) are bisected: half of them are
    /// replaced by neutral values and the report rendered again, until one expression is left that brings the error
    /// back.</item>
    /// <item>That expression moves into the report code (<see cref="ExpressionCode"/>) and the report is rendered again.</item>
    /// </list>
    /// This repeats until the render is clean or the loop limit is reached.
    /// </summary>
    internal sealed class ExpressionValidator
    {
        readonly Settings _settings;
        readonly string _work;
        readonly List<(string path, XDocument doc)> _documents = new List<(string, XDocument)>();
        string _mainPath;

        /// <summary>
        /// Renders already made, by what was kept, which error was looked for and which data was used.
        /// Each one of these is a cold WPF start of BoldRender.exe, and the bisection asks the same
        /// question twice by construction: the last halving and the final single-expression check are
        /// the same render. With a hundred candidates that was dozens of starts per report.
        /// </summary>
        readonly Dictionary<string, bool> _renders = new Dictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>Renders spent on bisection, against <see cref="Settings.ExpressionBisectBudget"/>.</summary>
        int _bisectRenders;

        /// <summary>Set once the budget runs out, so the caller can say so rather than claim a clean report.</summary>
        public bool BudgetExhausted { get; private set; }

        // The data the bisection renders with: sample rows for the check, the report's own data to locate a preview error.
        string _data = "sample", _extra;

        public ExpressionValidator(Settings settings, string work)
        {
            _settings = settings;
            _work = work;
        }

        public ExpressionReport Validate(string mainRdl, IEnumerable<string> subreportRdls)
        {
            var report = new ExpressionReport();
            report.Entries.AddRange(Load(mainRdl, subreportRdls));

            RenderResult render = Render("check", "sample");
            if (!render.Ok && render.Errors.Count > 0)
            {
                RenderResult digits = Render("check-digits", "digits");
                if (digits.Ok)
                {
                    report.DataDependentErrors.AddRange(render.Errors);
                    report.Log.Add("errors with text sample data only (numbers read out of text): " + render.Errors.Count + "; none with numeric sample text");
                    return report;
                }
            }

            int functions = 0;
            while (!render.Ok && render.Errors.Count > 0 && report.Loops < _settings.ExpressionLoops)
            {
                report.Loops++;
                string error = render.Errors[0];
                string signature = Signature(error);
                List<ExpressionEntry> candidates = Candidates(report.Entries.Where(e => e.Status != "repaired").ToList(), error);
                report.Log.Add("loop " + report.Loops + ": " + Shorten(error) + " -> " + candidates.Count + " candidate expressions");
                ExpressionEntry culprit = Bisect(candidates, signature);
                if (culprit == null)
                {
                    report.Log.Add(BudgetExhausted
                        ? "  stopped: the bisection budget of " + _settings.ExpressionBisectBudget +
                          " render(s) ran out before the expression was found (Conversion.ExpressionBisectBudget)"
                        : "  the error does not come from one expression");
                    break;
                }
                string name = "Expr_Repair" + (++functions);
                if (!ExpressionCode.TryConvert(culprit.Expression, name, out string call, out string function))
                {
                    culprit.Status = "failed";
                    culprit.Note = Shorten(error);
                    break;
                }
                AddCode(culprit.Node.Document, function);
                culprit.Node.Value = call;
                Save();
                RenderResult after = Render("check-" + report.Loops, "sample");
                if (after.Errors.Any(e => Signature(e) == signature))
                {
                    culprit.Node.Value = culprit.Expression;
                    RemoveCode(culprit.Node.Document, name);
                    Save();
                    culprit.Status = "failed";
                    culprit.Note = Shorten(error);
                    report.Log.Add("  " + culprit.Item + "/" + culprit.Element + ": still failing as report code");
                    render = after;
                    break;
                }
                culprit.Status = "repaired";
                culprit.Note = "moved into report code (" + name + "): " + Shorten(error);
                culprit.Expression = call;
                report.Log.Add("  repaired " + culprit.Item + "/" + culprit.Element);
                render = after;
            }
            if (!render.Ok)
            {
                report.RemainingErrors.AddRange(render.Errors);
            }
            return report;
        }

        /// <summary>
        /// Locates the expression behind an error that a render with the report's own data showed (the Bold preview,
        /// with the saved records, CSV or live data) when the check with sample rows passed: a value the sample rows do
        /// not have - a null, a date, a long text - makes an expression or the report code it calls fail. The same
        /// bisection runs with that data. Returns the expression, marked failed with the error, or null when the error
        /// does not come from one expression.
        /// </summary>
        public ExpressionEntry Locate(string mainRdl, IEnumerable<string> subreportRdls, string data, string extra, string error)
        {
            _data = data;
            _extra = extra;
            List<ExpressionEntry> entries = Load(mainRdl, subreportRdls);
            ExpressionEntry culprit = Bisect(Candidates(entries, error), Signature(error));
            if (culprit != null)
            {
                culprit.Status = "failed";
                culprit.Note = "fails with the report's data (" + data + "), not with sample rows: " + Shorten(error);
            }
            return culprit;
        }

        /// <summary>The report and its subreports, and every expression in them.</summary>
        List<ExpressionEntry> Load(string mainRdl, IEnumerable<string> subreportRdls)
        {
            _mainPath = mainRdl;
            var entries = new List<ExpressionEntry>();
            foreach (string path in new[] { mainRdl }.Concat(subreportRdls))
            {
                XDocument doc = SafeCrystalXml.LoadFile(path);
                _documents.Add((path, doc));
                XNamespace ns = doc.Root.Name.Namespace;
                foreach (XElement e in doc.Root.Descendants().Where(e => e.Name.Namespace == ns && e.Name.LocalName != "Code" && !e.HasElements && e.Value.StartsWith("=", StringComparison.Ordinal)))
                {
                    entries.Add(new ExpressionEntry
                    {
                        File = Path.GetFileName(path),
                        Item = e.Ancestors().Select(a => (string)a.Attribute("Name")).FirstOrDefault(n => n != null) ?? "(report)",
                        Element = e.Name.LocalName,
                        Expression = e.Value,
                        Node = e,
                    });
                }
            }
            return entries;
        }

        RenderResult Render(string name, string data)
        {
            string folder = Path.Combine(_work, "expression-check");
            Directory.CreateDirectory(folder);
            return BoldRenderer.Render(_settings, _mainPath, Path.Combine(folder, name + ".pdf"), data, Path.Combine(folder, "work"));
        }

        /// <summary>The expressions of the item the error names, or of the dataset it names, or all.</summary>
        static List<ExpressionEntry> Candidates(List<ExpressionEntry> entries, string error)
        {
            Match item = Regex.Match(error, @"report item '([^']+)'");
            if (item.Success)
            {
                List<ExpressionEntry> inItem = entries.Where(e => e.Node.AncestorsAndSelf().Any(a => (string)a.Attribute("Name") == item.Groups[1].Value)).ToList();
                if (inItem.Count > 0)
                {
                    return inItem;
                }
            }
            Match dataSet = Regex.Match(error, @"data ?set '([^']+)'", RegexOptions.IgnoreCase);
            if (dataSet.Success)
            {
                List<ExpressionEntry> inDataSet = entries.Where(e => e.Node.Ancestors().Any(a => a.Name.LocalName == "DataSet" && (string)a.Attribute("Name") == dataSet.Groups[1].Value)).ToList();
                if (inDataSet.Count > 0)
                {
                    return inDataSet;
                }
            }
            return entries;
        }

        ExpressionEntry Bisect(List<ExpressionEntry> candidates, string signature)
        {
            // The error must come with the expressions and go without them: an error that stays when every candidate
            // is neutral (a data source that cannot be read, a missing table) is not an expression's.
            if (candidates.Count == 0 || !Reproduces(new HashSet<ExpressionEntry>(candidates), candidates, signature) ||
                Reproduces(new HashSet<ExpressionEntry>(), candidates, signature))
            {
                return null;
            }
            List<ExpressionEntry> current = candidates;
            while (current.Count > 1)
            {
                List<ExpressionEntry> half = current.Take(current.Count / 2).ToList();
                current = Reproduces(new HashSet<ExpressionEntry>(half), candidates, signature) ? half : current.Skip(current.Count / 2).ToList();
            }
            // The last one must bring the error back on its own.
            return Reproduces(new HashSet<ExpressionEntry>(current), candidates, signature) ? current[0] : null;
        }

        /// <summary>Renders with only <paramref name="keep"/> of the candidates left as they are; true when the error comes back.</summary>
        bool Reproduces(HashSet<ExpressionEntry> keep, List<ExpressionEntry> candidates, string signature)
        {
            string key = CacheKey(keep, candidates, signature);
            if (_renders.TryGetValue(key, out bool cached))
            {
                return cached;
            }
            if (_settings.ExpressionBisectBudget > 0 && _bisectRenders >= _settings.ExpressionBisectBudget)
            {
                // Out of budget. Answering "the error did not come back" would name an innocent
                // expression as the culprit, so answer the way that ends the bisection without a verdict.
                BudgetExhausted = true;
                return false;
            }
            _bisectRenders++;
            bool answer = RenderForBisect(keep, candidates, signature);
            _renders[key] = answer;
            return answer;
        }

        /// <summary>Which candidates were kept, for which error, with which data: the same question twice is one render.</summary>
        string CacheKey(HashSet<ExpressionEntry> keep, List<ExpressionEntry> candidates, string signature)
        {
            var kept = new List<string>(keep.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (keep.Contains(candidates[i]))
                {
                    kept.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            return signature + "|" + _data + "|" + (_extra ?? string.Empty) + "|" + candidates.Count + "|" + string.Join(",", kept);
        }

        bool RenderForBisect(HashSet<ExpressionEntry> keep, List<ExpressionEntry> candidates, string signature)
        {
            string folder = Path.Combine(_work, "expression-check", "bisect");
            Directory.CreateDirectory(folder);
            foreach (ExpressionEntry e in candidates.Where(c => !keep.Contains(c)))
            {
                e.Node.Value = Neutral(e.Element);
            }
            try
            {
                foreach ((string path, XDocument doc) in _documents)
                {
                    doc.Save(Path.Combine(folder, Path.GetFileName(path)));
                }
                RenderResult result = BoldRenderer.Render(_settings, Path.Combine(folder, Path.GetFileName(_mainPath)), Path.Combine(folder, "bisect.pdf"), _data, Path.Combine(folder, "work"), _extra);
                return result.Errors.Any(e => Signature(e) == signature);
            }
            finally
            {
                foreach (ExpressionEntry e in candidates)
                {
                    e.Node.Value = e.Expression;
                }
            }
        }

        static string Neutral(string element)
        {
            switch (element)
            {
                case "Hidden":
                case "Disabled":
                case "CanGrow":
                case "CanShrink":
                    return "=False";
                case "FilterExpression":
                    return "=True";
                case "FontSize":
                    return "=\"10pt\"";
                case "GroupExpression":
                    return "=1";
                default:
                    return element.EndsWith("Color", StringComparison.Ordinal) ? "=\"Black\"" : element.StartsWith("Padding", StringComparison.Ordinal) ? "=\"2pt\"" : "=\"x\"";
            }
        }

        static void AddCode(XDocument doc, string function)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            XElement code = doc.Root.Element(ns + "Code");
            if (code == null)
            {
                code = new XElement(ns + "Code", string.Empty);
                XElement anchor = doc.Root.Element(ns + "DataSets") ?? doc.Root.Element(ns + "DataSources");
                if (anchor != null)
                {
                    anchor.AddAfterSelf(code);
                }
                else
                {
                    doc.Root.AddFirst(code);
                }
            }
            code.Value = code.Value.TrimEnd() + "\r\n\r\n    " + function + "\r\n";
        }

        static void RemoveCode(XDocument doc, string name)
        {
            XElement code = doc.Root.Element(doc.Root.Name.Namespace + "Code");
            if (code == null)
            {
                return;
            }
            int start = code.Value.IndexOf("Public Function " + name + "(", StringComparison.Ordinal);
            int end = start < 0 ? -1 : code.Value.IndexOf("End Function", start, StringComparison.Ordinal);
            if (start >= 0 && end > start)
            {
                code.Value = code.Value.Remove(start, end + "End Function".Length - start);
            }
        }

        void Save()
        {
            // Every render answer was about the report as it was before this edit. Keeping them would
            // let a repaired expression be judged on a render that still contained it.
            _renders.Clear();
            foreach ((string path, XDocument doc) in _documents)
            {
                doc.Save(path);
            }
        }

        static string Signature(string error) => Regex.Replace(Shorten(error, 160), @"\d+(\.\d+)?", "#");

        static string Shorten(string text, int length = 300) => text == null || text.Length <= length ? text : text.Substring(0, length) + "...";
    }
}
