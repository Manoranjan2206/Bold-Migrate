using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Design;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Ai
{
    /// <summary>One fix the AI assistant proposed, and what the conversion that used it showed.</summary>
    internal sealed class AiFix
    {
        /// <summary>
        /// formula, text, customFunction, rdlExpression (an expression Bold Reports rejected), property (the decision on
        /// a property without an RDL equivalent), item (a design property) or edit (an RDL text edit).
        /// </summary>
        public string Kind;
        public string Id, Report, Name, Text, Item, Path, Value, Find, Replace, Expression, Code, Note, For, Status, Element, Property;
        public bool Exact = true;
        public int Attempt;

        /// <summary>The order the fixes were proposed in: edits are applied in this order.</summary>
        public int Order;

        /// <summary>null until a conversion used it; then "used", "partly: ..." or "failed: ...".</summary>
        public string Outcome;

        /// <summary>The item as it was sent, to send again with this fix as an earlier attempt.</summary>
        public Dictionary<string, object> Request;

        /// <summary>For a design fix: the item's unexplained differences when it was proposed.</summary>
        public int Before;

        public bool Failed => Outcome != null && Outcome.StartsWith("failed", StringComparison.Ordinal);

        /// <summary>
        /// Dropped because the attempt that first used it measured worse as a whole (not because it failed itself): the
        /// same fix may be proposed again.
        /// </summary>
        public bool Rejected;

        public string Subject => Kind == "item" || Kind == "rdlExpression" ? Item : Kind == "edit" ? (string.IsNullOrEmpty(For) ? "(RDL)" : For)
            : Kind == "property" ? Element + " " + Name + ": " + Property : Name;

        public string Change
        {
            get
            {
                switch (Kind)
                {
                    case "item": return Path + " = " + Value;
                    case "customFunction": return FirstLine(Code);
                    case "edit": return "replace " + Short(Find) + "  with  " + Short(Replace);
                    case "property": return Status;
                    default: return Expression + (string.IsNullOrWhiteSpace(Code) ? string.Empty : "  (+ code: " + FirstLine(Code) + ")");
                }
            }
        }

        static string FirstLine(string text) => (text ?? string.Empty).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;

        static string Short(string text)
        {
            string flat = Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();
            return flat.Length <= 160 ? flat : flat.Substring(0, 160) + "...";
        }
    }

    internal sealed class AiAnswer
    {
        public bool Ok;
        public string Error, Model;
        public long InputTokens, OutputTokens, CacheRead;
        public Dictionary<string, object> Answer;
    }

    /// <summary>Runs the AI assistant (RptToRdlAi.exe) on one request; the API key goes to that process only.</summary>
    internal static class AiClient
    {
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

        public static AiAnswer Ask(Settings settings, string task, Dictionary<string, object> request, string folder, string name)
        {
            Directory.CreateDirectory(folder);
            request["model"] = settings.AiModel;
            request["effort"] = settings.AiEffort;
            request["maxTokens"] = settings.AiMaxTokens;
            request["webSearch"] = task == "fix" && settings.AiWebSearch;
            string requestFile = Path.Combine(folder, name + ".request.json"), responseFile = Path.Combine(folder, name + ".response.json");
            File.WriteAllText(requestFile, Json.Serialize(request), new UTF8Encoding(false));
            if (File.Exists(responseFile))
            {
                File.Delete(responseFile);
            }
            ProcessRunner.Run run;
            try
            {
                // Keys & provider config go into child process environment only (never CLI args or files).
                var env = new Dictionary<string, string>();
                if (!string.IsNullOrWhiteSpace(settings.AiProvider))
                {
                    env["AI_PROVIDER"] = settings.AiProvider;
                }
                if (!string.IsNullOrWhiteSpace(settings.AiKey))
                {
                    env["AI_API_KEY"] = settings.AiKey;
                    if (string.IsNullOrWhiteSpace(settings.AiProvider) || string.Equals(settings.AiProvider, "anthropic", StringComparison.OrdinalIgnoreCase))
                    {
                        env[KeyStore.AiVariable] = settings.AiKey;
                    }
                }
                if (!string.IsNullOrWhiteSpace(settings.AiModel))
                {
                    env["AI_MODEL"] = settings.AiModel;
                }
                if (!string.IsNullOrWhiteSpace(settings.AiEndpoint))
                {
                    env["AI_ENDPOINT"] = settings.AiEndpoint;
                }
                if (!string.IsNullOrWhiteSpace(settings.AiDeployment))
                {
                    env["AI_DEPLOYMENT"] = settings.AiDeployment;
                }
                run = ProcessRunner.Start(settings.AiAssistant, task + " " + ProcessRunner.Quote(requestFile) + " " + ProcessRunner.Quote(responseFile), settings.AiSeconds,
                    environment: env);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                // The batch assessment does not stop the batch, nor an attempt the report's other results.
                return new AiAnswer { Error = "the assistant did not start (" + settings.AiAssistant + "): " + ex.Message };
            }
            if (!File.Exists(responseFile))
            {
                string last = (run.Output ?? string.Empty).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "no output";
                return new AiAnswer { Error = run.TimedOut ? "no answer within " + settings.AiSeconds + " s" : "the assistant did not run: " + last };
            }
            Dictionary<string, object> response;
            try
            {
                response = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(responseFile));
            }
            catch (Exception ex)
            {
                return new AiAnswer { Error = "unreadable answer: " + ex.Message };
            }
            var answer = new AiAnswer
            {
                Error = Text(response, "error"),
                Model = Text(response, "model"),
                InputTokens = Number(response, "inputTokens"),
                OutputTokens = Number(response, "outputTokens"),
                CacheRead = Number(response, "cacheReadTokens"),
                Answer = response.TryGetValue("answer", out object value) ? value as Dictionary<string, object> : null,
            };
            answer.Ok = answer.Answer != null && response.TryGetValue("ok", out object ok) && ok is bool yes && yes;
            if (!answer.Ok && answer.Error == null)
            {
                answer.Error = "no answer";
            }
            return answer;
        }

        public static string Text(Dictionary<string, object> values, string key) =>
            values != null && values.TryGetValue(key, out object v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

        public static long Number(Dictionary<string, object> values, string key) =>
            long.TryParse(Text(values, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;

        public static bool Flag(Dictionary<string, object> values, string key, bool fallback) =>
            values != null && values.TryGetValue(key, out object v) && v is bool b ? b : fallback;

        public static IEnumerable<Dictionary<string, object>> Objects(Dictionary<string, object> values, string key) =>
            values != null && values.TryGetValue(key, out object v) && v is IEnumerable list && !(v is string) ? list.OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();

        public static IEnumerable<string> Strings(Dictionary<string, object> values, string key) =>
            values != null && values.TryGetValue(key, out object v) && v is IEnumerable list && !(v is string) ? list.OfType<object>().Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)) : Enumerable.Empty<string>();
    }

    /// <summary>
    /// The AI assistant's part in one report's conversion. After a conversion that is not 100% it sends the assistant
    /// the whole report - the Crystal report as extracted, the RDL files as written, the snapshots of both - with
    /// everything that is still wrong: formulas, condition texts and custom functions the converter could not
    /// translate, properties without an RDL equivalent, expressions Bold Reports rejected, design differences, and the
    /// errors of the RDL checks, the report code, Bold Reports' engine, designer, viewer and preview. Its fixes become
    /// the engine's overrides file (ConvertXmlWithResults) for the next conversion. After that conversion it reviews each fix (did the
    /// formula translate, does Bold accept the expression, does the item now match Crystal, is the problem gone); a fix
    /// that failed goes back to the assistant as an earlier attempt with its error, and is not used again unless the
    /// assistant corrects it.
    /// </summary>
    internal sealed class AiSession
    {
        const int MaxDifferences = 150, MaxItems = 150, MaxProblems = 60, MaxText = 8000;

        readonly Settings _settings;
        readonly string _name, _reportFolder, _extraction;
        readonly Dictionary<string, AiFix> _fixes = new Dictionary<string, AiFix>(StringComparer.Ordinal);
        readonly List<AiFix> _all = new List<AiFix>();
        int _order;

        public List<string> Notes { get; } = new List<string>();
        public long InputTokens, OutputTokens, CacheRead;

        /// <summary>Every fix proposed, with the attempt it was proposed for and its outcome.</summary>
        public IReadOnlyList<AiFix> All => _all;

        /// <summary>The fixes in the overrides file last written.</summary>
        public int Active => _fixes.Count;

        /// <param name="reportFolder">the report's folder (the compact Crystal report is written there once)</param>
        /// <param name="extraction">the extractor's XML of the report</param>
        public AiSession(Settings settings, string name, string reportFolder, string extraction)
        {
            _settings = settings;
            _name = name;
            _reportFolder = reportFolder;
            _extraction = extraction;
        }

        /// <summary>
        /// Asks the assistant about everything <paramref name="basis"/> did not get right and writes the overrides file for
        /// the next conversion into <paramref name="folder"/>. Returns null when there was nothing to ask, the request
        /// failed, or the assistant proposed nothing new.
        /// </summary>
        public string Propose(JobResult basis, DesignModel crystal, int attempt, string folder, out string summary)
        {
            string rdlFolder = basis.RdlFiles.Count > 0 ? Path.GetDirectoryName(basis.RdlFiles[0]) : Path.Combine(_reportFolder, "4-rdl");
            Ledger ledger = Ledger.Load(Path.Combine(rdlFolder, _name + ".mapping.csv"));
            List<AiFix> failed = _fixes.Values.Where(f => f.Failed).ToList();
            failed.ForEach(f => _fixes.Remove(f.Id));

            List<Dictionary<string, object>> items = ExpressionItems(ledger, basis, failed);
            items.AddRange(PropertyItems(ledger, items));
            items = items.Take(MaxItems).ToList();
            List<DesignCheck> differences = basis.Design?.Checks.Where(c => !c.Ok && !c.Documented).Take(MaxDifferences).ToList() ?? new List<DesignCheck>();
            List<string> names = differences.Select(c => c.Item).Where(i => i != "(section)").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<Dictionary<string, object>> problems = Problems(basis).Take(MaxProblems).ToList();
            if (items.Count == 0 && differences.Count == 0 && problems.Count == 0)
            {
                summary = "nothing is left that the assistant can work on: " + (basis.Reasons.FirstOrDefault() ?? "no reason recorded");
                return null;
            }

            // The objects the request names keep every property when the Crystal report has to be cut to fit.
            var named = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> item in items.Where(i => (string)i["kind"] == "property"))
            {
                named.Add((string)item["name"]);
            }
            foreach (string text in problems.Select(p => (string)p["text"]))
            {
                foreach (Match word in Regex.Matches(text ?? string.Empty, @"\b\w+\b"))
                {
                    named.Add(word.Value);
                }
            }
            var request = new Dictionary<string, object>
            {
                ["report"] = _name,
                ["documents"] = Documents(basis, named),
                ["images"] = _settings.AiImages ? Images(basis) : new List<Dictionary<string, object>>(),
                ["measured"] = new Dictionary<string, object>
                {
                    ["successRate"] = JobResult.Percent(basis.SuccessRate), ["mapping"] = JobResult.Percent(basis.MappingRate),
                    ["expressions"] = JobResult.Percent(basis.ExpressionRate), ["design"] = JobResult.Percent(basis.DesignRate), ["reasons"] = basis.Reasons,
                },
                ["context"] = Context(rdlFolder),
                ["translatedFormulas"] = Translated(ledger),
                ["approximations"] = Approximations(ledger),
                ["customFunctions"] = CustomFunctions(ledger),
                ["items"] = items,
                ["differences"] = differences.Select(c => new Dictionary<string, object> { ["section"] = c.Band, ["item"] = c.Item, ["attribute"] = c.Attribute, ["crystal"] = c.Crystal, ["rdl"] = c.Rdl }).ToList(),
                ["designItems"] = basis.RdlFiles.Count > 0
                    ? names.Take(MaxItems).Select(n => ItemInfo(n, crystal, basis.RdlFiles[0])).ToList()
                    : new List<Dictionary<string, object>>(),
                ["problems"] = problems,
                ["earlierFixes"] = failed.Where(f => f.Kind == "item" || f.Kind == "edit").Select(f => f.Kind == "item"
                    ? new Dictionary<string, object> { ["kind"] = "fix", ["report"] = f.Report, ["item"] = f.Item, ["path"] = f.Path, ["value"] = f.Value, ["result"] = f.Outcome }
                    : new Dictionary<string, object> { ["kind"] = "edit", ["for"] = f.For ?? string.Empty, ["report"] = f.Report, ["find"] = f.Find, ["replace"] = f.Replace, ["result"] = f.Outcome }).ToList(),
            };
            AiAnswer answer = AiClient.Ask(_settings, "fix", request, folder, "fix");
            Count(answer);
            string asked = items.Count + " item(s), " + differences.Count + " design difference(s), " + problems.Count + " problem(s)";
            if (!answer.Ok)
            {
                Notes.Add("attempt " + attempt + ": no answer: " + answer.Error);
                summary = asked + " sent; no answer: " + answer.Error;
                return null;
            }
            var reports = new HashSet<string>(basis.Mapping.Select(m => m.Report), StringComparer.OrdinalIgnoreCase);
            int taken = TakeResults(answer.Answer, items, attempt) + TakeEdits(answer.Answer, reports, attempt) + TakeProperties(answer.Answer, items, attempt) +
                        TakeDesign(answer.Answer, new HashSet<string>(names, StringComparer.OrdinalIgnoreCase),
                            differences.GroupBy(c => c.Item, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase), reports, attempt);
            if (AiClient.Text(answer.Answer, "notes") is string notes && notes.Trim().Length > 0)
            {
                Notes.Add("attempt " + attempt + ": " + notes.Trim());
            }
            summary = asked + " -> " + taken + " new fix(es)";
            if (taken == 0)
            {
                return null;
            }
            string file = Path.Combine(folder, "ai-overrides.json");
            WriteOverrides(file);
            return file;
        }

        /// <summary>What the conversion that used the fixes shows about each of them.</summary>
        public void Review(JobResult result)
        {
            string rdlFolder = result.RdlFiles.Count == 0 ? null : Path.GetDirectoryName(result.RdlFiles[0]);
            Ledger ledger = Ledger.Load(rdlFolder == null ? string.Empty : Path.Combine(rdlFolder, _name + ".mapping.csv"));
            List<ExpressionEntry> rejected = result.Expressions?.Entries.Where(e => e.Status == "failed").ToList() ?? new List<ExpressionEntry>();
            List<DesignCheck> differences = result.Design?.Checks.Where(c => !c.Ok && !c.Documented).ToList() ?? new List<DesignCheck>();
            var problems = new HashSet<string>(result.RdlFiles.Count == 0 ? Enumerable.Empty<string>() : Problems(result).Select(p => (string)p["id"]), StringComparer.Ordinal);
            foreach (AiFix fix in _fixes.Values)
            {
                switch (fix.Kind)
                {
                    case "formula":
                    case "customFunction":
                        Ledger.Row row = ledger.Rows.FirstOrDefault(r => r.Report == fix.Report && r.Element == (fix.Kind == "formula" ? "FormulaField" : "CustomFunction") &&
                                                                          string.Equals(r.Name, fix.Name, StringComparison.OrdinalIgnoreCase) && r.Property == "Text");
                        fix.Outcome = row == null ? "failed: not in the mapping" : Covered(row.Status) ? "used" : "failed: " + row.Note;
                        break;
                    case "text":
                        List<Ledger.Row> rows = ledger.Rows.Where(r => r.Report == fix.Report && Normalize(r.Value) == Normalize(fix.Text) && r.Element != "FormulaField" && r.Element != "CustomFunction").ToList();
                        Ledger.Row open = rows.FirstOrDefault(r => !Covered(r.Status));
                        fix.Outcome = rows.Count == 0 ? "failed: not in the mapping" : open == null ? "used" : "failed: " + open.Note;
                        break;
                    case "rdlExpression":
                        ExpressionEntry still = rejected.FirstOrDefault(e => e.Item == fix.Item && e.Expression.Contains(Body(fix.Expression)));
                        bool applied = result.AiApplied.Any(l => l.IndexOf(fix.Item + ": expression replaced", StringComparison.OrdinalIgnoreCase) >= 0);
                        fix.Outcome = !applied ? "failed: the expression was not found in the RDL to replace" : still != null ? "failed: Bold Reports rejected it: " + still.Note : "used";
                        break;
                    case "property":
                        string counted = result.AiApplied.FirstOrDefault(l => l.StartsWith(fix.Report + " / property " + fix.Element + " " + fix.Name + " " + fix.Property + ": not counted", StringComparison.Ordinal));
                        Ledger.Row property = ledger.Rows.FirstOrDefault(r => r.Report == fix.Report && r.Element == fix.Element && (r.Name ?? string.Empty) == (fix.Name ?? string.Empty) && r.Property == fix.Property);
                        fix.Outcome = counted != null ? "failed: " + counted.Substring(counted.IndexOf("not counted", StringComparison.Ordinal))
                            : property == null ? "failed: not in the mapping" : Covered(property.Status) ? "used" : "failed: " + property.Note;
                        break;
                    case "edit":
                        string line = result.AiApplied.FirstOrDefault(l => l.IndexOf(" / edit " + fix.Id + ": ", StringComparison.Ordinal) >= 0);
                        string state = line?.Substring(line.IndexOf(" / edit " + fix.Id + ": ", StringComparison.Ordinal) + (" / edit " + fix.Id + ": ").Length);
                        fix.Outcome = state == null ? "failed: the converter did not apply it" : state != "applied" ? "failed: " + state
                            : fix.For != null && fix.For.StartsWith("problem|", StringComparison.Ordinal) && problems.Contains(fix.For) ? "failed: applied, but the problem is still there" : "used";
                        break;
                    case "item":
                        List<DesignCheck> left = differences.Where(c => string.Equals(c.Item, fix.Item, StringComparison.OrdinalIgnoreCase)).ToList();
                        fix.Outcome = left.Count == 0 ? "used" : left.Count < fix.Before ? "partly: still " + Describe(left) : "failed: still " + Describe(left);
                        break;
                }
            }
            // A translation that compiled but that Bold Reports' engine rejects.
            foreach (ExpressionEntry entry in rejected)
            {
                AiFix owner = _fixes.Values.FirstOrDefault(f => (f.Kind == "formula" || f.Kind == "text") && !string.IsNullOrEmpty(f.Expression) && entry.Expression.Contains(Body(f.Expression)));
                if (owner != null)
                {
                    owner.Outcome = "failed: Bold Reports rejected it in " + entry.Item + "/" + entry.Element + ": " + entry.Note;
                }
            }
        }

        /// <summary>
        /// The fixes first proposed for <paramref name="attempt"/> that are not already failed are marked failed with
        /// <paramref name="reason"/> (the attempt made the report worse), so the next attempt starts without them and the
        /// assistant sees why.
        /// </summary>
        public void Reject(int attempt, string reason)
        {
            foreach (AiFix fix in _fixes.Values.Where(f => f.Attempt == attempt && !f.Failed))
            {
                fix.Outcome = "failed: " + reason;
                fix.Rejected = true;
            }
        }

        static string Describe(List<DesignCheck> left) => string.Join(", ", left.Take(3).Select(c => c.Attribute + " " + c.Crystal + " vs " + c.Rdl));

        static bool Covered(string status) => status == "Mapped" || status == "Approximated" || status == "NotApplicable";

        void Count(AiAnswer answer)
        {
            InputTokens += answer.InputTokens;
            OutputTokens += answer.OutputTokens;
            CacheRead += answer.CacheRead;
        }

        /// <summary>
        /// Whether the same change already failed on its own for the same id (it is not used again). A fix rejected only
        /// with its attempt may come again.
        /// </summary>
        bool Repeats(AiFix fix)
        {
            AiFix same = _all.FirstOrDefault(f => f.Id == fix.Id && f.Failed && !f.Rejected && f.Change == fix.Change && f.Code == fix.Code);
            if (same != null)
            {
                Notes.Add("attempt " + fix.Attempt + ": the answer for " + fix.Subject + " repeats one that failed in attempt " + same.Attempt + "; not used");
            }
            return same != null;
        }

        void Add(AiFix fix)
        {
            fix.Order = ++_order;
            _fixes[fix.Id] = fix;
            _all.Add(fix);
        }

        /// <summary>
        /// The pieces of Crystal logic not converted (from the mapping ledger), the expressions Bold Reports rejected,
        /// and the fixes that failed last time (with their errors).
        /// </summary>
        List<Dictionary<string, object>> ExpressionItems(Ledger ledger, JobResult last, List<AiFix> failed)
        {
            var items = new List<Dictionary<string, object>>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            string Syntax(Ledger.Row row) => ledger.Rows.FirstOrDefault(r => r.Report == row.Report && r.Element == row.Element && r.Name == row.Name && r.Property == "Syntax")?.Value;
            foreach (Ledger.Row row in ledger.Rows.Where(r => (r.Status == "NoEquivalent" || r.Status == "Unmapped") && !string.IsNullOrWhiteSpace(r.Value)))
            {
                string kind = LogicKind(row);
                if (kind == null)
                {
                    continue;
                }
                string id = kind == "text" ? "text|" + row.Report + "|" + Normalize(row.Value) : kind + "|" + row.Report + "|" + row.Name;
                if (_fixes.ContainsKey(id) || !ids.Add(id))
                {
                    continue;
                }
                items.Add(new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["kind"] = kind,
                    ["report"] = row.Report,
                    ["name"] = kind == "text" ? row.Element + " " + row.Name + ": " + row.Property : row.Name,
                    ["crystal"] = Cap(row.Value),
                    ["syntax"] = Syntax(row) ?? "crFormulaSyntaxCrystal",
                    ["problem"] = row.Note,
                });
            }
            foreach (ExpressionEntry entry in last.Expressions?.Entries.Where(e => e.Status == "failed") ?? Enumerable.Empty<ExpressionEntry>())
            {
                // A rejected AI translation goes back below as that fix, with its earlier attempts.
                if (_fixes.Values.Concat(failed).Any(f => (f.Kind == "formula" || f.Kind == "text") && !string.IsNullOrEmpty(f.Expression) && entry.Expression.Contains(Body(f.Expression))) ||
                    failed.Any(f => f.Kind == "rdlExpression" && f.Item == entry.Item && Body(entry.Expression) == Body(f.Expression)))
                {
                    continue;
                }
                string report = last.Mapping.FirstOrDefault(m => string.Equals(m.Rdl, entry.File, StringComparison.OrdinalIgnoreCase))?.Report ?? "(main)";
                string id = "rdlExpression|" + report + "|" + entry.Item + "|" + entry.Element + "|" + Hash(entry.Expression);
                if (!ids.Add(id) || _fixes.ContainsKey(id))
                {
                    continue;
                }
                items.Add(new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["kind"] = "rdlExpression",
                    ["report"] = report,
                    ["name"] = entry.Item + " " + entry.Element,
                    ["item"] = entry.Item,
                    ["rdlExpression"] = Cap(entry.Expression),
                    ["problem"] = entry.Note,
                });
            }
            // The fixes that failed go back with every earlier attempt and its error.
            foreach (AiFix fix in failed.Where(f => f.Kind != "item" && f.Kind != "edit" && f.Kind != "property" && f.Request != null))
            {
                Dictionary<string, object> item = items.FirstOrDefault(i => (string)i["id"] == fix.Id);
                if (item == null)
                {
                    item = new Dictionary<string, object>(fix.Request);
                    ids.Add(fix.Id);
                    items.Add(item);
                }
                item["earlierAttempts"] = _all.Where(f => f.Id == fix.Id && f.Failed)
                    .Select(f => new Dictionary<string, object> { ["expression"] = f.Expression ?? string.Empty, ["code"] = f.Code ?? string.Empty, ["error"] = f.Outcome }).ToList();
            }
            return items;
        }

        /// <summary>formula, customFunction or text for a ledger row of Crystal logic; null for any other row.</summary>
        static string LogicKind(Ledger.Row row) =>
            row.Element == "FormulaField" ? (row.Property == "Text" ? "formula" : null)
            : row.Element == "CustomFunction" ? (row.Property == "Text" ? "customFunction" : null)
            : row.Property.EndsWith("/Text", StringComparison.Ordinal) || row.Property.EndsWith("Formula", StringComparison.Ordinal) ? "text" : null;

        /// <summary>
        /// The properties without an RDL equivalent (or not mapped) that are not Crystal logic: the assistant emulates
        /// them in RDL, or says they have no effect in the report, or that RDL cannot show them. A property that is a
        /// reference to a formula being translated is left to that formula.
        /// </summary>
        IEnumerable<Dictionary<string, object>> PropertyItems(Ledger ledger, List<Dictionary<string, object>> logic)
        {
            var formulas = new HashSet<string>(logic.Where(i => (string)i["kind"] == "formula").Select(i => (string)i["name"]), StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (Ledger.Row row in ledger.Rows.Where(r => r.Status == "NoEquivalent" || r.Status == "Unmapped"))
            {
                if (row.Element == "FormulaField" || row.Element == "CustomFunction" || (!string.IsNullOrWhiteSpace(row.Value) && LogicKind(row) != null))
                {
                    continue;
                }
                Match reference = Regex.Match(row.Value ?? string.Empty, @"^\{@([^}]+)\}$");
                if (reference.Success && (formulas.Contains(reference.Groups[1].Value) || _fixes.ContainsKey("formula|" + row.Report + "|" + reference.Groups[1].Value)))
                {
                    continue;
                }
                string id = "property|" + row.Report + "|" + row.Element + "|" + row.Name + "|" + row.Property;
                if (_fixes.ContainsKey(id) || !ids.Add(id))
                {
                    continue;
                }
                var item = new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["kind"] = "property",
                    ["report"] = row.Report,
                    ["element"] = row.Element,
                    ["name"] = row.Name ?? string.Empty,
                    ["property"] = row.Property,
                    ["crystal"] = Cap(row.Value),
                    ["problem"] = string.IsNullOrEmpty(row.Note) ? (row.Status == "Unmapped" ? "the converter has no mapping for it" : "no RDL equivalent") : row.Note,
                };
                List<Dictionary<string, object>> earlier = _all.Where(f => f.Id == id && f.Failed)
                    .Select(f => new Dictionary<string, object> { ["status"] = f.Status, ["note"] = f.Note ?? string.Empty, ["error"] = f.Outcome }).ToList();
                if (earlier.Count > 0)
                {
                    item["earlierAttempts"] = earlier;
                }
                yield return item;
            }
        }

        /// <summary>
        /// The errors and failed checks of a conversion that no item or design difference covers: the RDL check, the
        /// converter's checks (expressions it had to repair, the report code, duplicate names, Bold Reports' load check),
        /// Bold Reports' engine, designer, viewer and preview, and the preview comparison. Each has an id made from its
        /// text (paths and numbers left out), so a later conversion shows whether it is gone.
        /// </summary>
        List<Dictionary<string, object>> Problems(JobResult result)
        {
            var problems = new List<Dictionary<string, object>>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            void Add(string source, string text)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }
                string id = "problem|" + Hash(ProblemKey(source + ": " + text));
                if (ids.Add(id))
                {
                    problems.Add(new Dictionary<string, object> { ["id"] = id, ["source"] = source, ["text"] = Cap(text.Trim(), 3000) });
                }
            }
            foreach (string problem in result.RdlProblems)
            {
                Add("RDL check", problem);
            }
            string summary = result.RdlFiles.Count == 0 ? null : Path.Combine(Path.GetDirectoryName(result.RdlFiles[0]), _name + ".mapping-summary.txt");
            if (summary != null && File.Exists(summary))
            {
                string file = null;
                foreach (string line in File.ReadAllLines(summary))
                {
                    Match header = Regex.Match(line, @"^(\S.*\.rdl)\s+\((.*)\)$");
                    if (header.Success)
                    {
                        file = header.Groups[1].Value + " (report " + header.Groups[2].Value + ")";
                    }
                    else if (line.StartsWith("    ! ", StringComparison.Ordinal))
                    {
                        Add("converter: an expression in " + file + " does not compile (the converter replaced it)", line.Substring(6));
                    }
                    else if (line.StartsWith("  Report code: ", StringComparison.Ordinal) && line.Trim() != "Report code: ok")
                    {
                        Add("converter: the report code of " + file + " does not compile", line.Substring("  Report code: ".Length));
                    }
                    else if (line.StartsWith("  Duplicate names: ", StringComparison.Ordinal))
                    {
                        Add("converter: duplicate names in " + file, line.Trim());
                    }
                    else if (line.StartsWith("  Bold Reports load check: ", StringComparison.Ordinal) && line.Trim() != "Bold Reports load check: ok")
                    {
                        Add("Bold Reports load check of " + file, line.Substring("  Bold Reports load check: ".Length));
                    }
                }
            }
            foreach (string error in result.Expressions?.RemainingErrors ?? new List<string>())
            {
                Add("Bold Reports engine (rendering the report)", error);
            }
            if (result.BoldPreview != null && !result.BoldPreview.Ok)
            {
                if (result.BoldPreview.Errors.Count == 0)
                {
                    Add("Bold Reports preview", "the report rendered no output");
                }
                result.BoldPreview.Errors.ForEach(e => Add("Bold Reports preview", e));
            }
            if (result.Designer != null)
            {
                result.Designer.Errors.ForEach(e => Add("Bold Reports designer", e));
                result.Designer.ViewerErrors.ForEach(e => Add("Bold Reports viewer", e));
                if (result.Designer.Captured && !result.Designer.Opened && result.Designer.Errors.Count == 0)
                {
                    Add("Bold Reports designer", "the designer did not open the report");
                }
                if (result.Designer.ViewerChecked && !result.Designer.ViewerRendered && result.Designer.ViewerErrors.Count == 0)
                {
                    Add("Bold Reports viewer", "the viewer did not render the report");
                }
            }
            if (_settings.AiImages && result.DesignImageScore >= 0 && !result.DesignImagePass)
            {
                Add("design drawings (Crystal and RDL, items only)", "the drawings are " + JobResult.Percent(result.DesignImageScore) + " alike (at least " +
                    (_settings.DesignImageMatch * 100).ToString("0.#", CultureInfo.InvariantCulture) + "% needed). In the difference image red is what only the Crystal design has and " +
                    "blue what only the RDL has: put the RDL's items where Crystal has them, as large, with the same text and borders.");
            }
            string[] covered = { "RDL check:", "Report Designer:", "the Report Designer reported", "the Report Viewer", "Bold Reports preview:", "the Report Designer snapshot was switched off" };
            foreach (string blocker in result.Blockers.Where(b => !covered.Any(c => b.StartsWith(c, StringComparison.Ordinal))))
            {
                Add(blocker.StartsWith("preview differs", StringComparison.Ordinal) || blocker.StartsWith("Bold has", StringComparison.Ordinal)
                    ? "preview comparison (the first page of each preview is in the images)" : "conversion", blocker);
            }
            if (result.RdlFiles.Count == 0)
            {
                foreach (string reason in result.Reasons)
                {
                    Add("conversion failure (no RDL written)", reason);
                }
            }
            return problems;
        }

        static string ProblemKey(string text) =>
            Regex.Replace(Regex.Replace(Regex.Replace(text.ToLowerInvariant(), @"[a-z]:\\[^\s'""]*", "<path>"), @"\d+", "#"), @"\s+", " ").Trim();

        int TakeResults(Dictionary<string, object> answer, List<Dictionary<string, object>> items, int attempt)
        {
            int taken = 0;
            foreach (Dictionary<string, object> result in AiClient.Objects(answer, "results"))
            {
                string id = AiClient.Text(result, "id");
                Dictionary<string, object> item = items.FirstOrDefault(i => (string)i["id"] == id);
                if (item == null || (string)item["kind"] == "property")
                {
                    continue;
                }
                string kind = (string)item["kind"], expression = AiClient.Text(result, "expression")?.Trim(), code = AiClient.Text(result, "code")?.Trim();
                if (!string.IsNullOrEmpty(expression) && !expression.StartsWith("=", StringComparison.Ordinal))
                {
                    expression = "=" + expression;
                }
                var fix = new AiFix
                {
                    Id = id, Kind = kind, Report = (string)item["report"], Attempt = attempt, Request = item,
                    Expression = string.IsNullOrEmpty(expression) ? null : expression, Code = string.IsNullOrEmpty(code) ? null : code,
                    Exact = AiClient.Flag(result, "exact", true), Note = AiClient.Text(result, "note"),
                };
                switch (kind)
                {
                    case "formula":
                        fix.Name = (string)item["name"];
                        break;
                    case "text":
                        fix.Name = (string)item["name"];
                        fix.Text = (string)item["crystal"];
                        break;
                    case "customFunction":
                        fix.Name = (string)item["name"];
                        if (fix.Code == null || !Regex.IsMatch(fix.Code, @"\bFunction\s+" + Regex.Escape(fix.Name) + @"\s*\(", RegexOptions.IgnoreCase))
                        {
                            Notes.Add("attempt " + attempt + ": the answer for custom function " + fix.Name + " has no function of that name; not used");
                            continue;
                        }
                        break;
                    case "rdlExpression":
                        fix.Item = (string)item["item"];
                        fix.Find = (string)item["rdlExpression"];
                        break;
                }
                if ((kind != "customFunction" && fix.Expression == null) || Repeats(fix))
                {
                    continue;
                }
                Add(fix);
                taken++;
            }
            return taken;
        }

        int TakeEdits(Dictionary<string, object> answer, HashSet<string> reports, int attempt)
        {
            int taken = 0;
            foreach (Dictionary<string, object> result in AiClient.Objects(answer, "edits"))
            {
                string report = AiClient.Text(result, "report")?.Trim(), find = AiClient.Text(result, "find"), replace = AiClient.Text(result, "replace");
                report = string.IsNullOrEmpty(report) ? "(main)" : report;
                if (!reports.Contains(report) || string.IsNullOrEmpty(find) || replace == null || find == replace)
                {
                    continue;
                }
                var fix = new AiFix
                {
                    Id = "edit|" + report + "|" + Hash(find), Kind = "edit", Report = report, Find = find, Replace = replace, For = AiClient.Text(result, "for")?.Trim(),
                    Note = AiClient.Text(result, "reason"), Attempt = attempt,
                };
                if (!Repeats(fix))
                {
                    Add(fix);
                    taken++;
                }
            }
            return taken;
        }

        /// <summary>
        /// The decisions on properties: "mapped" and "approximated" count only with an edit that emulates the property
        /// (named by its id); "notApplicable" needs none; "none" is noted.
        /// </summary>
        int TakeProperties(Dictionary<string, object> answer, List<Dictionary<string, object>> items, int attempt)
        {
            int taken = 0;
            foreach (Dictionary<string, object> result in AiClient.Objects(answer, "properties"))
            {
                string id = AiClient.Text(result, "id"), status = AiClient.Text(result, "status"), note = AiClient.Text(result, "note");
                Dictionary<string, object> item = items.FirstOrDefault(i => (string)i["id"] == id && (string)i["kind"] == "property");
                if (item == null)
                {
                    continue;
                }
                string what = item["element"] + " " + item["name"] + " " + item["property"];
                if (status == "none" || status == null)
                {
                    Notes.Add("attempt " + attempt + ": " + what + " cannot be shown in RDL: " + note);
                    continue;
                }
                if (status != "notApplicable" && !_fixes.Values.Any(f => f.Kind == "edit" && f.For == id))
                {
                    Notes.Add("attempt " + attempt + ": " + what + " given as " + status + " without an edit that emulates it; not used");
                    continue;
                }
                var fix = new AiFix
                {
                    Id = id, Kind = "property", Report = (string)item["report"], Element = (string)item["element"], Name = (string)item["name"], Property = (string)item["property"],
                    Status = status, Note = note, Exact = status != "approximated", Attempt = attempt, Request = item,
                };
                if (!Repeats(fix))
                {
                    Add(fix);
                    taken++;
                }
            }
            return taken;
        }

        int TakeDesign(Dictionary<string, object> answer, HashSet<string> items, Dictionary<string, int> counts, HashSet<string> reports, int attempt)
        {
            int taken = 0;
            foreach (Dictionary<string, object> result in AiClient.Objects(answer, "fixes"))
            {
                string item = AiClient.Text(result, "item"), path = AiClient.Text(result, "path")?.Trim().Trim('/'), value = AiClient.Text(result, "value")?.Trim();
                string report = AiClient.Text(result, "report")?.Trim();
                report = string.IsNullOrEmpty(report) || !reports.Contains(report) ? "(main)" : report;
                // Only the items that differ, only element paths (Style/FontSize), only plain values.
                if (item == null || !items.Contains(item) || path == null || !Regex.IsMatch(path, @"^[A-Za-z]+(/[A-Za-z]+){0,5}$") || string.IsNullOrEmpty(value) || value.IndexOfAny(new[] { '<', '>' }) >= 0)
                {
                    continue;
                }
                var fix = new AiFix
                {
                    Id = "item|" + report + "|" + item + "|" + path, Kind = "item", Report = report, Item = item, Path = path, Value = value,
                    Note = AiClient.Text(result, "reason"), Attempt = attempt, Before = counts.TryGetValue(item, out int n) ? n : 0,
                };
                if (!Repeats(fix))
                {
                    Add(fix);
                    taken++;
                }
            }
            return taken;
        }

        /// <summary>The engine's overrides file (ai-overrides.json) with every fix in use (edits in the order they were proposed).</summary>
        void WriteOverrides(string file)
        {
            List<AiFix> fixes = _fixes.Values.OrderBy(f => f.Order).ToList();
            var overrides = new Dictionary<string, object>
            {
                ["Formulas"] = fixes.Where(f => f.Kind == "formula").Select(f => new Dictionary<string, object> { ["Report"] = f.Report, ["Name"] = f.Name, ["Expression"] = f.Expression, ["Code"] = f.Code, ["Exact"] = f.Exact, ["Note"] = f.Note }).ToList(),
                ["Texts"] = fixes.Where(f => f.Kind == "text").Select(f => new Dictionary<string, object> { ["Report"] = f.Report, ["Text"] = f.Text, ["Expression"] = f.Expression, ["Code"] = f.Code, ["Exact"] = f.Exact, ["Note"] = f.Note }).ToList(),
                ["CustomFunctions"] = fixes.Where(f => f.Kind == "customFunction").Select(f => new Dictionary<string, object> { ["Report"] = f.Report, ["Name"] = f.Name, ["Code"] = f.Code, ["Exact"] = f.Exact, ["Note"] = f.Note }).ToList(),
                ["Replacements"] = fixes.Where(f => f.Kind == "rdlExpression").Select(f => new Dictionary<string, object> { ["Report"] = f.Report, ["Item"] = f.Item, ["Find"] = f.Find, ["Replace"] = f.Expression, ["Code"] = f.Code }).ToList(),
                ["Items"] = fixes.Where(f => f.Kind == "item").Select(f => new Dictionary<string, object> { ["Report"] = f.Report, ["Item"] = f.Item, ["Path"] = f.Path, ["Value"] = f.Value }).ToList(),
                ["Edits"] = fixes.Where(f => f.Kind == "edit").Select(f => new Dictionary<string, object> { ["Id"] = f.Id, ["Report"] = f.Report, ["Find"] = f.Find, ["Replace"] = f.Replace }).ToList(),
                ["Properties"] = fixes.Where(f => f.Kind == "property").Select(f => new Dictionary<string, object>
                {
                    ["Report"] = f.Report, ["Element"] = f.Element, ["Name"] = f.Name, ["Property"] = f.Property, ["Status"] = f.Status, ["Note"] = f.Note,
                    ["Edits"] = fixes.Where(e => e.Kind == "edit" && e.For == f.Id).Select(e => e.Id).ToList(),
                }).ToList(),
            };
            File.WriteAllText(file, AiClient.Json.Serialize(overrides), new UTF8Encoding(false));
        }

        /// <summary>
        /// The documents of a request: the RDL files exactly as the converter wrote them (the text its edits are made
        /// against; the main report always, subreports while they fit in 60% of aiDocumentChars) and the compact Crystal
        /// report in the rest, cut to fit when it must.
        /// </summary>
        List<Dictionary<string, object>> Documents(JobResult basis, ISet<string> named)
        {
            int limit = _settings.AiDocumentChars, used = 0;
            var rdl = new List<Dictionary<string, object>>();
            foreach (string file in (basis.RdlAsWritten.Count > 0 ? basis.RdlAsWritten : basis.RdlFiles).Where(File.Exists))
            {
                int length = (int)new FileInfo(file).Length;
                string report = basis.Mapping.FirstOrDefault(m => string.Equals(m.Rdl, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))?.Report ?? "(main)";
                if (rdl.Count > 0 && used + length > limit * 0.6)
                {
                    Notes.Add("the RDL of subreport '" + report + "' was not sent: the documents would exceed aiDocumentChars (" + limit + ")");
                    continue;
                }
                used += length;
                rdl.Add(new Dictionary<string, object>
                {
                    ["title"] = "RDL of report \"" + report + "\"" + (report == "(main)" ? " (the main report)" : " (a subreport)") + ": " + Path.GetFileName(file),
                    ["file"] = file,
                    ["stable"] = false,
                });
            }
            string crystal = Path.Combine(_reportFolder, "ai-crystal.xml");
            AiDocuments.WriteCrystal(_extraction, crystal, Math.Max(limit - used, limit / 3), named, out bool trimmed);
            var documents = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object>
                {
                    ["title"] = "Crystal report " + _name + ".rpt, as extracted (compact XML" + (trimmed ? "; objects the request does not name are cut to their outline" : string.Empty) + ")",
                    ["file"] = crystal,
                    ["stable"] = !trimmed,
                },
            };
            documents.AddRange(rdl);
            return documents;
        }

        /// <summary>Crystal designer images are never sent to AI for comparison; only preview pages if AiImages is opted in.</summary>
        static List<Dictionary<string, object>> Images(JobResult basis)
        {
            var images = new List<Dictionary<string, object>>();
            void Add(string file, string title, bool stable)
            {
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    images.Add(new Dictionary<string, object> { ["file"] = file, ["title"] = title, ["stable"] = stable });
                }
            }
            Add(basis.CrystalPages.FirstOrDefault(), "the Crystal preview, page 1", true);
            Add(basis.BoldPages.FirstOrDefault(), "the Bold Reports preview of the current RDL, page 1", false);
            if (!basis.PreviewPass)
            {
                Add(basis.PreviewDiffs.FirstOrDefault(), "the difference of the first preview pages (red: only in Crystal, blue: only in Bold Reports)", false);
            }
            return images;
        }

        /// <summary>The converter's names of the report's fields, parameters, groups and formulas (&lt;name&gt;.ai-context.json).</summary>
        object Context(string rdlFolder)
        {
            string file = Path.Combine(rdlFolder, _name + ".ai-context.json");
            return File.Exists(file) ? AiClient.Json.DeserializeObject(File.ReadAllText(file)) : null;
        }

        /// <summary>Formulas the converter did translate, with their expressions: how this report's names are written in RDL.</summary>
        static List<Dictionary<string, object>> Translated(Ledger ledger) =>
            ledger.Rows.Where(r => r.Element == "FormulaField" && r.Property == "Text" && (r.Status == "Mapped" || r.Status == "Approximated") && r.Note != null && r.Note.StartsWith("=", StringComparison.Ordinal))
                .Take(MaxItems).Select(r => new Dictionary<string, object> { ["report"] = r.Report, ["name"] = r.Name, ["crystal"] = Cap(r.Value, 800), ["rdl"] = Cap(r.Note, 800) }).ToList();

        /// <summary>
        /// Where the converter could only approximate Crystal (an underlay section given its own row, a box split per
        /// section, ...): the likely causes when the first preview page differs, and what the assistant may improve.
        /// </summary>
        static List<Dictionary<string, object>> Approximations(Ledger ledger) =>
            ledger.Rows.Where(r => r.Status == "Approximated" && !string.IsNullOrEmpty(r.Note)).Take(MaxItems)
                .Select(r => new Dictionary<string, object> { ["report"] = r.Report, ["element"] = r.Element, ["name"] = r.Name, ["property"] = r.Property, ["crystal"] = Cap(r.Value, 300), ["note"] = r.Note }).ToList();

        /// <summary>Every custom function's Crystal text and whether it was translated (functions call each other).</summary>
        static List<Dictionary<string, object>> CustomFunctions(Ledger ledger) =>
            ledger.Rows.Where(r => r.Element == "CustomFunction" && r.Property == "Text")
                .Select(r => new Dictionary<string, object> { ["report"] = r.Report, ["name"] = r.Name, ["crystal"] = Cap(r.Value, 2000), ["translated"] = Covered(r.Status) }).ToList();

        /// <summary>A differing item as Crystal has it and as the RDL has it now.</summary>
        static Dictionary<string, object> ItemInfo(string name, DesignModel crystal, string mainRdl)
        {
            var info = new Dictionary<string, object> { ["item"] = name };
            foreach (DesignBand band in crystal.Bands)
            {
                DesignItem c = band.Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
                if (c == null)
                {
                    continue;
                }
                string In(double twips) => (twips / 1440).ToString("0.###", CultureInfo.InvariantCulture) + "in";
                info["crystal"] = new Dictionary<string, object>
                {
                    ["section"] = band.Name, ["kind"] = c.Kind, ["left"] = In(c.Left), ["top"] = In(c.Top), ["width"] = In(c.Width), ["height"] = In(c.Height),
                    ["text"] = c.Bound ? null : c.Text, ["font"] = c.FontFamily, ["fontSize"] = c.FontSize.ToString("0.##", CultureInfo.InvariantCulture) + "pt",
                    ["bold"] = c.Bold, ["italic"] = c.Italic, ["underline"] = c.Underline, ["strikeout"] = c.Strikeout, ["color"] = c.Color, ["background"] = c.Background,
                    ["horizontalAlign"] = c.HAlign, ["verticalAlign"] = c.VAlign, ["rotation"] = c.Rotation, ["hidden"] = c.Hidden,
                    ["borders"] = c.BorderLeft + " " + c.BorderTop + " " + c.BorderRight + " " + c.BorderBottom + " (left top right bottom)", ["borderColor"] = c.BorderColor,
                    ["borderWidth"] = c.BorderWidth.ToString("0.##", CultureInfo.InvariantCulture) + "pt",
                };
                break;
            }
            try
            {
                XElement element = SafeCrystalXml.LoadFile(mainRdl).Root.Descendants().FirstOrDefault(e => string.Equals((string)e.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase) && e.Element(e.Name.Namespace + "Style") != null);
                if (element != null)
                {
                    info["rdlXml"] = Cap(Regex.Replace(element.ToString(), @"\s+xmlns(:\w+)?=""[^""]*""", string.Empty), 3000);
                }
            }
            catch (Exception)
            {
                // The XML stays out; the differences still name the values.
            }
            return info;
        }

        static string Normalize(string text) => Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();

        static string Body(string expression) => (expression ?? string.Empty).Trim().TrimStart('=');

        static string Cap(string text, int length = MaxText) => text == null || text.Length <= length ? text : text.Substring(0, length) + " ...";

        static string Hash(string text)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty)), 0, 6).Replace("-", string.Empty);
            }
        }
    }
}
