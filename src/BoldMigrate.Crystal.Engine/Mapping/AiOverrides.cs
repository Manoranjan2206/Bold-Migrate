using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// Fixes proposed by the AI assistant of RptToRdl Studio for one conversion (--ai-overrides &lt;file.json&gt;), each
    /// for one report ("(main)" or a subreport's name):
    /// <list type="bullet">
    /// <item>formulas: a formula field's SSRS expression (and VB functions it calls), used wherever the formula is;</item>
    /// <item>texts: the SSRS expression of a formula text (a condition, selection or sort formula), matched on its text;</item>
    /// <item>customFunctions: a Crystal custom function as a VB function of the report code;</item>
    /// <item>replacements: an RDL expression of an item replaced by another (one Bold Reports rejects);</item>
    /// <item>items: an RDL property of a named item set to a value (a position, size, font, colour or visibility);</item>
    /// <item>edits: a piece of the written RDL text replaced by another (any other change), applied in order after the
    /// converter's checks, each only when its text is found exactly once; the RDL is then checked again;</item>
    /// <item>properties: the assistant's decision on a Crystal property the converter has no RDL equivalent for -
    /// emulated by edits (mapped or approximated) or without effect in the report (not applicable).</item>
    /// </list>
    /// The conversion checks every fix as it checks its own output (compile, Bold load check); what is used is noted in
    /// the mapping ledger as AI-assisted.
    /// </summary>
    internal sealed class AiOverrides
    {
        public sealed class FormulaFix
        {
            public string Report { get; set; }
            public string Name { get; set; }
            public string Text { get; set; }
            public string Expression { get; set; }
            public string Code { get; set; }

            /// <summary>False when the assistant says the translation is close to Crystal's but not the same (the ledger then says approximated).</summary>
            public bool Exact { get; set; } = true;
            public string Note { get; set; }
        }

        public sealed class ItemFix
        {
            public string Report { get; set; }
            public string Item { get; set; }
            public string Path { get; set; }
            public string Value { get; set; }
            public string Find { get; set; }
            public string Replace { get; set; }

            /// <summary>VB functions a replacement expression calls, added to the report code.</summary>
            public string Code { get; set; }
        }

        public sealed class TextEdit
        {
            public string Id { get; set; }
            public string Report { get; set; }
            public string Find { get; set; }
            public string Replace { get; set; }
        }

        public sealed class PropertyFix
        {
            public string Report { get; set; }
            public string Element { get; set; }
            public string Name { get; set; }
            public string Property { get; set; }

            /// <summary>mapped, approximated or notApplicable.</summary>
            public string Status { get; set; }
            public string Note { get; set; }

            /// <summary>The ids of the edits that emulate the property: it counts as mapped only when all of them applied.</summary>
            public List<string> Edits { get; set; } = new List<string>();
        }

        public List<FormulaFix> Formulas { get; set; } = new List<FormulaFix>();
        public List<FormulaFix> Texts { get; set; } = new List<FormulaFix>();
        public List<FormulaFix> CustomFunctions { get; set; } = new List<FormulaFix>();
        public List<ItemFix> Replacements { get; set; } = new List<ItemFix>();
        public List<ItemFix> Items { get; set; } = new List<ItemFix>();
        public List<TextEdit> Edits { get; set; } = new List<TextEdit>();
        public List<PropertyFix> Properties { get; set; } = new List<PropertyFix>();

        /// <summary>What was applied, for the console and the mapping summary.</summary>
        public List<string> Log { get; } = new List<string>();

        readonly HashSet<string> _appliedEdits = new HashSet<string>(StringComparer.Ordinal);

        public static AiOverrides Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }
            var overrides = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<AiOverrides>(File.ReadAllText(path)) ?? new AiOverrides();
            overrides.Formulas = overrides.Formulas ?? new List<FormulaFix>();
            overrides.Texts = overrides.Texts ?? new List<FormulaFix>();
            overrides.CustomFunctions = overrides.CustomFunctions ?? new List<FormulaFix>();
            overrides.Replacements = overrides.Replacements ?? new List<ItemFix>();
            overrides.Items = overrides.Items ?? new List<ItemFix>();
            overrides.Edits = overrides.Edits ?? new List<TextEdit>();
            overrides.Properties = overrides.Properties ?? new List<PropertyFix>();
            return overrides;
        }

        public bool HasEdits(string report) => Edits.Any(e => For(e.Report, report));

        /// <summary>
        /// The text edits of one report, in order, on its RDL as written. An edit applies only when its text is found
        /// exactly once and the RDL stays well-formed XML; returns the edited text, or null when no edit applied.
        /// </summary>
        public string ApplyEdits(string rdl, string report)
        {
            string text = rdl;
            foreach (TextEdit edit in Edits.Where(e => For(e.Report, report)))
            {
                string id = edit.Id ?? "(no id)";
                if (string.IsNullOrEmpty(edit.Find) || edit.Replace == null)
                {
                    Log.Add(report + " / edit " + id + ": not applied: no text to find");
                    continue;
                }
                int count = Occurrences(text, edit.Find);
                if (count != 1)
                {
                    Log.Add(report + " / edit " + id + ": not applied: the text to find occurs " + count + " times (it must occur exactly once)");
                    continue;
                }
                string edited = text.Replace(edit.Find, edit.Replace);
                try
                {
                    SafeCrystalXml.Parse(edited, LoadOptions.PreserveWhitespace);
                }
                catch (Exception ex)
                {
                    Log.Add(report + " / edit " + id + ": not applied: the RDL would not be valid XML (" + ex.Message + ")");
                    continue;
                }
                text = edited;
                _appliedEdits.Add(edit.Id ?? string.Empty);
                Log.Add(report + " / edit " + id + ": applied");
            }
            return ReferenceEquals(text, rdl) ? null : text;
        }

        static int Occurrences(string text, string find)
        {
            int count = 0;
            for (int at = text.IndexOf(find, StringComparison.Ordinal); at >= 0; at = text.IndexOf(find, at + find.Length, StringComparison.Ordinal))
            {
                count++;
            }
            return count;
        }

        /// <summary>
        /// The assistant's decisions on one report's properties without an RDL equivalent, into the ledger (before its
        /// counts are taken): an emulated property counts only when every edit that emulates it applied.
        /// </summary>
        public void NoteProperties(Ledger ledger, string report)
        {
            foreach (PropertyFix fix in Properties.Where(p => For(p.Report, report)))
            {
                MapStatus status;
                switch ((fix.Status ?? string.Empty).ToLowerInvariant())
                {
                    case "mapped": status = MapStatus.Mapped; break;
                    case "approximated": status = MapStatus.Approximated; break;
                    case "notapplicable": status = MapStatus.NotApplicable; break;
                    default: continue;
                }
                string what = fix.Element + " " + fix.Name + " " + fix.Property;
                List<string> missing = (fix.Edits ?? new List<string>()).Where(e => !_appliedEdits.Contains(e)).ToList();
                if (status != MapStatus.NotApplicable && ((fix.Edits?.Count ?? 0) == 0 || missing.Count > 0))
                {
                    Log.Add(report + " / property " + what + ": not counted: " + ((fix.Edits?.Count ?? 0) == 0 ? "no edit emulates it" : "edit(s) not applied: " + string.Join(", ", missing)));
                    continue;
                }
                List<LedgerEntry> entries = ledger.Entries.Where(e => For(e.Report, report) && e.Element == fix.Element && (e.Name ?? string.Empty) == (fix.Name ?? string.Empty) &&
                                                                     e.Property == fix.Property && (e.Status == MapStatus.NoEquivalent || e.Status == MapStatus.Unmapped)).ToList();
                foreach (LedgerEntry entry in entries)
                {
                    entry.Status = status;
                    entry.Note = "AI-assisted (" + (status == MapStatus.NotApplicable ? "not applicable" : status == MapStatus.Mapped ? "emulated" : "approximated") +
                                 ", checked by the conversion): " + (fix.Note ?? string.Empty) + (string.IsNullOrEmpty(entry.Note) ? string.Empty : "; was: " + entry.Note);
                }
                Log.Add(report + " / property " + what + ": " + (entries.Count == 0 ? "not in the ledger" : status.ToString().ToLowerInvariant()));
            }
        }

        static bool For(string fixReport, string report) => string.Equals(string.IsNullOrEmpty(fixReport) ? "(main)" : fixReport, report, StringComparison.OrdinalIgnoreCase);

        static string Body(string expression) => R.Body((expression ?? string.Empty).Trim());

        /// <summary>The formula and text fixes of one report, into its formula context (with the VB code they need).</summary>
        public void ApplyTo(FormulaContext context, string report)
        {
            foreach (FormulaFix fix in Formulas.Where(f => For(f.Report, report) && !string.IsNullOrWhiteSpace(f.Name) && !string.IsNullOrWhiteSpace(f.Expression)))
            {
                context.FormulaOverrides[fix.Name.Trim().TrimStart('{', '@').TrimEnd('}')] = Body(fix.Expression);
                AddCode(context, "AI formula " + fix.Name, fix.Code);
            }
            foreach (FormulaFix fix in Texts.Where(f => For(f.Report, report) && !string.IsNullOrWhiteSpace(f.Text) && !string.IsNullOrWhiteSpace(f.Expression)))
            {
                context.TextOverrides[FormulaContext.NormalizeText(fix.Text)] = Body(fix.Expression);
                AddCode(context, "AI text formula", fix.Code);
            }
        }

        static void AddCode(FormulaContext context, string name, string code)
        {
            if (!string.IsNullOrWhiteSpace(code))
            {
                context.RegisterHelpers(name, code.TrimEnd() + Environment.NewLine);
            }
        }

        /// <summary>A custom function's VB code from the fixes, as the converter's own translation would give it, or null.</summary>
        public BasicSyntaxTranslator.CustomFunction CustomFunction(string report, string name)
        {
            FormulaFix fix = CustomFunctions.FirstOrDefault(f => For(f.Report, report) && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(f.Code));
            if (fix == null)
            {
                return null;
            }
            Match header = Regex.Match(fix.Code, @"(?im)^\s*(Public\s+|Private\s+)?Function\s+\w+\s*\([^\r\n]*\)(\s+As\s+[\w.()]+)?");
            string head = header.Success ? header.Value.Trim() : "Public Function " + name + "() As Object";
            return new BasicSyntaxTranslator.CustomFunction
            {
                Name = name,
                Source = "    " + fix.Code.Trim() + Environment.NewLine,
                Stub = "    " + head + Environment.NewLine + "        Return Nothing" + Environment.NewLine + "    End Function" + Environment.NewLine,
            };
        }

        /// <summary>The replacement and item fixes of one report, into its RDL. Returns how many were applied.</summary>
        public int ApplyTo(XElement root, string report)
        {
            int applied = 0;
            Dictionary<string, XElement> named = root.Descendants().Where(e => e.Attribute("Name") != null)
                .GroupBy(e => (string)e.Attribute("Name"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (ItemFix fix in Replacements.Where(f => For(f.Report, report) && !string.IsNullOrEmpty(f.Find) && f.Replace != null))
            {
                IEnumerable<XElement> scope = fix.Item != null && named.TryGetValue(fix.Item, out XElement item) ? item.DescendantsAndSelf() : root.Descendants();
                List<XElement> found = scope.Where(e => !e.HasElements && e.Value.Trim() == fix.Find.Trim()).ToList();
                foreach (XElement e in found)
                {
                    e.Value = fix.Replace;
                    applied++;
                    Log.Add(report + " / " + (fix.Item ?? "(report)") + ": expression replaced");
                }
                if (found.Count > 0 && !string.IsNullOrWhiteSpace(fix.Code))
                {
                    XElement code = root.Element(R.Ns + "Code");
                    if (code == null)
                    {
                        code = R.E("Code", string.Empty);
                        XElement after = root.Element(R.Ns + "ReportParametersLayout") ?? root.Element(R.Ns + "ReportParameters") ?? root.Element(R.Ns + "ReportSections");
                        if (after != null)
                        {
                            after.AddAfterSelf(code);
                        }
                        else
                        {
                            root.Add(code);
                        }
                    }
                    code.Value = code.Value.TrimEnd() + Environment.NewLine + Environment.NewLine + "    ' AI-assisted (" + (fix.Item ?? "report") + ")" + Environment.NewLine + "    " + fix.Code.Trim() + Environment.NewLine;
                }
            }
            foreach (ItemFix fix in Items.Where(f => For(f.Report, report) && !string.IsNullOrEmpty(f.Item) && !string.IsNullOrEmpty(f.Path) && f.Value != null))
            {
                if (!named.TryGetValue(fix.Item, out XElement item))
                {
                    Log.Add(report + " / " + fix.Item + ": not found, " + fix.Path + " not set");
                    continue;
                }
                XElement target = item;
                foreach (string step in fix.Path.Split('/').Where(s => s.Length > 0))
                {
                    XElement next = target.Element(R.Ns + step);
                    if (next == null)
                    {
                        next = R.E(step);
                        target.Add(next);
                    }
                    target = next;
                }
                target.Value = fix.Value;
                applied++;
                Log.Add(report + " / " + fix.Item + ": " + fix.Path + " = " + fix.Value);
            }
            return applied;
        }

        /// <summary>Notes the AI-assisted translations in the mapping ledger.</summary>
        public void Note(Ledger ledger)
        {
            foreach (LedgerEntry entry in ledger.Entries)
            {
                FormulaFix fix = entry.Element == "FormulaField"
                    ? Formulas.FirstOrDefault(f => For(f.Report, entry.Report) && string.Equals(f.Name?.Trim().TrimStart('{', '@').TrimEnd('}'), entry.Name, StringComparison.OrdinalIgnoreCase))
                    : entry.Element == "CustomFunction" ? CustomFunctions.FirstOrDefault(f => For(f.Report, entry.Report) && string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (fix == null || entry.Status != MapStatus.Mapped || (entry.Note != null && entry.Note.StartsWith("AI-assisted", StringComparison.Ordinal)))
                {
                    continue;
                }
                if (fix.Exact)
                {
                    entry.Note = "AI-assisted translation (checked by the converter): " + entry.Note;
                }
                else
                {
                    entry.Status = MapStatus.Approximated;
                    entry.Note = "AI-assisted translation, approximate (checked by the converter): " + (fix.Note ?? "not exactly Crystal's result") + "; " + entry.Note;
                }
            }
        }
    }
}
