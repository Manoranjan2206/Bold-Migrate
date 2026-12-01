using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Recovers cross-tab definitions, which neither public Crystal API exposes (the RAS cross-tab object has its
    /// definition members stubbed out as reserved0..9, the Engine object has none):
    /// <list type="bullet">
    /// <item>the legacy print engine (crpe32.dll) gives the number of row and column groups, their sort order and each
    /// summary's field and operation;</item>
    /// <item>rendering the report once from in-memory placeholder rows, where every field holds a value unique to it, and
    /// exporting to Crystal XML shows which field each row and column header prints.</item>
    /// </list>
    /// No database is contacted. The work runs in a child process (the print engine needs an STA thread and native code is
    /// kept away from the extractor) and is written to &lt;name&gt;.crosstabs.xml, which the XML export merges into the
    /// cross-tab report items.
    /// </summary>
    internal static class CrossTabRecovery
    {
        public const string ChildSwitch = "--recover-crosstabs";

        /// <summary>Runs the recovery for one report in a child process. Returns the result file, or null.</summary>
        public static string Run(string rptPath, string baseName, List<string> errors)
        {
            string output = baseName + ".crosstabs.xml";
            try
            {
                string exe = RecoveryHost.Executable;
                var start = new ProcessStartInfo(exe, ChildSwitch + " \"" + rptPath + "\" \"" + output + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (Process process = Process.Start(start))
                {
                    string stdout = process.StandardOutput.ReadToEnd();
                    string stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(600000))
                    {
                        process.Kill();
                        errors.Add("cross-tab recovery timed out");
                        return null;
                    }
                    foreach (string line in (stdout + stderr).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("!", StringComparison.Ordinal)))
                    {
                        errors.Add("cross-tab recovery: " + line.Substring(1).Trim());
                    }
                    if (process.ExitCode != 0 && !File.Exists(output))
                    {
                        errors.Add("cross-tab recovery failed (exit " + process.ExitCode + ")");
                        return null;
                    }
                }
                return File.Exists(output) ? output : null;
            }
            catch (Exception ex)
            {
                errors.Add("cross-tab recovery: " + ex.Message);
                return null;
            }
        }

        // ----- Child process -------------------------------------------------------------------------------------------

        internal sealed class CrossTab
        {
            public string Report;   // "(main)" or the subreport name
            public string Name;
            public string SubreportObject; // name of the subreport object in the main report, for subreport cross tabs
            public List<XElement> RowGroups = new List<XElement>();
            public List<XElement> ColumnGroups = new List<XElement>();
            public List<XElement> Summaries = new List<XElement>();
            public List<string> Notes = new List<string>();
            public bool EngineRead;     // the print engine gave the groups (their number is then known)
            public bool Resolved;       // matched to a cross tab of the placeholder render
            public XElement Layout;     // how it prints (totals, labels), read from Crystal's XML export; null: not printed
            public double Width, Height; // the design size in twips: one row and one column of each kind
            public List<XElement> Kinds = new List<XElement>(); // Row, Column and Cell kinds measured from the HTML export
            public XElement Grid = new XElement("Grid");        // cell margins and corner lines measured from the HTML export
        }

        /// <summary>Entry point of the child process: <c>--recover-crosstabs &lt;rpt&gt; &lt;out.xml&gt;</c>.</summary>
        public static int Child(string rptPath, string outputPath)
        {
            CrystalRuntime runtime = CrystalRuntime.TryLoad(null, out string error);
            if (runtime == null)
            {
                Console.WriteLine("! " + error);
                return 2;
            }
            runtime.LoadAllAssemblies();

            List<CrossTab> crossTabs;
            string saved = null;
            dynamic doc = runtime.CreateReportDocument();
            try
            {
                doc.Load(rptPath);
                crossTabs = FindCrossTabs(doc);
                if (crossTabs.Count == 0)
                {
                    return 0;
                }
                if ((bool)doc.HasSavedData)
                {
                    // The records saved in the .rpt print the cross tabs exactly as Crystal lays them out.
                    try { saved = Export(runtime, doc); }
                    catch (Exception ex) { Console.WriteLine("! saved-data export: " + Message(ex)); }
                }
            }
            finally
            {
                try { doc.Close(); } catch (Exception) { }
            }

            try
            {
                ReadPrintEngine(rptPath, crossTabs);
            }
            catch (Exception ex)
            {
                Console.WriteLine("! print engine: " + Message(ex));
            }

            // The print engine names every group's field; the placeholder render is the fallback for one it does not,
            // and shows the layout when the .rpt has no saved records. It prints one value per group, so one row and
            // one column of each kind: Crystal's HTML export of it shows each kind's size, fonts and alignment.
            bool needFields = crossTabs.Any(c => !c.EngineRead || c.RowGroups.Concat(c.ColumnGroups).Any(g => g.Attribute("field") == null));
            string placeholder = null, html = null;
            var sentinels = new Dictionary<string, string>(StringComparer.Ordinal);
            doc = runtime.CreateReportDocument();
            try
            {
                doc.Load(rptPath);
                placeholder = RenderWithPlaceholders(runtime, doc, sentinels);
                try { html = ExportHtml(runtime, doc); }
                catch (Exception ex) { crossTabs.ForEach(c => c.Notes.Add("sizes and fonts not measured: the HTML export failed: " + Message(ex))); }
            }
            catch (Exception ex)
            {
                if (needFields || saved == null)
                {
                    Console.WriteLine("! placeholder render: " + Message(ex));
                }
                crossTabs.ForEach(c => c.Notes.Add("sizes and fonts not measured: the placeholder render failed: " + Message(ex)));
            }
            finally
            {
                try { doc.Close(); } catch (Exception) { }
            }
            if (placeholder != null && needFields)
            {
                ReadHeaders(placeholder, crossTabs, sentinels);
            }
            foreach (string exported in new[] { saved, placeholder }.Where(x => x != null))
            {
                ReadLayouts(exported, crossTabs);
            }
            if (placeholder != null && html != null)
            {
                Measure(placeholder, html, crossTabs);
            }

            var root = new XElement("CrossTabs");
            foreach (CrossTab ct in crossTabs)
            {
                root.Add(new XElement("CrossTab",
                    new XAttribute("report", ct.Report), new XAttribute("name", ct.Name), ct.Layout?.Attributes(), ct.Grid.Attributes(),
                    ct.RowGroups, ct.ColumnGroups, ct.Summaries, ct.Kinds,
                    ct.Notes.Select(n => new XElement("Note", n))));
            }
            new XDocument(root).Save(outputPath);
            return 0;
        }

        static string Message(Exception ex) => (ex.InnerException ?? ex).Message;

        static List<CrossTab> FindCrossTabs(dynamic doc)
        {
            var result = new List<CrossTab>();
            var subreportObjects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (dynamic o in doc.ReportDefinition.ReportObjects)
            {
                string kind = o.Kind.ToString();
                if (kind == "CrossTabObject")
                {
                    result.Add(new CrossTab { Report = "(main)", Name = o.Name, Width = o.Width, Height = o.Height });
                }
                else if (kind == "SubreportObject")
                {
                    subreportObjects[(string)o.SubreportName] = (string)o.Name;
                }
            }
            foreach (dynamic sub in doc.Subreports)
            {
                string subName = sub.Name;
                foreach (dynamic o in sub.ReportDefinition.ReportObjects)
                {
                    if (o.Kind.ToString() == "CrossTabObject")
                    {
                        subreportObjects.TryGetValue(subName, out string objectName);
                        result.Add(new CrossTab { Report = subName, Name = o.Name, SubreportObject = objectName, Width = o.Width, Height = o.Height });
                    }
                }
            }
            return result;
        }

        // ----- Placeholder render ----------------------------------------------------------------------------------------

        static string RenderWithPlaceholders(CrystalRuntime runtime, dynamic doc, Dictionary<string, string> sentinels)
        {
            int counter = 100;
            void Fill(dynamic report)
            {
                foreach (dynamic table in report.Database.Tables)
                {
#pragma warning disable CA2000 // handed to the report with SetDataSource and read until the report is closed
                    var data = new DataTable((string)table.Name);
#pragma warning restore CA2000
                    var row = new List<object>();
                    foreach (dynamic field in table.Fields)
                    {
                        int id = ++counter;
                        string reference = "{" + (string)table.Name + "." + (string)field.Name + "}";
                        string kind = field.ValueType.ToString();
                        Type type;
                        object value;
                        if (kind.Contains("Int"))
                        {
                            type = typeof(int); value = id;
                            sentinels[id.ToString(CultureInfo.InvariantCulture)] = reference;
                        }
                        else if (kind.Contains("Number") || kind.Contains("Currency"))
                        {
                            type = typeof(double); value = (double)id;
                            sentinels[id.ToString(CultureInfo.InvariantCulture)] = reference;
                        }
                        else if (kind.Contains("Boolean"))
                        {
                            type = typeof(bool); value = true;
                        }
                        else if (kind.Contains("Date") || kind.Contains("Time"))
                        {
                            // The year identifies the field, whatever date grouping or format shows it.
                            type = typeof(DateTime); value = new DateTime(1000 + id, 1, 15);
                            sentinels["year:" + (1000 + id).ToString(CultureInfo.InvariantCulture)] = reference;
                        }
                        else
                        {
                            type = typeof(string); value = "#(" + id.ToString(CultureInfo.InvariantCulture) + ")#";
                            sentinels[(string)value] = reference;
                        }
                        data.Columns.Add((string)field.Name, type);
                        row.Add(value);
                    }
                    data.Rows.Add(row.ToArray());
                    table.SetDataSource(data);
                }
                try { report.RecordSelectionFormula = string.Empty; } catch (Exception) { }
                try { report.DataDefinition.GroupSelectionFormula = string.Empty; } catch (Exception) { }
                // Show every section and object, so cross tabs in suppressed sections print too.
                foreach (dynamic section in report.ReportDefinition.Sections)
                {
                    try { section.SectionFormat.EnableSuppress = false; } catch (Exception) { }
                }
                foreach (dynamic o in report.ReportDefinition.ReportObjects)
                {
                    try { o.ObjectFormat.EnableSuppress = false; } catch (Exception) { }
                }
            }

            Fill(doc);
            foreach (dynamic sub in doc.Subreports)
            {
                Fill(sub);
            }

            foreach (dynamic p in doc.DataDefinition.ParameterFields)
            {
                if (!string.IsNullOrEmpty((string)p.ReportName))
                {
                    continue;
                }
                string kind = p.ParameterValueKind.ToString();
                object value = kind.Contains("Date") ? (object)DateTime.Today
                    : kind.Contains("Number") || kind.Contains("Currency") ? 1
                    : kind.Contains("Boolean") ? (object)true
                    : "x";
                try
                {
                    if (p.DefaultValues.Count > 0)
                    {
                        value = p.DefaultValues[0].Value;
                    }
                }
                catch (Exception) { }
                try { doc.SetParameterValue((string)p.Name, value); }
                catch (Exception ex) { Console.WriteLine("! parameter " + (string)p.Name + ": " + Message(ex)); }
            }

            return Export(runtime, doc);
        }

        /// <summary>The report exported to Crystal XML.</summary>
        static string Export(CrystalRuntime runtime, dynamic doc)
        {
            Type formatType = runtime.Assemblies.Select(a => a.GetType("CrystalDecisions.Shared.ExportFormatType")).First(t => t != null);
            object xml = Enum.Parse(formatType, "Xml");
            using (Stream stream = doc.ExportToStream((dynamic)xml))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// The report exported to HTML 4.0 (it exports to disk only): every cross-tab cell is a div whose id holds its
        /// grid row and column and its position in twips, with its font class and alignment.
        /// </summary>
        static string ExportHtml(CrystalRuntime runtime, dynamic doc)
        {
            Type Shared(string name) => runtime.Assemblies.Select(a => a.GetType("CrystalDecisions.Shared." + name)).First(t => t != null);
            string folder = Path.Combine(Path.GetTempPath(), "rpttordl-crosstab-" + Guid.NewGuid().ToString("N"));
            try
            {
                dynamic html = Activator.CreateInstance(Shared("HTMLFormatOptions"));
                html.HTMLBaseFolderName = folder;
                html.HTMLFileName = "crosstab.htm";
                html.HTMLEnableSeparatedPages = false;
                html.HTMLHasPageNavigator = false;
                html.UsePageRange = false;
                dynamic options = doc.ExportOptions;
                options.ExportDestinationType = (dynamic)Enum.Parse(Shared("ExportDestinationType"), "DiskFile");
                options.ExportFormatType = (dynamic)Enum.Parse(Shared("ExportFormatType"), "HTML40");
                options.ExportFormatOptions = html;
                doc.Export();
                string file = Directory.GetFiles(folder, "*.htm*", SearchOption.AllDirectories).FirstOrDefault();
                return file == null ? null : File.ReadAllText(file);
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        // ----- Sizes, fonts and grid from Crystal's HTML export ------------------------------------------------------

        const double TwipsPerPixel = 15; // the HTML export is laid out at 96 dpi

        sealed class HtmlCell
        {
            public int Row, Column;
            public double X, Y;        // twips from the cross tab's top left (the div id)
            public double Left, Top;   // pixels on the page (the div style)
            public string Scope;       // "col" or "row" for a header cell, null for a summary cell
            public string Align;       // the div's text-align, else left
            public Dictionary<string, string> Font;
            public string Text;
        }

        /// <summary>
        /// Measures each cross tab from the placeholder render, which prints one row and one column of each kind: the
        /// body rows and columns by level (the number of groups that fix them: all for values, none for the grand total),
        /// the header column of each row group and the header row of each column group, each summary's font and
        /// alignment per cell kind, the headers' and total labels' fonts and alignment, the cell margins, and whether
        /// the corner has grid lines. A cross tab the first page does not show whole is not measured.
        /// </summary>
        internal static void Measure(string exportedXml, string html, List<CrossTab> crossTabs)
        {
            XDocument xml;
            try
            {
                xml = XDocument.Parse(exportedXml);
            }
            catch (System.Xml.XmlException ex)
            {
                Console.WriteLine("! measure: " + ex.Message);
                return;
            }
            var fonts = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, @"\.(fc[\w-]+)\s*\{([^}]*)\}"))
            {
                fonts[m.Groups[1].Value] = Css(m.Groups[2].Value);
            }
            foreach (CrossTab ct in crossTabs)
            {
                // shortcut: the HTML export names cells by the cross tab's name only; same-named cross tabs (main report
                // and a subreport) are not measured until the export is found to tell them apart.
                XElement printed = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "CrossTab" && (string)e.Attribute("Name") == ct.Name);
                if (crossTabs.Count(c => c.Name == ct.Name) > 1 || printed == null)
                {
                    continue;
                }
                string problem;
                try
                {
                    problem = Measure(ct, Levels(printed, "Row"), Levels(printed, "Column"), Cells(html, ct.Name, fonts, out List<(bool vertical, double x, double y)> lines), lines);
                }
                catch (Exception ex) when (ex is KeyNotFoundException || ex is ArgumentException || ex is FormatException || ex is OverflowException || ex is InvalidOperationException)
                {
                    problem = "the HTML export could not be read: " + ex.Message; // the definition recovered so far stays
                }
                if (problem != null)
                {
                    ct.Kinds.Clear();
                    ct.Notes.Add("sizes and fonts not measured: " + problem);
                }
            }
        }

        /// <summary>Body row or column numbers of Crystal's XML export by level: the number of groups enclosing the total element, minus one.</summary>
        static Dictionary<int, int> Levels(XElement crossTab, string axis)
        {
            var levels = new Dictionary<int, int>();
            XElement container = crossTab.Elements().FirstOrDefault(e => e.Name.LocalName == axis + "Groups");
            foreach (XElement total in container?.Descendants().Where(e => e.Name.LocalName == axis + "Total") ?? Enumerable.Empty<XElement>())
            {
                int? number = (int?)total.Attribute(axis + "Number");
                if (number.HasValue)
                {
                    levels[number.Value] = total.Ancestors().TakeWhile(a => a != container).Count(a => a.Name.LocalName == axis + "Group") - 1;
                }
            }
            return levels;
        }

        /// <summary>CSS declarations ("name:value;...") by name; the first one of a name wins.</summary>
        static Dictionary<string, string> Css(string declarations)
        {
            var css = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string declaration in declarations.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                string name = colon > 0 ? declaration.Substring(0, colon).Trim().ToLowerInvariant() : null;
                if (name != null && !css.ContainsKey(name))
                {
                    css[name] = declaration.Substring(colon + 1).Trim().Trim('"', '\'');
                }
            }
            return css;
        }

        /// <summary>
        /// The cells of the first page segment of one cross tab (div ids "name-row-column-x-y"), with the grid lines drawn
        /// after them. Header cells sit in th elements with a scope, summary cells in td elements.
        /// </summary>
        static List<HtmlCell> Cells(string html, string name, Dictionary<string, Dictionary<string, string>> fonts, out List<(bool vertical, double x, double y)> lines)
        {
            lines = new List<(bool vertical, double x, double y)>();
            var cells = new List<HtmlCell>();
            int start = html.IndexOf("<div id=\"" + name + "\"", StringComparison.Ordinal);
            if (start < 0)
            {
                return cells;
            }
            var token = new System.Text.RegularExpressions.Regex(
                @"<t(?<cell>[hd])\b(?<attributes>[^>]*)>|<div id=""(?<id>[^""]*)""(?<attributes>[^>]*)>(?<body>.*?)</div>|<div id style=""(?<line>[^""]*)""",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            var id = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(name) + @"-(\d+)-(\d+)-(\d+)-(\d+)$");
            string scope = null;
            for (System.Text.RegularExpressions.Match m = token.Match(html, start); m.Success; m = m.NextMatch())
            {
                if (m.Groups["cell"].Success)
                {
                    scope = m.Groups["cell"].Value == "d" ? null : Attribute(m.Groups["attributes"].Value, "scope");
                }
                else if (m.Groups["line"].Success)
                {
                    Dictionary<string, string> style = Css(m.Groups["line"].Value);
                    if (cells.Count > 0 && (style.ContainsKey("border-left-width") || style.ContainsKey("border-top-width")))
                    {
                        lines.Add((style.ContainsKey("border-left-width"), Pixels(style, "left"), Pixels(style, "top")));
                    }
                }
                else if (m.Groups["id"].Value == name)
                {
                    if (cells.Count > 0)
                    {
                        break; // the next page segment
                    }
                }
                else
                {
                    System.Text.RegularExpressions.Match cell = id.Match(m.Groups["id"].Value);
                    if (!cell.Success)
                    {
                        if (cells.Count > 0 && m.Groups["id"].Value.Length > 0)
                        {
                            break; // the next object
                        }
                        continue;
                    }
                    Dictionary<string, string> style = Css(Attribute(m.Groups["attributes"].Value, "style") ?? string.Empty);
                    string body = m.Groups["body"].Value;
                    System.Text.RegularExpressions.Match span = System.Text.RegularExpressions.Regex.Match(body, @"class=""(fc[\w-]+)""[^>]*>(.*?)</span>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    cells.Add(new HtmlCell
                    {
                        Row = int.Parse(cell.Groups[1].Value, CultureInfo.InvariantCulture),
                        Column = int.Parse(cell.Groups[2].Value, CultureInfo.InvariantCulture),
                        X = double.Parse(cell.Groups[3].Value, CultureInfo.InvariantCulture),
                        Y = double.Parse(cell.Groups[4].Value, CultureInfo.InvariantCulture),
                        Left = Pixels(style, "left"),
                        Top = Pixels(style, "top"),
                        Scope = scope,
                        Align = style.TryGetValue("text-align", out string align) ? align : "left",
                        Font = span.Success && fonts.TryGetValue(span.Groups[1].Value, out var font) ? font : null,
                        Text = span.Success ? System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(span.Groups[2].Value, "<[^>]*>", string.Empty)).Trim() : null,
                    });
                }
            }
            return cells;
        }

        static string Attribute(string attributes, string name)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(attributes, @"\b" + name + @"=""([^""]*)""");
            return m.Success ? m.Groups[1].Value : null;
        }

        static double Pixels(Dictionary<string, string> style, string key) =>
            style.TryGetValue(key, out string value) && double.TryParse(value.Replace("px", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out double px) ? px : 0;

        /// <summary>One cross tab's kinds from its cells; returns why it could not be measured, or null.</summary>
        static string Measure(CrossTab ct, Dictionary<int, int> rowLevels, Dictionary<int, int> columnLevels, List<HtmlCell> cells, List<(bool vertical, double x, double y)> lines)
        {
            List<HtmlCell> body = cells.Where(c => c.Scope == null).ToList();
            List<int> bodyRows = body.Select(c => c.Row).Distinct().OrderBy(r => r).ToList();
            List<int> bodyColumns = body.Select(c => c.Column).Distinct().OrderBy(c => c).ToList();
            if (body.Count == 0 || bodyRows.Count != rowLevels.Count || bodyColumns.Count != columnLevels.Count)
            {
                return "the HTML export's first page does not show the whole placeholder cross tab";
            }
            List<int> headerColumns = cells.Where(c => c.Scope == "row").Select(c => c.Column).Distinct().OrderBy(c => c).ToList();
            List<int> headerRows = cells.Where(c => c.Scope == "col").Select(c => c.Row).Distinct().OrderBy(r => r).ToList();
            if (headerColumns.Count != ct.RowGroups.Count || headerRows.Count != ct.ColumnGroups.Count)
            {
                return "the header rows and columns do not match the groups (summary labels or a missing group)";
            }

            // A row or column's text starts one cell margin inside it; its size runs to the next one's text, the last
            // one's to the cross tab's design size, which holds exactly one row and one column of each kind.
            Dictionary<int, double> Sizes(IEnumerable<(int index, double at)> starts, double total, out double margin)
            {
                var at = starts.GroupBy(s => s.index).ToDictionary(g => g.Key, g => g.Min(s => s.at));
                List<int> order = at.Keys.OrderBy(k => k).ToList();
                margin = at[order[0]];
                var sizes = new Dictionary<int, double>();
                for (int i = 0; i < order.Count; i++)
                {
                    sizes[order[i]] = i + 1 < order.Count ? at[order[i + 1]] - at[order[i]] : total - (at[order[i]] - margin);
                }
                return sizes;
            }
            Dictionary<int, double> widths = Sizes(cells.Select(c => (c.Column, c.X)), ct.Width, out double marginX);
            Dictionary<int, double> heights = Sizes(cells.Select(c => (c.Row, c.Y)), ct.Height, out double marginY);
            if (widths.Values.Concat(heights.Values).Any(s => s <= 0))
            {
                return "a row or column measured no height or width";
            }
            ct.Grid.SetAttributeValue("marginX", Twips(marginX));
            ct.Grid.SetAttributeValue("marginY", Twips(marginY));

            int RowLevel(int row) => rowLevels[bodyRows.IndexOf(row)];
            int ColumnLevel(int column) => columnLevels[bodyColumns.IndexOf(column)];
            for (int k = 0; k < headerColumns.Count; k++)
            {
                ct.RowGroups[k].SetAttributeValue("size", Twips(widths[headerColumns[k]]));
            }
            for (int k = 0; k < headerRows.Count; k++)
            {
                ct.ColumnGroups[k].SetAttributeValue("size", Twips(heights[headerRows[k]]));
            }
            var rowKinds = bodyRows.GroupBy(RowLevel).ToDictionary(g => g.Key, g => new XElement("Row", new XAttribute("level", g.Key), new XAttribute("size", Twips(heights[g.First()]))));
            var columnKinds = bodyColumns.GroupBy(ColumnLevel).ToDictionary(g => g.Key, g => new XElement("Column", new XAttribute("level", g.Key), new XAttribute("size", Twips(widths[g.First()]))));

            // Header cells: a row header in column k of a body row at level L is group k's value (k < L) or the total
            // label of level L (k == L); column headers likewise.
            foreach (HtmlCell cell in cells.Where(c => c.Scope != null))
            {
                bool row = cell.Scope == "row";
                int level = row ? (bodyRows.Contains(cell.Row) ? RowLevel(cell.Row) : -1) : (bodyColumns.Contains(cell.Column) ? ColumnLevel(cell.Column) : -1);
                int k = row ? headerColumns.IndexOf(cell.Column) : headerRows.IndexOf(cell.Row);
                if (level < 0 || k < 0)
                {
                    continue;
                }
                XElement target = k < level ? (row ? ct.RowGroups : ct.ColumnGroups)[k] : k == level ? (row ? rowKinds : columnKinds)[level] : null;
                if (target != null && target.Attribute("align") == null)
                {
                    if (k == level)
                    {
                        target.SetAttributeValue("label", cell.Text ?? string.Empty);
                    }
                    Describe(target, cell);
                }
            }
            ct.Kinds.AddRange(rowKinds.OrderByDescending(k => k.Key).Select(k => k.Value));
            ct.Kinds.AddRange(columnKinds.OrderByDescending(k => k.Key).Select(k => k.Value));

            // Summary cells: one div per summary, in summary order (top to bottom, then left to right).
            foreach (var kind in body.GroupBy(c => (row: RowLevel(c.Row), column: ColumnLevel(c.Column))).OrderByDescending(g => g.Key.row).ThenByDescending(g => g.Key.column))
            {
                var first = kind.First();
                List<HtmlCell> values = kind.Where(c => c.Row == first.Row && c.Column == first.Column).OrderBy(c => c.Y).ThenBy(c => c.X).ToList();
                for (int i = 0; i < values.Count; i++)
                {
                    var element = new XElement("Cell", new XAttribute("row", kind.Key.row), new XAttribute("column", kind.Key.column), new XAttribute("summary", i));
                    Describe(element, values[i]);
                    ct.Kinds.Add(element);
                }
            }

            // Grid lines inside the corner (left of the row headers' right edge, above the column headers' bottom edge).
            if (headerColumns.Count > 0 && headerRows.Count > 0 && lines.Count > 0)
            {
                HtmlCell any = cells[0];
                double cornerRight = any.Left - any.X / TwipsPerPixel + (widths.Where(w => headerColumns.Contains(w.Key)).Sum(w => w.Value)) / TwipsPerPixel;
                double cornerBottom = any.Top - any.Y / TwipsPerPixel + (heights.Where(h => headerRows.Contains(h.Key)).Sum(h => h.Value)) / TwipsPerPixel;
                bool corner = lines.Any(l => l.x < cornerRight - 1 && l.y < cornerBottom - 1);
                ct.Grid.SetAttributeValue("cornerLines", corner ? "true" : "false");
            }
            return null;
        }

        /// <summary>A cell's font (family, size in points, bold, italic, underline, strike-out, colour) and alignment.</summary>
        static void Describe(XElement element, HtmlCell cell)
        {
            if (cell.Font != null)
            {
                string Get(string key) => cell.Font.TryGetValue(key, out string v) ? v : null;
                string size = Get("font-size");
                string weight = Get("font-weight") ?? "normal";
                string decoration = Get("text-decoration") ?? string.Empty;
                element.SetAttributeValue("fontFamily", Get("font-family"));
                element.SetAttributeValue("fontSize", size?.EndsWith("pt", StringComparison.Ordinal) == true ? size.Substring(0, size.Length - 2) : null);
                element.SetAttributeValue("bold", weight == "bold" || (int.TryParse(weight, out int w) && w >= 600) ? "true" : "false");
                element.SetAttributeValue("italic", Get("font-style") == "italic" ? "true" : "false");
                element.SetAttributeValue("underline", decoration.Contains("underline") ? "true" : "false");
                element.SetAttributeValue("strikeout", decoration.Contains("line-through") ? "true" : "false");
                element.SetAttributeValue("color", Get("color"));
            }
            element.SetAttributeValue("align", cell.Align);
        }

        static string Twips(double twips) => Math.Round(twips).ToString(CultureInfo.InvariantCulture);

        // ----- Layout from Crystal's XML export ------------------------------------------------------------------------

        static void ReadLayouts(string exported, List<CrossTab> crossTabs)
        {
            XDocument xml;
            try
            {
                xml = XDocument.Parse(exported);
            }
            catch (System.Xml.XmlException ex)
            {
                Console.WriteLine("! layout: " + ex.Message);
                return;
            }
            foreach (XElement element in xml.Descendants().Where(e => e.Name.LocalName == "CrossTab"))
            {
                string name = (string)element.Attribute("Name");
                string subreportObject = element.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Subreport")?.Attribute("Name")?.Value;
                CrossTab ct = crossTabs.FirstOrDefault(c => c.Name == name && string.Equals(c.SubreportObject, subreportObject, StringComparison.OrdinalIgnoreCase) && c.Layout == null);
                if (ct != null)
                {
                    ReadLayout(element, ct);
                }
            }
        }

        /// <summary>
        /// How one printed cross tab is laid out: where the grand totals and each group's subtotals print (before or after
        /// the group's values, or not at all), the total label, the summary labels and whether the summaries sit side by
        /// side, each summary's number format and, for a percentage, what it is a percentage of, and a date group's header
        /// format.
        /// </summary>
        static void ReadLayout(XElement crossTab, CrossTab ct)
        {
            ct.Layout = new XElement("Layout");
            int grandRow = Axis(crossTab, "Row", ct.RowGroups, ct);
            int grandColumn = Axis(crossTab, "Column", ct.ColumnGroups, ct);

            XElement labels = crossTab.Elements().FirstOrDefault(e => e.Name.LocalName == "SummaryFieldLabels");
            if (labels != null && labels.HasElements)
            {
                bool byColumn = labels.Elements().First().Attribute("ColumnNumber") != null;
                ct.Layout.SetAttributeValue("summaryLabels", byColumn ? "horizontal" : "vertical");
            }

            var cells = crossTab.Elements().Where(e => e.Name.LocalName == "Cells").Elements()
                .SelectMany(cell => cell.Elements().Select(v => (row: (int?)cell.Attribute("RowNumber") ?? -1, column: (int?)cell.Attribute("ColumnNumber") ?? -1,
                    index: (int?)v.Attribute("Index") ?? 0, text: v.Elements().FirstOrDefault(e => e.Name.LocalName == "FormattedValue")?.Value?.Trim(),
                    value: Number(v.Elements().FirstOrDefault(e => e.Name.LocalName == "Value")?.Value))))
                .Where(c => !string.IsNullOrEmpty(c.text)).ToList();
            for (int i = 0; i < ct.Summaries.Count; i++)
            {
                XElement summary = ct.Summaries[i];
                string label = labels?.Elements().FirstOrDefault(l => (int?)l.Attribute("Index") == i)?.Value;
                if (!string.IsNullOrEmpty(label))
                {
                    summary.SetAttributeValue("label", label);
                }
                var mine = cells.Where(c => c.index == i).ToList();
                var sample = mine.Where(c => c.value.HasValue).OrderByDescending(c => Math.Abs(c.value.Value)).FirstOrDefault();
                if (sample.text == null)
                {
                    continue;
                }
                string format = NumberFormat(sample.text, sample.value.Value);
                if (format != null)
                {
                    summary.SetAttributeValue("format", format);
                }
                if (sample.text.EndsWith("%", StringComparison.Ordinal))
                {
                    // A percentage of the column total is 100 in the grand total row; of the row total, in the grand total column.
                    bool Hundred(IEnumerable<double?> values) => values.Any() && values.All(v => v.HasValue && Math.Abs(v.Value - 100) < 0.01);
                    string of = grandRow >= 0 && Hundred(mine.Where(c => c.row == grandRow).Select(c => c.value)) ? "column"
                        : grandColumn >= 0 && Hundred(mine.Where(c => c.column == grandColumn).Select(c => c.value)) ? "row"
                        : "column";
                    summary.SetAttributeValue("percentOf", of);
                }
            }
        }

        /// <summary>
        /// One axis: the nesting of the group elements along the first path, innermost holding the last group's values;
        /// each enclosing level holds the subtotal of the group above it, the outermost the grand total. Returns the grand
        /// total's row or column number, or -1.
        /// </summary>
        static int Axis(XElement crossTab, string axis, List<XElement> groups, CrossTab ct)
        {
            XElement container = crossTab.Elements().FirstOrDefault(e => e.Name.LocalName == axis + "Groups");
            var path = new List<XElement>();
            for (XElement level = container?.Elements().FirstOrDefault(e => e.Name.LocalName == axis + "Group"); level != null;
                 level = level.Elements().FirstOrDefault(e => e.Name.LocalName == axis + "Group"))
            {
                path.Add(level);
            }
            if (path.Count == 0)
            {
                return -1;
            }
            string totalName = axis + "Total", numberName = axis + "Number";
            int grand = -1;
            int n = groups.Count;
            if (n > 0)
            {
                Header(groups[n - 1], path[path.Count - 1].Elements().FirstOrDefault(e => e.Name.LocalName == totalName)?.Value);
            }
            // Without groups the only level holds the grand total; otherwise level j up from the innermost holds the
            // subtotal of group n-1-j, and group -1 is the grand total.
            for (int j = n == 0 ? 0 : 1; j < path.Count; j++)
            {
                XElement wrapper = path[path.Count - 1 - j];
                var children = wrapper.Elements().ToList();
                int total = children.FindIndex(e => e.Name.LocalName == totalName);
                int inner = children.FindIndex(e => e.Name.LocalName == axis + "Group");
                string position = total < 0 ? "none" : inner < 0 || total < inner ? "before" : "after";
                int g = n - 1 - j;
                if (g == -1)
                {
                    ct.Layout.SetAttributeValue(axis.ToLowerInvariant() + "GrandTotal", position);
                    if (total >= 0)
                    {
                        ct.Layout.SetAttributeValue(axis.ToLowerInvariant() + "TotalLabel", children[total].Value.Trim());
                        grand = (int?)children[total].Attribute(numberName) ?? -1;
                    }
                    break;
                }
                if (g >= 0)
                {
                    groups[g].SetAttributeValue("subtotal", position);
                    if (total >= 0)
                    {
                        Header(groups[g], children[total].Value);
                    }
                }
            }
            return grand;
        }

        /// <summary>A group's header format: a date group's, found by reading its printed header back with the usual formats; a number group's, from its printed digits.</summary>
        static void Header(XElement group, string printed)
        {
            printed = printed?.Trim();
            if (string.IsNullOrEmpty(printed) || group.Attribute("headerFormat") != null)
            {
                return;
            }
            if (group.Attribute("dateCondition") == null)
            {
                // A number group's header shows the field's number format; from 1000 up the thousands separator shows too.
                if (double.TryParse(printed, NumberStyles.Number, CultureInfo.CurrentCulture, out double number) && Math.Abs(number) >= 1000)
                {
                    group.SetAttributeValue("headerFormat", NumberFormat(printed, number));
                }
                return;
            }
            string[] candidates =
            {
                "M/yyyy", "MM/yyyy", "MMM", "MMMM", "MMM yyyy", "MMMM yyyy", "MMM-yy", "yyyy", "M/d/yyyy", "MM/dd/yyyy", "d/M/yyyy",
                "dd/MM/yyyy", "M/d/yy", "yyyy-MM-dd", "dd.MM.yyyy", "d MMM yyyy", "MMMM d, yyyy", "dddd, MMMM d, yyyy",
                "h tt", "h:mm tt", "h:mm:ss tt", "H:mm", "H:mm:ss", "M/d/yyyy h:mm:ss tt", "tt",
            };
            foreach (CultureInfo culture in new[] { CultureInfo.InvariantCulture, CultureInfo.CurrentCulture })
            {
                string format = candidates.FirstOrDefault(f => DateTime.TryParseExact(printed, f, culture, DateTimeStyles.AllowWhiteSpaces, out _));
                if (format != null)
                {
                    group.SetAttributeValue("headerFormat", format);
                    return;
                }
            }
        }

        static double? Number(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;

        /// <summary>
        /// The .NET format of a printed number: currency symbol or other text before and after it, the thousands separator,
        /// the decimals, a percent sign. Null when the text holds no digits.
        /// </summary>
        internal static string NumberFormat(string printed, double value)
        {
            string text = printed.Trim();
            int first = text.IndexOfAny("0123456789".ToCharArray()), last = text.LastIndexOfAny("0123456789".ToCharArray());
            if (first < 0)
            {
                return null;
            }
            string prefix = text.Substring(0, first).Replace("-", string.Empty).Replace("(", string.Empty);
            string suffix = text.Substring(last + 1).Replace(")", string.Empty);
            string core = text.Substring(first, last - first + 1);
            var separators = core.Where(c => !char.IsDigit(c)).ToList();
            bool thousands = false;
            int decimals = 0;
            if (separators.Count > 0)
            {
                char lastSeparator = separators[separators.Count - 1];
                int after = core.Length - 1 - core.LastIndexOf(lastSeparator);
                if (separators.Distinct().Count() > 1)
                {
                    thousands = true;
                    decimals = after;
                }
                else if (separators.Count > 1)
                {
                    thousands = true;
                }
                else if (after != 3 || Math.Abs(value) < 1000 || Math.Abs(value % 1) > 1e-9)
                {
                    decimals = after;
                }
                else
                {
                    thousands = true;
                }
            }
            string Literal(string s) => s.Length == 0 ? string.Empty : s.Trim() == "%" ? s : s.Any(char.IsLetter) ? "\"" + s + "\"" : s;
            return Literal(prefix) + (thousands ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', decimals) : string.Empty) + Literal(suffix);
        }

        static void ReadHeaders(string exported, List<CrossTab> crossTabs, Dictionary<string, string> sentinels)
        {
            XDocument xml = XDocument.Parse(exported);
            foreach (XElement element in xml.Descendants().Where(e => e.Name.LocalName == "CrossTab"))
            {
                string name = (string)element.Attribute("Name");
                string subreportObject = element.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Subreport")?.Attribute("Name")?.Value;
                CrossTab ct = crossTabs.FirstOrDefault(c => c.Name == name && string.Equals(c.SubreportObject, subreportObject, StringComparison.OrdinalIgnoreCase) && !c.Resolved);
                if (ct == null)
                {
                    continue;
                }
                ct.Resolved = true;
                Resolve(element, "RowGroups", "RowTotal", ct.RowGroups, "RowGroup", sentinels, ct);
                Resolve(element, "ColumnGroups", "ColumnTotal", ct.ColumnGroups, "ColumnGroup", sentinels, ct);
            }
            foreach (CrossTab ct in crossTabs.Where(c => (!c.EngineRead && c.RowGroups.Count + c.ColumnGroups.Count == 0) || c.RowGroups.Concat(c.ColumnGroups).Any(g => g.Attribute("field") == null)))
            {
                ct.Notes.Add("the placeholder render did not print this cross tab, so its group fields are unknown");
            }
        }

        /// <summary>Matches the header values of one axis, outermost group first, to the fields that hold them.</summary>
        static void Resolve(XElement crossTab, string axis, string total, List<XElement> groups, string groupElement, Dictionary<string, string> sentinels, CrossTab ct)
        {
            XElement container = crossTab.Elements().FirstOrDefault(e => e.Name.LocalName == axis);
            if (container == null)
            {
                return;
            }
            // Header values sit in the total elements, nested one level deeper per group; "Total" labels are skipped.
            var values = container.Descendants().Where(e => e.Name.LocalName == total && e.Value.Trim() != "Total")
                .Select(e => (depth: e.Ancestors().TakeWhile(a => a != container).Count(), text: e.Value.Trim()))
                .GroupBy(v => v.depth).OrderBy(g => g.Key).Select(g => g.First().text).ToList();
            for (int i = 0; i < values.Count; i++)
            {
                XElement group = i < groups.Count ? groups[i] : null;
                if (group == null)
                {
                    if (ct.EngineRead)
                    {
                        break; // the print engine counted the groups: a further header value is not a group
                    }
                    group = new XElement(groupElement);
                    groups.Add(group);
                }
                if (group.Attribute("field") != null)
                {
                    continue; // named by the print engine
                }
                string field = Match(values[i], sentinels);
                if (field != null)
                {
                    group.SetAttributeValue("field", field);
                }
                else
                {
                    group.SetAttributeValue("printed", values[i]);
                    ct.Notes.Add(groupElement + " " + (i + 1) + " prints \"" + values[i] + "\", which is not a single field (a formula or a converted value)");
                }
            }
        }

        static string Match(string text, Dictionary<string, string> sentinels)
        {
            if (sentinels.TryGetValue(text, out string field))
            {
                return field;
            }
            string digits = new string(text.Where(char.IsDigit).ToArray());
            if (digits.Length > 0 && sentinels.TryGetValue(digits.TrimStart('0'), out field) && text.Replace(",", "").Replace(".00", "").Trim() == digits)
            {
                return field;
            }
            foreach (string token in text.Split(new[] { '/', '-', ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length == 4 && sentinels.TryGetValue("year:" + token, out field))
                {
                    return field;
                }
            }
            return null;
        }

        // ----- Print engine (crpe32.dll) -------------------------------------------------------------------------------

        const string Pe = "crpe32.dll";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, int model);
        [DllImport(Pe)] static extern short PEOpenEngine();
        [DllImport(Pe)] static extern void PECloseEngine();
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenPrintJobW(string path);
        [DllImport(Pe)] static extern short PEClosePrintJob(short job);
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenSubreportW(short job, string name);
        [DllImport(Pe, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)] static extern IntPtr PEGetObjectByName(short job, [MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport(Pe)] static extern short PEGetNGroupsInCrossTabObject(short job, IntPtr obj, short rowOrColumn);
        [DllImport(Pe)] static extern short PEGetNSummariesInCrossTabObject(short job, IntPtr obj);
        [DllImport(Pe)] static extern short PEGetNthCrossTabGroupOptionsW(short job, IntPtr obj, short rowOrColumn, short n, IntPtr options);
        [DllImport(Pe)] static extern short PEGetNthSummaryInfoInCrossTabObject(short job, IntPtr obj, short n, IntPtr info);

        // Struct sizes the print engine accepts (StructSize is checked).
        // Group options (Unicode form), 1040 bytes: condition WORD at 2, sort direction WORD at 4, the group's field name
        // (UTF-16, 512 characters) at 8 and its background colour (COLORREF) at 1032. The groups are numbered from 1;
        // entry 0 is the grand total, whose colour is the style's grand-total colour.
        // Summary info, 524 bytes: the operation is a WORD at offset 2 and the field name an ANSI string at offset 8.
        const int GroupOptionsSize = 1040;
        const int GroupNameOffset = 8;
        const int GroupColorOffset = 1032;
        const int SummaryInfoSize = 524;

        // Group condition: the field type in the high byte (date 0x02, boolean 0x04, time 0x08, date-time 0x0A), the
        // condition in the low byte. Date and date-time conditions run Daily..Annually (0-7), then BySecond..ByAMPM (8-11).
        static readonly string[] DateConditions =
        {
            "Daily", "Weekly", "BiWeekly", "SemiMonthly", "Monthly", "Quarterly", "SemiAnnually", "Annually",
            "BySecond", "ByMinute", "ByHour", "ByAMPM",
        };

        static string DateCondition(ushort condition)
        {
            int type = condition >> 8, value = condition & 0xFF;
            if (type == 0x08 && value < 4)
            {
                return DateConditions[8 + value]; // a time field: BySecond..ByAMPM from 0
            }
            return (type == 0x02 || type == 0x08 || type == 0x0A) && value < DateConditions.Length ? DateConditions[value] : null;
        }

        static readonly string[] SummaryOperations =
        {
            "Sum", "Average", "SampleVariance", "SampleStandardDeviation", "Maximum", "Minimum", "Count", "PopVariance",
            "PopStandardDeviation", "DistinctCount", "Correlation", "Covariance", "WeightedAverage", "Median", "Percentile",
            "NthLargest", "NthSmallest", "Mode", "NthMostFrequent", "Percentage",
        };

        static readonly string[] SortDirections = { "Descending", "Ascending", "Original", "Specified" };

        static void ReadPrintEngine(string rptPath, List<CrossTab> crossTabs)
        {
            string directory = Path.GetDirectoryName(CrystalRuntime.NativeEngineLocation() ?? string.Empty);
            if (!string.IsNullOrEmpty(directory))
            {
                SetDllDirectory(directory);
            }
            _ = CoInitializeEx(IntPtr.Zero, 2); // S_OK, S_FALSE (already initialised) and RPC_E_CHANGED_MODE all leave the thread usable
            if (PEOpenEngine() == 0)
            {
                Console.WriteLine("! the Crystal print engine did not open");
                return;
            }
            short job = PEOpenPrintJobW(rptPath);
            IntPtr buffer = Marshal.AllocHGlobal(4096);
            try
            {
                foreach (CrossTab ct in crossTabs)
                {
                    short target = ct.Report == "(main)" ? job : PEOpenSubreportW(job, ct.Report);
                    IntPtr obj = target == 0 ? IntPtr.Zero : PEGetObjectByName(target, ct.Name);
                    if (obj == IntPtr.Zero)
                    {
                        ct.Notes.Add("the print engine did not find the cross tab");
                        continue;
                    }
                    for (short axis = 0; axis < 2; axis++)
                    {
                        List<XElement> groups = axis == 0 ? ct.RowGroups : ct.ColumnGroups;
                        short count = PEGetNGroupsInCrossTabObject(target, obj, axis);
                        for (short n = 1; n <= count; n++)
                        {
                            Clear(buffer, GroupOptionsSize);
                            var group = new XElement(axis == 0 ? "RowGroup" : "ColumnGroup");
                            if (PEGetNthCrossTabGroupOptionsW(target, obj, axis, n, buffer) != 0)
                            {
                                string field = Marshal.PtrToStringUni(buffer + GroupNameOffset);
                                if (!string.IsNullOrEmpty(field))
                                {
                                    group.SetAttributeValue("field", field);
                                }
                                int sort = Marshal.ReadInt16(buffer, 4);
                                group.SetAttributeValue("sortDirection", sort >= 0 && sort < SortDirections.Length ? SortDirections[sort] : sort.ToString(CultureInfo.InvariantCulture));
                                ushort condition = (ushort)Marshal.ReadInt16(buffer, 2);
                                string period = DateCondition(condition);
                                if (period != null)
                                {
                                    group.SetAttributeValue("dateCondition", period);
                                }
                                else if ((condition >> 8) == 0x04)
                                {
                                    group.SetAttributeValue("condition", condition.ToString(CultureInfo.InvariantCulture)); // boolean condition
                                }
                                uint color = (uint)Marshal.ReadInt32(buffer, GroupColorOffset);
                                if (color != 0xFFFFFFFF)
                                {
                                    group.SetAttributeValue("backgroundColor", color.ToString(CultureInfo.InvariantCulture));
                                }
                            }
                            groups.Add(group);
                        }
                    }
                    ct.EngineRead = true;
                    short summaries = PEGetNSummariesInCrossTabObject(target, obj);
                    for (short n = 0; n < summaries; n++)
                    {
                        Clear(buffer, SummaryInfoSize);
                        if (PEGetNthSummaryInfoInCrossTabObject(target, obj, n, buffer) == 0)
                        {
                            continue;
                        }
                        int operation = Marshal.ReadInt16(buffer, 2);
                        string field = Marshal.PtrToStringAnsi(buffer + 8);
                        ct.Summaries.Add(new XElement("Summary",
                            new XAttribute("field", field ?? string.Empty),
                            new XAttribute("operation", operation >= 0 && operation < SummaryOperations.Length ? SummaryOperations[operation] : operation.ToString(CultureInfo.InvariantCulture))));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                PEClosePrintJob(job);
                PECloseEngine();
            }
        }

        static void Clear(IntPtr buffer, int structSize)
        {
            for (int i = 0; i < 4096; i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }
            Marshal.WriteInt16(buffer, 0, (short)structSize);
        }
    }
}
