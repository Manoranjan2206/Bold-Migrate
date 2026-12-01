using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Maps one report of the extraction (the main report or a subreport) to one RDL document.</summary>
    internal sealed class ReportMapper
    {
        static readonly Regex FormulaReference = new Regex(@"\{@([^{}]+)\}", RegexOptions.Compiled);

        static readonly string[] AggregateMarkers =
        {
            "Sum(", "Avg(", "Count(", "CountDistinct(", "CountRows(", "Max(", "Min(", "StDev(", "StDevP(", "Var(", "VarP(",
            "First(", "Last(", "RunningValue(", "RowNumber(", "Previous(", "Globals!PageNumber", "Globals!TotalPages",
            "ReportItems!", "Aggregate(",
        };

        readonly MapContext _ctx;

        public ReportMapper(MapContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>The embedded images of the page rules (<see cref="PageRulesImages"/>).</summary>
        readonly List<XElement> _pageRules = new List<XElement>();

        /// <summary>
        /// The image resolution of the page rules: 96 dpi, as Bold Reports' designer (and web viewer) draws a background
        /// image pixel for pixel; only its PDF export reads the resolution. At 300 dpi the designer showed SLI.rpt's page
        /// frame three times too far right and thick.
        /// </summary>
        const int RulesDpi = 96;

        /// <summary>
        /// The vertical lines Crystal draws from the page header down to the page footer on every page (<see
        /// cref="MapContext.PageRules"/>, SLI.rpt's page frame and commodity column lines): their part in the page header
        /// section is a line item there (ItemMapper); in every section below it (the data table's rows: group headers,
        /// details, group and report footers) they are the section's background image, the full height of the row and
        /// repeated down it when the row grows, so the lines join from row to row as the table's column borders; and their
        /// part in the page footer is the footer's background image, from its top to where each line ends. A background
        /// over the whole body did not line up with the rows in Bold Reports' web viewer, whose pages are longer than
        /// printed ones; a row's own background moves with the row. Line items across a band's items made Bold Reports
        /// move those items down. Returns the EmbeddedImages.
        /// </summary>
        IEnumerable<XElement> PageRulesImages(XElement body, XElement pageFooter, double bodyWidth)
        {
            if (_ctx.PageRules.Count == 0 || bodyWidth <= 0)
            {
                yield break;
            }
            double Twips(XElement e, string name) =>
                double.TryParse(((string)e?.Element(R.Ns + name) ?? "0in").Replace("in", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out double inches)
                    ? inches * R.TwipsPerInch : 0;

            // The rows between the page header and the page footer (Crystal prints the report header above the page
            // header, so the lines do not cross it).
            foreach (SectionSlot slot in _ctx.Slots.Where(s => s.BodyOrder >= 0 && s.AreaKind != "ReportHeader" && s.Height > 0).OrderBy(s => s.BodyOrder))
            {
                XElement row = body.Descendants(R.Ns + "Rectangle").FirstOrDefault(r => (string)r.Attribute("Name") == slot.Name);
                if (row == null)
                {
                    continue;
                }
                var lines = _ctx.PageRules.Select(rule => (rule, rule.Left, 0.0, slot.Height)).ToList();
                double width = Math.Max(Twips(row, "Width"), slot.Width > 0 ? slot.Width : bodyWidth);
                yield return RulesImage(row, width, slot.Height, lines, "RepeatY");
            }

            if (pageFooter == null)
            {
                yield break;
            }
            double footerHeight = Twips(pageFooter, "Height");
            var inFooter = new List<(PageRule rule, double x, double top, double bottom)>();
            foreach (PageRule rule in _ctx.PageRules)
            {
                XElement end = pageFooter.Descendants(R.Ns + "Rectangle").FirstOrDefault(r => (string)r.Attribute("Name") == rule.Footer.Name);
                if (end != null && rule.Bottom > 0)
                {
                    inFooter.Add((rule, Twips(end, "Left") + rule.Left, Twips(end, "Top"), Twips(end, "Top") + rule.Bottom));
                }
            }
            if (inFooter.Count > 0 && footerHeight > 0)
            {
                yield return RulesImage(pageFooter, bodyWidth, footerHeight, inFooter, "Clip");
            }
        }

        /// <summary>
        /// A PNG of <paramref name="width"/> by <paramref name="height"/> twips with the given vertical lines on the
        /// owner's background colour, or white (Bold Reports prints a transparent page footer background black), set as
        /// <paramref name="owner"/>'s background image from its top left (<paramref name="repeat"/>: Clip, or RepeatY for
        /// a row that can grow). Returns the EmbeddedImage.
        /// </summary>
        XElement RulesImage(XElement owner, double width, double height, List<(PageRule rule, double x, double top, double bottom)> lines, string repeat)
        {
            System.Drawing.Color background = System.Drawing.Color.White;
            string ownColor = (string)owner.Element(R.Ns + "Style")?.Element(R.Ns + "BackgroundColor");
            if (!string.IsNullOrEmpty(ownColor) && !ownColor.StartsWith("=", StringComparison.Ordinal) && !ownColor.Equals("Transparent", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    background = System.Drawing.ColorTranslator.FromHtml(ownColor);
                }
                catch (Exception)
                {
                    // A colour System.Drawing does not know: white.
                }
            }
            double scale = RulesDpi / R.TwipsPerInch;
            int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * scale)), pixelHeight = Math.Max(1, (int)Math.Ceiling(height * scale));
            string data;
            using (var bitmap = new System.Drawing.Bitmap(pixelWidth, pixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                bitmap.SetResolution(RulesDpi, RulesDpi);
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bitmap))
                {
                    g.Clear(background);
                    foreach ((PageRule rule, double x, double top, double bottom) in lines.Where(l => l.top < height && l.bottom > l.top))
                    {
                        System.Drawing.Color color;
                        try
                        {
                            color = System.Drawing.ColorTranslator.FromHtml(rule.Color ?? "Black");
                        }
                        catch (Exception)
                        {
                            color = System.Drawing.Color.Black;
                        }
                        // Whole pixels: a 1pt line is one pixel wide, on one pixel column (no smoothing into two grey ones).
                        using (var pen = new System.Drawing.Pen(color, (float)Math.Max(1, Math.Round(rule.Thickness * scale))))
                        {
                            pen.DashStyle = rule.Style == "Dashed" ? System.Drawing.Drawing2D.DashStyle.Dash
                                : rule.Style == "Dotted" ? System.Drawing.Drawing2D.DashStyle.Dot : System.Drawing.Drawing2D.DashStyle.Solid;
                            float px = (float)Math.Round(x * scale);
                            g.DrawLine(pen, px, (float)(top * scale), px, (float)(Math.Min(bottom, height) * scale));
                        }
                    }
                }
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    data = Convert.ToBase64String(stream.ToArray());
                }
            }

            string name = _ctx.Names.Unique("PageRules", "Image");
            XElement style = owner.Element(R.Ns + "Style");
            if (style == null)
            {
                style = R.E("Style");
                owner.Add(style);
            }
            // Style's children in schema order: the border and background colour elements come before BackgroundImage.
            string[] before = { "Border", "TopBorder", "BottomBorder", "LeftBorder", "RightBorder", "BackgroundColor", "BackgroundGradientType", "BackgroundGradientEndColor" };
            XElement image = R.E("BackgroundImage", R.E("Source", "Embedded"), R.E("Value", name), R.E("BackgroundRepeat", repeat));
            XElement last = style.Elements().LastOrDefault(e => before.Contains(e.Name.LocalName));
            if (last != null)
            {
                last.AddAfterSelf(image);
            }
            else
            {
                style.AddFirst(image);
            }
            return R.E("EmbeddedImage", new XAttribute("Name", name), R.E("MIMEType", "image/png"), R.E("ImageData", data));
        }

        /// <summary>
        /// Measured in Bold Reports (BOL_w_PC_Count.rpt, 8in of items on 8.5in paper with 0.25in margins): a body rectangle
        /// that reaches within half a point of the printable width, holding a box with a solid border on that edge, makes
        /// Bold print every page twice as wide, as a page of content and a blank page. A body rectangle that reaches the
        /// printable width ends 0.01in inside it (not visible in print); the data table keeps its columns.
        /// </summary>
        /// <param name="body">The RDL body.</param>
        /// <param name="printable">The page width less its margins, in twips.</param>
        static void KeepInsidePrintableWidth(XElement body, double printable)
        {
            const double Slack = 0.01 * R.TwipsPerInch;
            double In(XElement item, string name)
            {
                string text = item.Element(R.Ns + name)?.Value;
                return text != null && text.EndsWith("in", StringComparison.Ordinal) &&
                       double.TryParse(text.Substring(0, text.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double inches) ? inches * R.TwipsPerInch : 0;
            }
            foreach (XElement item in body?.Elements(R.Ns + "ReportItems").Elements(R.Ns + "Rectangle") ?? Enumerable.Empty<XElement>())
            {
                double left = In(item, "Left"), width = In(item, "Width");
                double over = left + width - (printable - Slack);
                if (over > 0 && over <= 2 * Slack && width > 2 * Slack)
                {
                    item.SetElementValue(R.Ns + "Width", R.Inches(width - over));
                    // The Crystal width, for the design comparison (as DesignerShape records it).
                    XElement custom = item.Element(R.Ns + "CustomProperties");
                    if (custom == null)
                    {
                        custom = R.E("CustomProperties");
                        item.Add(custom);
                    }
                    if (!custom.Elements(R.Ns + "CustomProperty").Any(p => (string)p.Element(R.Ns + "Name") == "RptToRdl.Width"))
                    {
                        custom.Add(R.E("CustomProperty", R.E("Name", "RptToRdl.Width"), R.E("Value", Math.Round(width).ToString(CultureInfo.InvariantCulture))));
                    }
                }
            }
        }

        /// <param name="print">The main report's PrintOptions (subreports have none of their own).</param>
        public XDocument Map(CNode print)
        {
            CNode report = _ctx.Report;
            var context = new FormulaContext();
            _ctx.Formulas = new FormulaService(context, null);

            RegisterCustomFunctions(context);
            RegisterFormulas();
            _ctx.Overrides?.ApplyTo(context, _ctx.ReportName);
            var data = new DataMapper(_ctx);
            _ctx.Data = data;
            data.Build();
            _ctx.Formulas.DataSetName = _ctx.DataSetName;
            var parameters = new ParameterMapper(_ctx);
            parameters.Register();
            RegisterCalculatedFields(data.DataSets);
            var layout = new LayoutMapper(_ctx);
            layout.RegisterGroups();
            context.NextRowField = data.NextRowField;
            if (!_ctx.IsSubreport)
            {
                // Shared variables the subreports set are computed from copies of their data sets.
                var shared = new SubreportSharedValues(_ctx);
                shared.Build(data.DataSources, data.DataSets);
                context.SharedVariableValue = shared.Value;
            }
            RegisterRunningTotals();
            data.AddRecordSelection();

            layout.MapSections();
            XElement pageHeader = layout.PageBand("PageHeader");
            XElement pageFooter = layout.PageBand("PageFooter");
            XElement body = layout.Body(out double bodyWidth);
            XElement reportParameters = parameters.Build(out XElement parametersLayout);
            MarkFormulas();
            MapSummaries();

            // Page
            double left = 0, right = 0, top = 0, bottom = 0, width = bodyWidth, height = 15840;
            if (print != null)
            {
                bool own = !_ctx.IsSubreport;
                string Take(string path, string target) => own ? print.Take(path, target) : print.Peek(path);
                double Num(string path, string target) => double.TryParse(Take(path, target), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
                left = Num("PageMargins/Left", "Page/LeftMargin");
                right = Num("PageMargins/Right", "Page/RightMargin");
                top = Num("PageMargins/Top", "Page/TopMargin");
                bottom = Num("PageMargins/Bottom", "Page/BottomMargin");
                double contentWidth = Num("PageContentWidth", "Page/PageWidth (content + margins)");
                double contentHeight = Num("PageContentHeight", "Page/PageHeight (content + margins)");
                width = contentWidth > 0 ? contentWidth + left + right : bodyWidth + left + right;
                height = contentHeight > 0 ? contentHeight + top + bottom : 15840;
                if (own)
                {
                    print.Take("PaperOrientation", "Page/PageWidth+PageHeight", "page dimensions already follow the orientation");
                    print.Take("PaperSize", "Page/PageWidth+PageHeight", "page size from the content size and margins");
                    print.Take("SavedPaperName", "Page/PageWidth+PageHeight", "page size from the content size and margins");
                    print.Rest(MapStatus.NotApplicable, null, "printer setting (driver, paper source, duplex); RDL leaves printing to the viewer");
                }
            }
            if (_ctx.IsSubreport)
            {
                // A subreport takes its page from the report it is placed in.
                left = right = top = bottom = 0;
                width = bodyWidth;
            }
            // The report header moves into the page header before the toggle column moves the content right.
            pageHeader = layout.SplitPageHeader(pageHeader, body, bodyWidth, _ctx.IsSubreport ? 0 : height - top - bottom);
            pageFooter = layout.PageValues(pageHeader, pageFooter, data.DataSets, body);
            data.Finish();

            if (layout.ToggleColumn > 0)
            {
                // The drill-down toggle column at the data tablix's left widens the body; everything else moves right
                // with the tablix's content. The width comes from the left margin, then the right one, and only what
                // they cannot give widens the page, so the content stays where Crystal prints it.
                double toggle = layout.ToggleColumn;
                bodyWidth += toggle;
                IEnumerable<XElement> others = new[] { body, pageHeader, pageFooter }.Where(band => band != null)
                    .SelectMany(band => band.Elements(R.Ns + "ReportItems").Elements())
                    .Where(item => !item.Descendants(R.Ns + "ToggleItem").Any());
                foreach (XElement item in others.ToList())
                {
                    XElement position = item.Element(R.Ns + "Left");
                    double inches = position == null ? 0 : double.Parse(position.Value.Replace("in", string.Empty), CultureInfo.InvariantCulture);
                    item.SetElementValue(R.Ns + "Left", R.Inches(inches * R.TwipsPerInch + toggle));
                }
                double fromLeft = Math.Min(left, toggle), fromRight = Math.Min(right, toggle - fromLeft);
                left -= fromLeft;
                right -= fromRight;
                width += toggle - fromLeft - fromRight;
                if (_ctx.IsSubreport)
                {
                    width = bodyWidth;
                }
            }

            if (!_ctx.IsSubreport)
            {
                KeepInsidePrintableWidth(body, width - left - right);
                _pageRules.AddRange(PageRulesImages(body, pageFooter, bodyWidth));
            }

            var page = R.E("Page",
                pageHeader,
                pageFooter,
                R.E("PageHeight", R.Inches(height)),
                R.E("PageWidth", R.Inches(width)),
                // Crystal's preview shows printed pages; RDL's on-screen page gets the same size.
                R.E("InteractiveHeight", R.Inches(height)),
                R.E("InteractiveWidth", R.Inches(width)),
                R.E("LeftMargin", R.Inches(left)),
                R.E("RightMargin", R.Inches(right)),
                R.E("TopMargin", R.Inches(top)),
                R.E("BottomMargin", R.Inches(bottom)),
                R.E("Style"));

            var section = R.E("ReportSection", body, R.E("Width", R.Inches(bodyWidth)), page);

            // A report header with page 1 to itself: Crystal prints no page header or footer there.
            if (layout.ReportHeaderOwnsFirstPage)
            {
                foreach (XElement band in new[] { pageHeader, pageFooter }.Where(b => b != null))
                {
                    band.SetElementValue(R.Ns + "PrintOnFirstPage", "false");
                }
            }
            // Page numbers that Crystal starts again on every page (a page header, page footer or the details reset them):
            // every page is page 1 of 1. RDL resets them only at an explicit page break, so the expressions say so.
            if (layout.PageNumbersRestartEveryPage)
            {
                foreach (XText text in section.DescendantNodes().OfType<XText>().Where(t => EveryPage.IsMatch(t.Value)).ToList())
                {
                    text.Value = EveryPage.Replace(text.Value, "1");
                }
            }

            // Report information and options
            var custom = new List<XElement>();
            string description = null, author = null, language = "en-US";
            CNode info = report.Obj("ReportInformation");
            if (info != null)
            {
                author = info.Take("Author", "Report/Author");
                string title = info.Take("Title", "Report/Description (and the ReportTitle special field)");
                string comments = info.Take("Comments", "Report/Description");
                description = string.Join(" - ", new[] { title, comments }.Where(s => !string.IsNullOrWhiteSpace(s)));
                foreach (string key in new[] { "Subject", "Keywords", "Template", "LastSavedBy", "RevisionNumber" })
                {
                    string value = info.Take(key, "Report/CustomProperties/CustomProperty[" + key + "]");
                    if (!string.IsNullOrEmpty(value))
                    {
                        custom.Add(R.E("CustomProperty", R.E("Name", key), R.E("Value", R.Literal(value))));
                    }
                }
                language = Language(info.Take("LocaleID", "Report/Language"));
                info.Rest(MapStatus.NotApplicable, null, "Crystal file information (version, style, preview flags)");
            }
            CNode options = report.Obj("ReportOptions");
            if (options != null)
            {
                options.Take("EnableSelectDistinctRecords", "DataSet/Query/CommandText (SELECT DISTINCT)");
                foreach (string key in new[] { "ConvertNullFieldToDefault", "ConvertOtherNullsToDefault" })
                {
                    if (options.PeekBool(key))
                    {
                        options.Approx(key, "expressions", "null values stay Nothing in RDL; Crystal turns them into default values");
                    }
                    else
                    {
                        options.Take(key, "expressions", "null values stay null, as in RDL");
                    }
                }
                if (options.PeekBool("EnableUseCaseInsensitiveSQLData"))
                {
                    data.DataSets?.Element(R.Ns + "DataSet")?.Add(R.E("CaseSensitivity", "False"));
                    options.Approx("EnableUseCaseInsensitiveSQLData", "DataSet/CaseSensitivity (False)",
                        "groups, sorts and filters ignore case; comparisons written inside formulas stay case-sensitive");
                }
                double max = options.PeekNumber("MaxNumOfRecords") ?? -1;
                if (max > 0)
                {
                    // The report's dataset reads at most that many rows, in its database's SQL, where that keeps Crystal's records.
                    (MapStatus status, string target, string note) = data.LimitRecords((long)max);
                    options.Record("MaxNumOfRecords", status, target, note);
                }
                options.Rest(MapStatus.NotApplicable, null, "Crystal engine option (caching, indexes, saved data, preview)");
            }

            foreach (CNode function in report.ListOf("CustomFunctions", "CustomFunction"))
            {
                string name = function.Peek("Name") ?? function.Name;
                if (_customFunctionsDone.Contains(name))
                {
                    function.Rest(MapStatus.Mapped, "Code (custom function)", "a function of the report code; formulas call it by its name");
                }
                else
                {
                    function.Rest(MapStatus.NoEquivalent, null, "Crystal custom function not translated: " + (_customFunctionProblems.TryGetValue(name, out string why) ? why : "unknown reason"));
                }
            }

            string code = context.CodeBlock;
            var images = _ctx.Images?.EmbeddedImages(_ctx.UsedImages).ToList() ?? new List<XElement>();
            images.AddRange(_pageRules);

            var root = new XElement(R.Ns + "Report",
                new XAttribute(XNamespace.Xmlns + "rd", R.Rd.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                string.IsNullOrWhiteSpace(description) ? null : R.E("Description", description),
                string.IsNullOrWhiteSpace(author) ? null : R.E("Author", author),
                R.E("AutoRefresh", "0"),
                data.DataSources,
                data.DataSets,
                R.E("ReportSections", section),
                reportParameters,
                parametersLayout,
                code == null ? null : R.E("Code", code),
                custom.Count == 0 ? null : R.E("CustomProperties", custom),
                R.E("Language", language),
                images.Count == 0 ? null : R.E("EmbeddedImages", images),
                R.RdE("ReportUnitType", "Inch"),
                R.RdE("ReportID", Guid.NewGuid().ToString()));

            // A link to another report object (Crystal "report object" hyperlink) needs the target to carry the bookmark.
            foreach (string target in root.Descendants(R.Ns + "BookmarkLink").Select(b => b.Value).Distinct())
            {
                XElement item = root.Descendants().FirstOrDefault(e => (string)e.Attribute("Name") == target && e.Element(R.Ns + "Top") != null);
                if (item != null && item.Element(R.Ns + "Bookmark") == null)
                {
                    item.Add(R.E("Bookmark", target));
                }
            }

            // RDL does not allow an empty ReportItems element.
            foreach (XElement empty in root.Descendants(R.Ns + "ReportItems").Where(e => !e.HasElements).ToList())
            {
                empty.Remove();
            }
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        }

        // The custom functions of the report that could be carried into the report code (name -> true), and why the others could not.
        readonly Dictionary<string, string> _customFunctionProblems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _customFunctionsDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Custom functions in Basic syntax become functions of the report code (formulas call them by name). Each is
        /// compiled against stubs of the others; a function that does not compile, or calls one that does not, is left
        /// out and reported.
        /// </summary>
        void RegisterCustomFunctions(FormulaContext context)
        {
            var translated = new Dictionary<string, Formula.BasicSyntaxTranslator.CustomFunction>(StringComparer.OrdinalIgnoreCase);
            foreach (CNode function in _ctx.Report.ListOf("CustomFunctions", "CustomFunction"))
            {
                string name = function.Peek("Name") ?? function.Name;
                string syntax = function.Peek("Syntax") ?? string.Empty;
                // A VB function the AI assistant wrote for it (compiled below like the converter's own translations).
                if (_ctx.Overrides?.CustomFunction(_ctx.ReportName, name) is Formula.BasicSyntaxTranslator.CustomFunction given)
                {
                    translated[name] = given;
                    continue;
                }
                try
                {
                    translated[name] = syntax.EndsWith("Basic", StringComparison.Ordinal)
                        ? Formula.BasicSyntaxTranslator.TranslateCustomFunction(function.Peek("Text"), name, context)
                        : Formula.CodeFunctionBuilder.BuildCustomFunction(function.Peek("Text"), name, context);
                }
                catch (FormulaSyntaxException ex)
                {
                    _customFunctionProblems[name] = "syntax: " + ex.Message;
                }
                catch (FormulaNotTranslatableException ex)
                {
                    _customFunctionProblems[name] = ex.Message;
                }
            }
            string helpers = Formula.BasicSyntaxTranslator.HelperCode(context);
            for (bool changed = true; changed && translated.Count > 0;)
            {
                changed = false;
                foreach (var function in translated.Values.ToList())
                {
                    string check = helpers + function.Source + string.Concat(translated.Values.Where(o => o != function).Select(o => o.Stub));
                    string error = Formula.SsrsExpressionCompiler.CheckCode(check);
                    if (error != null)
                    {
                        _customFunctionProblems[function.Name] = "the translated VB function does not compile: " + error;
                        translated.Remove(function.Name);
                        changed = true;
                    }
                }
            }
            foreach (var function in translated.Values)
            {
                context.RegisterHelpers("custom function " + function.Name, function.Source);
                context.AddCustomFunction(function.Name);
                _customFunctionsDone.Add(function.Name);
            }
        }

        void RegisterFormulas()
        {
            foreach (CNode formula in _ctx.Report.Element.Elements("Formulas").Elements("FormulaField").Select(e => new CNode(e, _ctx.Ledger)))
            {
                string name = formula.Peek("Name") ?? formula.Name;
                string text = formula.Peek("Text") ?? string.Empty;
                bool basic = (formula.Peek("Syntax") ?? string.Empty).EndsWith("Basic", StringComparison.Ordinal);
                _ctx.Context.WithFormula(name, text, FormulaContext.ToFormulaType(formula.Peek("Type")), basic);
            }
        }

        /// <summary>
        /// Finds the per-row formula fields that read fields this report's data does not have (Crystal copies every
        /// formula into a subreport; those it never evaluates when nothing uses them). Formulas are not calculated fields
        /// of the dataset: every item that uses a formula gets its translated expression in full, where it is used.
        /// </summary>
        void RegisterCalculatedFields(XElement dataSets)
        {
            XElement fields = dataSets?.Element(R.Ns + "DataSet")?.Element(R.Ns + "Fields");
            if (fields == null)
            {
                return;
            }
            var fieldNames = new HashSet<string>(fields.Elements(R.Ns + "Field").Select(f => (string)f.Attribute("Name")), StringComparer.OrdinalIgnoreCase);
            var formulas = _ctx.Report.Element.Elements("Formulas").Elements("FormulaField").Select(e => new CNode(e, _ctx.Ledger))
                .Select(f => (name: f.Peek("Name") ?? f.Name, text: f.Peek("Text") ?? string.Empty))
                .Where(f => !FormulaService.IsBlank(f.text))
                .ToList();
            var names = new HashSet<string>(formulas.Select(f => f.name), StringComparer.OrdinalIgnoreCase);
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Dependency order: a formula after the formulas it references.
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach ((string name, string text) in formulas.Where(f => !done.Contains(f.name)))
                {
                    var references = FormulaReference.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value.Trim())
                        .Where(r => names.Contains(r) && !string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
                    if (references.Any(r => !done.Contains(r)))
                    {
                        continue;
                    }
                    done.Add(name);
                    progress = true;
                    if (PrintTime.IsMatch(text))
                    {
                        continue;
                    }
                    string expression;
                    _ctx.Context.BuildingCalculatedField = true;
                    try
                    {
                        expression = _ctx.Formulas.TryTranslate(text, FieldScopeMode.Row, name);
                    }
                    finally
                    {
                        _ctx.Context.BuildingCalculatedField = false;
                    }
                    if (expression == null || AggregateMarkers.Any(m => expression.IndexOf(m, StringComparison.Ordinal) >= 0))
                    {
                        continue;
                    }
                    // A formula that reads fields this report's tables do not have (Crystal copies every formula into
                    // a subreport) cannot be a calculated field: the engine evaluates calculated fields on every row.
                    List<string> missing = FieldReference.Matches(expression).Cast<Match>().Select(m => m.Groups[1].Value)
                        .Where(f => !fieldNames.Contains(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (missing.Count > 0)
                    {
                        _missingFields[name] = missing;
                    }
                    // The formula is not made a calculated field of the dataset: each item, group, sort and filter that
                    // uses it gets its expression in full (as Crystal's formula reads, and as the Bold Reports designer
                    // shows it where it is used), with the scope of where it is used (Last(...) in a group footer).
                }
            }
        }

        // Formulas evaluated while printing (shared/global variables, print-time functions) are not row values.
        // GroupName depends on the report's groups (and their name formulas), which are registered after the calculated fields.
        static readonly Regex PrintTime = new Regex(@"\b(WhilePrintingRecords|EvaluateAfter|Shared|Global|Previous|Next|PreviousValue|NextValue|PageNumber|TotalPageCount|PageNofM|RecordNumber|GroupNumber|GroupName|OnFirstRecord|OnLastRecord|InRepeatedGroupHeader)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex FieldReference = new Regex(@"\bFields!(\w+)\.", RegexOptions.Compiled);

        /// <summary>The page number and page count of the current numbering (not the Overall ones, which never restart).</summary>
        static readonly Regex EveryPage = new Regex(@"\bGlobals!(PageNumber|TotalPages)\b", RegexOptions.Compiled);

        // Formulas left out of the calculated fields because they read fields the report's data does not have.
        readonly Dictionary<string, List<string>> _missingFields = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Records what happened to each formula field.</summary>
        void MarkFormulas()
        {
            // Used: referenced outside the formula definitions (items, selection, sorting...), or by a used formula.
            XElement definitions = _ctx.Report.Element.Element("Formulas");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement leaf in _ctx.Report.Element.Descendants().Where(e => !e.HasElements && (definitions == null || !e.Ancestors().Contains(definitions))))
            {
                foreach (Match m in FormulaReference.Matches(leaf.Value))
                {
                    used.Add(m.Groups[1].Value.Trim());
                }
            }
            var texts = (definitions?.Elements("FormulaField") ?? Enumerable.Empty<XElement>()).Select(e => new CNode(e, _ctx.Ledger))
                .GroupBy(f => f.Peek("Name") ?? f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Peek("Text") ?? string.Empty, StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<string>(used);
            while (pending.Count > 0)
            {
                if (!texts.TryGetValue(pending.Dequeue(), out string text))
                {
                    continue;
                }
                foreach (Match m in FormulaReference.Matches(text))
                {
                    if (used.Add(m.Groups[1].Value.Trim()))
                    {
                        pending.Enqueue(m.Groups[1].Value.Trim());
                    }
                }
            }

            foreach (CNode formula in _ctx.Report.Element.Elements("Formulas").Elements("FormulaField").Select(e => new CNode(e, _ctx.Ledger)))
            {
                string name = formula.Peek("Name") ?? formula.Name;
                string text = formula.Peek("Text");
                formula.Take("Name", "formula name (referenced as {@" + name + "})");
                formula.Take("FormulaForm", "expressions that reference the formula");
                formula.Take("Type", "expression result type");
                formula.NotApplicable("FormulaNullTreatment", "null treatment");
                formula.Take("Syntax", _ctx.Context.IsBasicSyntax(name) ? "Basic syntax, carried over as a VB function of the report code" : "Crystal syntax, translated to VB");
                if (FormulaService.IsBlank(text))
                {
                    formula.NotApplicable("Text", "empty formula");
                }
                else if (_missingFields.TryGetValue(name, out List<string> missing) && !used.Contains(name))
                {
                    formula.NotApplicable("Text", "reads " + string.Join(", ", missing) + ", which this report's data does not have, and no item uses it; Crystal never evaluates it");
                }
                else
                {
                    string expression = _ctx.DataSetName == null ? _ctx.Formulas.TryTranslate(text, FieldScopeMode.FirstRecord, name) : _ctx.Formulas.Translate(text, FieldScopeMode.Row, "formula @" + name, name);
                    if (expression != null)
                    {
                        if (_ctx.Formulas.LastApproximation != null)
                        {
                            formula.Approx("Text", "translated into the expressions of the items that use it", _ctx.Formulas.LastApproximation + ": " + expression);
                        }
                        else
                        {
                            formula.Take("Text", "translated into the expressions of the items that use it (needs report or page scope)", expression);
                        }
                    }
                    else if (used.Contains(name))
                    {
                        formula.None("Text", "formula not translated: " + _ctx.Formulas.LastError);
                    }
                    else
                    {
                        formula.None("Text", "formula (not used by any item) not translated: " + _ctx.Formulas.LastError);
                    }
                }
                formula.Rest(MapStatus.NotApplicable, null, "Crystal bookkeeping (use count, length, options)");
            }
        }

        void RegisterRunningTotals()
        {
            foreach (CNode total in _ctx.Report.Element.Elements("Formulas").Elements("RunningTotalField").Select(e => new CNode(e, _ctx.Ledger)))
            {
                string name = total.Peek("Name") ?? total.Name;
                var info = new RunningTotalInfo
                {
                    Operation = Operation(total.Peek("Operation")),
                    SummarizedFormulaName = total.Peek("SummarizedField/FormulaForm"),
                    EvaluationType = Condition(total.Peek("EvaluateConditionType")),
                    Evaluation = total.Peek("EvaluateCondition") ?? total.Peek("EvaluateCondition/FormulaForm") ?? total.Peek("EvaluateCondition/ConditionField/FormulaForm"),
                    ResetType = Condition(total.Peek("ResetConditionType")),
                };
                string reset = total.Peek("ResetCondition/ConditionField/FormulaForm") ?? total.Peek("ResetCondition/FormulaForm");
                if (info.ResetType == RunningTotalCondition.OnChangeOfGroup || info.ResetType == RunningTotalCondition.OnChangeOfField)
                {
                    info.ResetGroupName = _ctx.Context.GetGroupName(reset);
                }
                else if (info.ResetType == RunningTotalCondition.OnFormula)
                {
                    info.Evaluation = info.Evaluation ?? total.Peek("ResetCondition");
                }
                _ctx.Context.WithRunningTotal(name, info);
                total.Rest(MapStatus.Mapped, "RunningValue(...) in the expressions that use {#" + name + "}", "running total definition");
            }
        }

        void MapSummaries()
        {
            foreach (CNode summary in _ctx.Report.Element.Elements("Formulas").Elements("SummaryField").Select(e => new CNode(e, _ctx.Ledger)))
            {
                summary.Rest(MapStatus.Mapped, "aggregate expressions (Sum, Count, ...) where the summary is shown", "summary definition");
            }
            _ctx.Report.ListOf("SubreportLinks", "SubreportLink").ToList()
                .ForEach(l => l.Rest(MapStatus.Mapped, "Subreport/Parameters", "same links as the subreport object's SubreportLinks"));
        }

        static SummaryOperation Operation(string crystal)
        {
            string op = (crystal ?? string.Empty).Replace("crSummaryOperation", string.Empty);
            return Enum.TryParse(op, out SummaryOperation result) ? result : SummaryOperation.Other;
        }

        static RunningTotalCondition Condition(string crystal)
        {
            string c = (crystal ?? string.Empty).Replace("crRunningTotalCondition", string.Empty);
            return Enum.TryParse(c, out RunningTotalCondition result) ? result : RunningTotalCondition.NoCondition;
        }

        static string Language(string locale)
        {
            switch ((locale ?? string.Empty).Replace("ceLocale", string.Empty))
            {
                case "EnglishUK": return "en-GB";
                case "EnglishCanada": return "en-CA";
                case "EnglishAustralia": return "en-AU";
                case "FrenchFrance":
                case "French": return "fr-FR";
                case "FrenchCanada": return "fr-CA";
                case "GermanGermany":
                case "German": return "de-DE";
                case "Spanish":
                case "SpanishSpain": return "es-ES";
                case "ItalianItaly":
                case "Italian": return "it-IT";
                case "Japanese": return "ja-JP";
                case "ChineseSimplified": return "zh-CN";
                case "ChineseTraditional": return "zh-TW";
                case "Korean": return "ko-KR";
                case "PortugueseBrazil": return "pt-BR";
                case "Dutch": return "nl-NL";
                default: return "en-US";
            }
        }
    }
}
