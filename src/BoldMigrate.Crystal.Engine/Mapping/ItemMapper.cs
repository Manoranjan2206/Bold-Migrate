using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Crystal report objects → RDL report items, placed relative to their section.</summary>
    internal sealed partial class ItemMapper
    {
        readonly MapContext _ctx;
        readonly ChartMapper _charts;

        public ItemMapper(MapContext ctx)
        {
            _ctx = ctx;
            _charts = new ChartMapper(ctx);
        }

        /// <summary>Maps one report object into <paramref name="slot"/>; lines and boxes that span sections also add segments to later slots.</summary>
        public void Map(CNode item, SectionSlot slot, IReadOnlyList<SectionSlot> bodySlots)
        {
            string kind = (item.Kind ?? string.Empty).Replace("crReportObjectKind", string.Empty);
            switch (kind)
            {
                case "Field":
                    slot.Items.Add(BarcodeOrOriginal(item, slot, MapField(item, slot)));
                    if (_symbol != null)
                    {
                        slot.Items.Add(_symbol);
                        _symbol = null;
                    }
                    break;
                case "Text":
                case "FieldHeading":
                    slot.Items.Add(BarcodeOrOriginal(item, slot, MapText(item, slot)));
                    break;
                case "Line":
                    MapLine(item, slot, bodySlots);
                    break;
                case "Box":
                    MapBox(item, slot, bodySlots);
                    break;
                case "Picture":
                    slot.Items.Add(MapPicture(item, slot));
                    break;
                case "BlobField":
                    slot.Items.Add(MapBlob(item, slot));
                    break;
                case "Subreport":
                    slot.Items.Add(MapSubreport(item, slot));
                    break;
                case "Chart":
                    slot.Items.Add(_charts.Map(item, slot, Place(item, "Chart"), (element, style) =>
                    {
                        Conditions(item, slot, element, null, null);
                        ApplyObjectFormat(item, slot, element, style, null, false, null);
                    }));
                    break;
                case "Crosstab":
                    slot.Items.Add(MapCrossTab(item, slot));
                    break;
                case "Map":
                    slot.Items.Add(MapGeographic(item, slot));
                    break;
                default:
                    slot.Items.Add(MapPlaceholder(item, slot, kind));
                    break;
            }
        }

        // ----- Common ------------------------------------------------------------------------------------------------

        Placement Place(CNode item, string fallbackName)
        {
            var p = new Placement
            {
                Name = _ctx.Names.Unique(item.Take("Name", "@Name", "Crystal object name kept"), fallbackName),
                Left = item.TakeNumber("Left", "Left") ?? 0,
                Top = item.TakeNumber("Top", "Top") ?? 0,
                Width = item.TakeNumber("Width", "Width") ?? 0,
                Height = item.TakeNumber("Height", "Height") ?? 0,
            };
            item.Take("Kind", "report item type");
            item.Take("SectionName", "placed in the section's container");
            item.Take("SectionCode", "placed in the section's container");
            item.NotApplicable("LinkedURI", "Crystal repository link");
            return p;
        }

        static XElement Position(Placement p) =>
            new XElement("pos", R.E("Top", R.Inches(p.Top)), R.E("Left", R.Inches(p.Left)), R.E("Height", R.Inches(p.Height)), R.E("Width", R.Inches(Math.Max(p.Width, 1))));

        static IEnumerable<XElement> PositionElements(Placement p) => Position(p).Elements().Select(e => new XElement(e));

        static XElement Visibility(XElement element)
        {
            XElement visibility = element.Element(R.Ns + "Visibility");
            if (visibility == null)
            {
                visibility = R.E("Visibility");
                element.Add(visibility);
            }
            return visibility;
        }

        static void SetHidden(XElement element, string hidden) => Styles.Set(Visibility(element), "Hidden", hidden);

        ConditionContext Conditions(CNode item, SectionSlot slot, XElement element, Func<XElement[]> paragraphStyles, Action<string> displayString)
        {
            var conditions = new ConditionContext
            {
                Formulas = _ctx.Formulas,
                Scope = slot.Scope,
                Where = slot.Name + "/" + item.Name,
                Visibility = () => Visibility(element),
                ParagraphStyles = paragraphStyles,
                Hyperlink = url => SetAction(element, R.E("Hyperlink", url)),
                ToolTip = tip => Styles.Set(element, "ToolTip", tip),
                DisplayString = displayString,
            };
            Styles.Conditions = conditions;
            return conditions;
        }

        /// <summary>
        /// Adds an action. RDL allows actions on textboxes and images, on chart data points and on gauge pointers;
        /// a chart or gauge gets the action on each of those. Other items return false.
        /// </summary>
        static bool SetAction(XElement element, XElement action)
        {
            XElement Info() => R.E("ActionInfo", R.E("Actions", R.E("Action", new XElement(action))));
            switch (element.Name.LocalName)
            {
                case "Textbox":
                case "Image":
                    element.Element(R.Ns + "ActionInfo")?.Remove();
                    element.Add(Info());
                    return true;
                case "Chart":
                    foreach (XElement point in element.Descendants(R.Ns + "ChartDataPoint"))
                    {
                        point.Element(R.Ns + "ActionInfo")?.Remove();
                        XElement label = point.Element(R.Ns + "ChartDataLabel");
                        if (label != null) label.AddAfterSelf(Info());
                        else point.Add(Info());
                    }
                    return true;
                case "GaugePanel":
                    foreach (XElement pointer in element.Descendants(R.Ns + "RadialPointer"))
                    {
                        pointer.Element(R.Ns + "ActionInfo")?.Remove();
                        pointer.Add(Info());
                    }
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The common object format: visibility, alignment, grow, keep together, hyperlink, rotation, tooltip.</summary>
        void ApplyObjectFormat(CNode item, SectionSlot slot, XElement element, XElement boxStyle, XElement[] paragraphStyles, bool textual, string value)
        {
            if (item.TakeBool("Format/EnableSuppress", "Visibility/Hidden"))
            {
                SetHidden(element, "true");
            }

            if (textual)
            {
                string align = Styles.HorizontalAlign(item.Peek("Format/HorizontalAlignment"));
                if ((item.Peek("Format/HorizontalAlignment") ?? string.Empty).EndsWith("Justified", StringComparison.Ordinal))
                {
                    item.Approx("Format/HorizontalAlignment", "Paragraph/Style/TextAlign", "justified text: RDL aligns left");
                }
                else
                {
                    item.Take("Format/HorizontalAlignment", "Paragraph/Style/TextAlign");
                }
                foreach (XElement p in paragraphStyles ?? new XElement[0])
                {
                    if (Styles.Get(p, "TextAlign") == null)
                    {
                        Styles.Set(p, "TextAlign", align);
                    }
                }
                Styles.Set(boxStyle, "VerticalAlign", Styles.VerticalAlign(item.Take("Format/VerticalAlignment", "Style/VerticalAlign")));
                Styles.Set(element, "CanGrow", R.Bool(item.TakeBool("Format/EnableCanGrow", "CanGrow")));
                // Crystal turns the text counterclockwise: 90 reads bottom to top (RDL Rotate270), 270 reads top to
                // bottom (RDL Vertical, which turns it clockwise).
                string rotation = item.Peek("Format/TextRotationAngle") ?? string.Empty;
                if (rotation.EndsWith("Rotate90", StringComparison.Ordinal))
                {
                    Styles.Set(boxStyle, "WritingMode", "Rotate270");
                }
                else if (rotation.EndsWith("Rotate270", StringComparison.Ordinal))
                {
                    Styles.Set(boxStyle, "WritingMode", "Vertical");
                }
                item.Take("Format/TextRotationAngle", "Style/WritingMode");
            }
            else
            {
                item.NotApplicable("Format/HorizontalAlignment", "no text in this item");
                item.NotApplicable("Format/VerticalAlignment", "no text in this item");
                item.NotApplicable("Format/TextRotationAngle", "no text in this item");
                if (item.PeekBool("Format/EnableCanGrow"))
                {
                    item.Take("Format/EnableCanGrow", "item grows with its content");
                }
                else
                {
                    item.Take("Format/EnableCanGrow", "fixed size");
                }
            }

            string elementType = element.Name.LocalName;
            if (elementType == "Textbox" || elementType == "Rectangle" || elementType == "Subreport")
            {
                Styles.Set(element, "KeepTogether", R.Bool(item.TakeBool("Format/EnableKeepTogether", "KeepTogether", true)));
            }
            else
            {
                item.Take("Format/EnableKeepTogether", elementType, "a " + elementType.ToLowerInvariant() + " is never split across pages");
            }
            if (elementType == "Rectangle" || elementType == "Subreport")
            {
                // Crystal "close border on page break" = RDL draws the border on both pages (OmitBorderOnPageBreak false).
                bool close = item.TakeBool("Format/EnableCloseAtPageBreak", "OmitBorderOnPageBreak (inverted)", true);
                Styles.Set(element, "OmitBorderOnPageBreak", R.Bool(!close));
            }
            else
            {
                item.NotApplicable("Format/EnableCloseAtPageBreak", "a " + elementType.ToLowerInvariant() + " has no page-break border setting in RDL");
            }
            item.NotApplicable("Format/CssClass", "HTML viewer class");

            string tip = item.Take("Format/ToolTipText", "ToolTip");
            if (!string.IsNullOrEmpty(tip))
            {
                Styles.Set(element, "ToolTip", tip);
            }

            string linkType = (item.Peek("Format/HyperlinkType") ?? "crHyperlinkTypeUndefined").Replace("crHyperlinkType", string.Empty);
            string linkText = item.Peek("Format/HyperlinkText");
            switch (linkType)
            {
                case "Undefined":
                    item.Take("Format/HyperlinkType", "no action");
                    break;
                case "Website":
                case "File":
                    SetAction(element, R.E("Hyperlink", R.Literal(linkText)));
                    item.Take("Format/HyperlinkType", "ActionInfo/Action/Hyperlink");
                    item.Take("Format/HyperlinkText", "ActionInfo/Action/Hyperlink");
                    break;
                case "Email":
                    SetAction(element, R.E("Hyperlink", R.Literal("mailto:" + linkText)));
                    item.Take("Format/HyperlinkType", "ActionInfo/Action/Hyperlink");
                    item.Take("Format/HyperlinkText", "ActionInfo/Action/Hyperlink");
                    break;
                case "Html":
                    SetAction(element, R.E("Hyperlink", R.Literal(linkText)));
                    item.Take("Format/HyperlinkType", "ActionInfo/Action/Hyperlink");
                    item.Take("Format/HyperlinkText", "ActionInfo/Action/Hyperlink");
                    break;
                case "CurrentFieldValue":
                case "CurrentEmailFieldValue":
                case "WebsiteFieldValue":
                case "EmailFieldValue":
                    if (value != null && R.IsExpression(value))
                    {
                        bool email = linkType.IndexOf("Email", StringComparison.Ordinal) >= 0;
                        SetAction(element, R.E("Hyperlink", email ? "=\"mailto:\" & " + R.Body(value) : value));
                        item.Take("Format/HyperlinkType", "ActionInfo/Action/Hyperlink (the field value)");
                    }
                    else
                    {
                        item.None("Format/HyperlinkType", "link to the field value without a value expression");
                    }
                    break;
                case "CrystalReport":
                    // A link that opens another Crystal report: a drillthrough to that report's converted RDL.
                    string target = System.IO.Path.GetFileNameWithoutExtension((linkText ?? string.Empty).Trim().Split('?')[0]);
                    if (target.Length > 0 && SetAction(element, R.E("Drillthrough", R.E("ReportName", target))))
                    {
                        item.Take("Format/HyperlinkType", "ActionInfo/Action/Drillthrough");
                        item.Take("Format/HyperlinkText", "ActionInfo/Action/Drillthrough/ReportName", target);
                    }
                    else
                    {
                        item.None("Format/HyperlinkType", "report link without a report name, or on an item that cannot carry an action");
                    }
                    break;
                case "ReportObject":
                    // A link to another object of the report: a bookmark link; the target gets the bookmark.
                    if (!string.IsNullOrEmpty(linkText) && SetAction(element, R.E("BookmarkLink", linkText)))
                    {
                        item.Take("Format/HyperlinkType", "ActionInfo/Action/BookmarkLink");
                        item.Approx("Format/HyperlinkText", "ActionInfo/Action/BookmarkLink", "the hyperlink text is taken as the target object's name");
                    }
                    else if (string.IsNullOrEmpty(linkText))
                    {
                        item.NotApplicable("Format/HyperlinkType", "a link to a report object without a target does nothing in Crystal either");
                    }
                    else
                    {
                        item.Approx("Format/HyperlinkType", "(none)", "the link is left out: this kind of RDL item cannot carry an action; the printed page is the same");
                    }
                    break;
                case "Drilldown":
                    item.Approx("Format/HyperlinkType", "TablixMember/Visibility/ToggleItem", "drill-down is done with the group toggles");
                    break;
                default:
                    item.None("Format/HyperlinkType", "Crystal viewer navigation (" + linkType + ") has no RDL action");
                    item.None("Format/HyperlinkText", "Crystal viewer navigation");
                    break;
            }
            item.NotApplicable("Format/HyperlinkText", "no hyperlink");
            item.NotApplicable("Format/EnableSuppressIfBlank", "text items in RDL show nothing when blank");

            Styles.ApplyConditions(item, "Format/ConditionFormulas", null, boxStyle, item.Name);
            Styles.ApplyConditions(item, "Border/ConditionFormulas", null, boxStyle, "Style");
        }

        XElement NewTextbox(Placement p, IEnumerable<XElement> paragraphs, XElement style)
        {
            var textbox = R.E("Textbox", new XAttribute("Name", p.Name),
                R.E("CanGrow", "false"),
                R.E("KeepTogether", "true"),
                R.E("Paragraphs", paragraphs),
                R.RdE("DefaultName", p.Name),
                PositionElements(p),
                style);
            return textbox;
        }

        static XElement Run(string value, XElement style, bool html = false) =>
            R.E("TextRun", html ? R.E("MarkupType", "HTML") : null, R.E("Value", value ?? string.Empty), style);

        // ----- Field ---------------------------------------------------------------------------------------------------

        /// <summary>
        /// A group name field is text in Crystal: the group's value written with the field's number format (decimals,
        /// thousands and decimal symbols), dates as short dates, and aligned as text. The RDL value goes through a
        /// report-code function that writes it the same way.
        /// </summary>
        string GroupNameText(CNode item, string value)
        {
            int decimals = (int)(item.PeekNumber("FieldFormat/NumericFormat/NDecimalPlaces") ?? 2);
            string thousands = item.PeekBool("FieldFormat/NumericFormat/ThousandsSeparator", true) ? item.Peek("FieldFormat/NumericFormat/ThousandSymbol") ?? "," : string.Empty;
            string point = item.Peek("FieldFormat/NumericFormat/DecimalSymbol") ?? ".";
            string function = _ctx.Context.RegisterCodeFunction("crGroupNameText", n =>
                "    ' A Crystal group name: the group value as text.\r\n" +
                "    Public Function " + n + "(ByVal value As Object, ByVal decimals As Integer, ByVal thousands As String, ByVal point As String) As String\r\n" +
                "        If value Is Nothing OrElse IsDBNull(value) Then Return \"\"\r\n" +
                "        If TypeOf value Is String Then Return CStr(value)\r\n" +
                "        If TypeOf value Is Boolean Then Return IIf(CBool(value), \"True\", \"False\")\r\n" +
                "        If TypeOf value Is Date Then Return CDate(value).ToString(\"d\")\r\n" +
                "        If IsNumeric(value) Then\r\n" +
                "            Dim pattern As String = IIf(thousands = \"\", \"0\", \"#,##0\") & IIf(decimals > 0, \".\" & New String(\"0\"c, decimals), \"\")\r\n" +
                "            Dim text As String = CDbl(value).ToString(pattern, System.Globalization.CultureInfo.InvariantCulture)\r\n" +
                "            Return text.Replace(\",\", ChrW(1)).Replace(\".\", point).Replace(ChrW(1), thousands)\r\n" +
                "        End If\r\n" +
                "        Return CStr(value)\r\n" +
                "    End Function", null);
            return "=Code." + function + "(" + R.Body(value) + ", " + decimals.ToString(CultureInfo.InvariantCulture) + ", " + R.Quote(thousands) + ", " + R.Quote(point) + ")";
        }

        const string VisibleFormulaMarkerValue = "=\"[BOLDMIGRATE: formula not converted — see fidelity report]\"";

        bool IsVisibleMarker() => string.Equals(_ctx.MarkerStyle, "Visible", StringComparison.OrdinalIgnoreCase);

        bool IsAnnotationMarker() => string.Equals(_ctx.MarkerStyle, "Annotation", StringComparison.OrdinalIgnoreCase);

        static string FormatMarkerNote(string source, string error)
        {
            string trimmedSource = (source ?? string.Empty).Trim();
            if (trimmedSource.Length > 120)
            {
                trimmedSource = trimmedSource.Substring(0, 120) + "...";
            }
            string detail = string.IsNullOrWhiteSpace(error) ? "untranslated formula" : error.Trim();
            return string.IsNullOrEmpty(trimmedSource) ? detail : trimmedSource + ": " + detail;
        }

        XElement MapField(CNode item, SectionSlot slot)
        {
            Placement p = Place(item, "Field");
            FormulaType type = FormulaContext.ToFormulaType(item.Take("FieldValueType", "TextRun/Value type (format)"));
            string dataSource = item.Peek("DataSource");
            string value = TranslateDataSource(dataSource, slot.Scope, slot.Name + "/" + p.Name, ref type, out string error);
            bool formulaFailed = false;
            string markerNote = null;
            if (value == null)
            {
                formulaFailed = true;
                markerNote = FormatMarkerNote(dataSource, error);
                item.None("DataSource", "value not translated: " + error);
                value = IsVisibleMarker() ? VisibleFormulaMarkerValue : "=Nothing";
            }
            else
            {
                if ((dataSource ?? string.Empty).StartsWith("GroupName", StringComparison.OrdinalIgnoreCase) && type == FormulaType.Text)
                {
                    value = GroupNameText(item, value);
                }
                item.Take("DataSource", "TextRun/Value", value);
            }
            item.Take("DataSourceName", "TextRun/Value", "same as DataSource");

            ValueFormat format = FormatMapper.Map(item, "FieldFormat", type, _ctx.Context);
            if (!(formulaFailed && IsVisibleMarker()))
            {
                value = format.Apply(value);
            }

            var runStyle = R.E("Style");
            Styles.ApplyFont(item, "FontColor", runStyle, "TextRun/Style");
            if (format.Format != null)
            {
                Styles.Set(runStyle, "Format", format.Format);
            }
            Styles.Set(runStyle, "Calendar", format.Calendar);
            Styles.Set(runStyle, "Language", format.Language);
            XElement run = Run(value, runStyle, format.Html);
            var paragraphStyle = R.E("Style");
            var paragraph = R.E("Paragraph", R.E("TextRuns", run), paragraphStyle);
            ApplyIndents(item, "FieldFormat/StringFormat/IndentAndSpacingFormat", paragraphStyle, item.PeekNumber("FontColor/Font/Size") ?? 10);

            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Textbox/Style");
            ReadingOrder(item, "FieldFormat/StringFormat/ReadingOrder", boxStyle);
            XElement textbox = NewTextbox(p, new[] { paragraph }, boxStyle);
            if (markerNote != null && (IsVisibleMarker() || IsAnnotationMarker()))
            {
                textbox.Add(new XAttribute(R.Rd + "BoldMigrateMarker", markerNote));
            }
            if (format.HideDuplicates && _ctx.DataSetName != null)
            {
                textbox.Add(R.E("HideDuplicates", _ctx.DataSetName));
            }

            string current = R.Body(value);
            _ctx.Context.CurrentFieldValue = current;
            try
            {
                Conditions(item, slot, textbox, () => new[] { paragraphStyle }, display => run.Element(R.Ns + "Value").Value = display);
                ApplyObjectFormat(item, slot, textbox, boxStyle, new[] { paragraphStyle }, true, value);
                if (format.SingleLine)
                {
                    Styles.Set(textbox, "CanGrow", "false");
                }
                Styles.ApplyConditions(item, "FontColor/ConditionFormulas", runStyle, boxStyle, "TextRun/Style");
                foreach (XElement formatObject in (item.Find("FieldFormat")?.Elements() ?? Enumerable.Empty<XElement>()).ToList())
                {
                    string key = (string)formatObject.Attribute("key");
                    Styles.ApplyConditions(item, "FieldFormat/" + key + "/ConditionFormulas", runStyle, boxStyle, "TextRun/Style/Format");
                }
            }
            finally
            {
                _ctx.Context.CurrentFieldValue = null;
            }
            if (format.FixedSymbol != null && R.IsExpression(value))
            {
                _symbol = FixedSymbol(textbox, format, current);
            }
            RememberTextbox(slot, p.Name);
            return textbox;
        }

        // The textbox with a field's fixed currency symbol, added after the field (see ValueFormat.FixedSymbol).
        XElement _symbol;

        /// <summary>
        /// Crystal's fixed currency symbol sits at the field's left (or right) edge, apart from the number: a copy of the
        /// field's textbox with only the symbol, aligned to that edge, without border or background, hidden with the
        /// field and when the value is empty.
        /// </summary>
        XElement FixedSymbol(XElement textbox, ValueFormat format, string value)
        {
            var symbol = new XElement(textbox);
            symbol.SetAttributeValue("Name", _ctx.Names.Unique((string)textbox.Attribute("Name") + "_Symbol", "Textbox"));
            symbol.Elements(R.Ns + "HideDuplicates").Remove();
            symbol.Elements(R.Ns + "ActionInfo").Remove();
            symbol.Elements(R.Ns + "ToolTip").Remove();
            XElement run = symbol.Descendants(R.Ns + "TextRun").First();
            run.SetElementValue(R.Ns + "Value", format.FixedSymbol);
            run.Element(R.Ns + "Style")?.Element(R.Ns + "Format")?.Remove();
            foreach (XElement extra in symbol.Descendants(R.Ns + "TextRun").Skip(1).ToList())
            {
                extra.Remove();
            }
            XElement paragraphStyle = symbol.Descendants(R.Ns + "Paragraph").First().Element(R.Ns + "Style");
            if (paragraphStyle == null)
            {
                paragraphStyle = R.E("Style");
                symbol.Descendants(R.Ns + "Paragraph").First().Add(paragraphStyle);
            }
            Styles.Set(paragraphStyle, "TextAlign", format.FixedSymbolTrailing ? "Right" : "Left");
            XElement style = symbol.Element(R.Ns + "Style");
            style?.Element(R.Ns + "BackgroundColor")?.Remove();
            style?.Elements().Where(e => e.Name.LocalName.EndsWith("Border", StringComparison.Ordinal)).Remove();
            style?.AddFirst(R.E("Border", R.E("Style", "None")));
            XElement visibility = symbol.Element(R.Ns + "Visibility");
            string empty = "IsNothing(" + value + ")";
            string own = visibility?.Element(R.Ns + "Hidden")?.Value;
            visibility?.Remove();
            if (own != "true")
            {
                symbol.Add(R.E("Visibility", R.E("Hidden", own == null || own == "false" ? "=" + empty : "=(" + R.Body(own) + ") Or " + empty)));
            }
            else
            {
                symbol.Add(R.E("Visibility", R.E("Hidden", "true")));
            }
            return symbol;
        }

        void RememberTextbox(SectionSlot slot, string name)
        {
            if (slot.FirstTextbox == null)
            {
                slot.FirstTextbox = name;
            }
        }

        static void ReadingOrder(CNode item, string path, XElement boxStyle)
        {
            string order = item.Take(path, "Style/Direction");
            if (order != null && order.EndsWith("RightToLeft", StringComparison.Ordinal))
            {
                Styles.Set(boxStyle, "Direction", "RTL");
            }
        }

        void ApplyIndents(CNode owner, string path, XElement paragraphStyle, double fontSize)
        {
            CNode indents = owner.Obj(path);
            if (indents == null)
            {
                return;
            }
            double left = indents.TakeNumber("LeftIndent", "Paragraph/Style/LeftIndent") ?? 0;
            double right = indents.TakeNumber("RightIndent", "Paragraph/Style/RightIndent") ?? 0;
            double first = indents.TakeNumber("FirstLineIndent", "Paragraph/Style/HangingIndent") ?? 0;
            if (left != 0) Styles.Set(paragraphStyle, "LeftIndent", R.TwipsToPoints(left));
            if (right != 0) Styles.Set(paragraphStyle, "RightIndent", R.TwipsToPoints(right));
            if (first != 0) Styles.Set(paragraphStyle, "HangingIndent", R.TwipsToPoints(-first));

            double spacing = indents.PeekNumber("LineSpacing") ?? 1;
            string spacingType = indents.Peek("LineSpacingType") ?? "crLineSpacingTypeMultiple";
            if (Math.Abs(spacing - 1) < 0.001 && spacingType.EndsWith("Multiple", StringComparison.Ordinal))
            {
                indents.Take("LineSpacing", "Style/LineHeight", "single spacing (RDL default)");
                indents.Take("LineSpacingType", "Style/LineHeight", "single spacing (RDL default)");
            }
            else
            {
                double points = spacingType.EndsWith("Multiple", StringComparison.Ordinal) ? fontSize * 1.2 * spacing : spacing / R.TwipsPerPoint;
                Styles.Set(paragraphStyle, "LineHeight", R.Points(points));
                indents.Approx("LineSpacing", "Style/LineHeight", "line height in points");
                indents.Approx("LineSpacingType", "Style/LineHeight", "line height in points");
            }
        }

        /// <summary>
        /// The value expression of a field's data source: a database field, formula, parameter, running total, summary,
        /// GroupName or special field. <paramref name="type"/> is refined when the reference tells more.
        /// </summary>
        string TranslateDataSource(string dataSource, FieldScopeMode scope, string where, ref FormulaType type, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(dataSource))
            {
                error = "no data source";
                return null;
            }
            string special = SpecialField(dataSource.Trim(), ref type);
            if (special != null)
            {
                return special;
            }
            if (type == FormulaType.Unknown)
            {
                type = TypeOf(dataSource);
            }
            string value = _ctx.Formulas.Translate(dataSource, scope, where);
            error = _ctx.Formulas.LastError;
            return value;
        }

        /// <summary>Crystal special fields that are not formula functions: literals from the report, or RDL globals.</summary>
        string SpecialField(string name, ref FormulaType type)
        {
            switch (name)
            {
                case "ReportTitle":
                {
                    string title = _ctx.Information?.Peek("Title");
                    type = FormulaType.Text;
                    return title != null ? R.Literal(title) : "=Globals!ReportName";
                }
                case "FileAuthor":
                    type = FormulaType.Text;
                    return R.Literal(_ctx.Information?.Peek("Author") ?? string.Empty);
                case "ReportComments":
                    type = FormulaType.Text;
                    return R.Literal(_ctx.Information?.Peek("Comments") ?? string.Empty);
                case "FileName":
                    type = FormulaType.Text;
                    return "=Globals!ReportName";
                case "SelectionFormula":
                case "RecordSelection":
                    type = FormulaType.Text;
                    return R.Literal(_ctx.RecordSelection ?? string.Empty);
                case "GroupSelection":
                    type = FormulaType.Text;
                    return R.Literal(_ctx.GroupSelection ?? string.Empty);
                case "ContentLocale":
                    type = FormulaType.Text;
                    return "=User!Language";
                case "HorizontalPageNumber":
                    type = FormulaType.Number;
                    return "=Globals!PageNumber";
                case "GroupNumber":
                    type = FormulaType.Number;
                    return _ctx.InnermostGroupValue != null ? "=RunningValue(" + _ctx.InnermostGroupValue + ", CountDistinct, Nothing)" : "=RowNumber(Nothing)";
                case "ModificationDate":
                case "FileCreationDate":
                    type = FormulaType.Date;
                    return "=Today()";
                case "ModificationTime":
                    type = FormulaType.Time;
                    return "=Now()";
                case "PrintDate":
                case "DataDate":
                    type = FormulaType.Date;
                    return null;
                case "PrintTime":
                case "DataTime":
                    type = FormulaType.Time;
                    return null;
                case "PageNumber":
                case "TotalPageCount":
                case "RecordNumber":
                    type = FormulaType.Number;
                    return null;
                default:
                    return null;
            }
        }

        FormulaType TypeOf(string dataSource)
        {
            try
            {
                FormulaNode node = CrystalFormulaParser.Parse(dataSource);
                switch (node)
                {
                    case ReferenceNode reference:
                        switch (reference.Kind)
                        {
                            case ReferenceKind.Database: return _ctx.Context.GetFieldType(reference.Table, reference.Name);
                            case ReferenceKind.Formula: return _ctx.Context.GetFormulaType(reference.Name);
                            case ReferenceKind.Parameter: return _ctx.Context.GetParameter(reference.Name)?.Type ?? FormulaType.Unknown;
                            case ReferenceKind.RunningTotal: return FormulaType.Number;
                            case ReferenceKind.SqlExpression:
                                _ctx.Context.GetSqlExpressionField(reference.Name, out FormulaType sqlType);
                                return sqlType;
                        }
                        break;
                    case CallNode call when call.Name.Equals("GroupName", StringComparison.OrdinalIgnoreCase):
                        return FormulaType.Text;
                    case CallNode _:
                        return FormulaType.Number;
                }
            }
            catch (FormulaSyntaxException)
            {
            }
            return FormulaType.Unknown;
        }

        // ----- Text ----------------------------------------------------------------------------------------------------

        /// <summary>
        /// "Suppress embedded field blank lines": a line made only of embedded fields disappears when they are all empty.
        /// RDL cannot hide a paragraph, so the lines become one paragraph in which every line after the first starts with
        /// a line break that is written only when the line is not blank and some earlier line is not blank either.
        /// </summary>
        static void SuppressBlankLines(CNode item, List<(List<XElement> runs, string blank)> lines, List<XElement> paragraphs, List<XElement> paragraphStyles)
        {
            const string Key = "TextObjectFormat/EnableSuppressEmbedBlankLines";
            if (lines.Count == 0 || lines.All(l => l.blank == null))
            {
                item.Take(Key, "Paragraphs", "no line is made only of embedded fields; nothing to suppress");
                return;
            }
            var merged = new List<XElement>();
            var before = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    // Each Not parenthesised as a whole, as the formula emitter writes it: Bold Reports' parser fails on a
                    // bare Not after AndAlso.
                    string shown = (lines[i].blank == null ? "True" : "(Not (" + lines[i].blank + "))") + " AndAlso " +
                                   (before.Contains(null) ? "True" : "(Not (" + string.Join(" AndAlso ", before.Select(b => "(" + b + ")")) + "))");
                    XElement style = lines[i].runs.Select(r => r.Element(R.Ns + "Style")).FirstOrDefault(x => x != null);
                    merged.Add(R.E("TextRun", R.E("Value", "=IIf(" + shown + ", vbCrLf, \"\")"), style == null ? R.E("Style") : new XElement(style)));
                }
                // Move (not copy) the runs and the style: run and paragraph styles are still filled in by condition formulas.
                foreach (XElement run in lines[i].runs)
                {
                    run.Remove();
                    merged.Add(run);
                }
                before.Add(lines[i].blank);
            }
            XElement firstStyle = paragraphStyles[0];
            bool sameStyle = paragraphStyles.All(s => XNode.DeepEquals(s, firstStyle));
            firstStyle.Remove();
            paragraphs.Clear();
            paragraphs.Add(R.E("Paragraph", R.E("TextRuns", merged), firstStyle));
            paragraphStyles.RemoveRange(1, paragraphStyles.Count - 1);
            if (sameStyle)
            {
                item.Take(Key, "Paragraph/TextRuns", "the lines form one paragraph; a line of empty embedded fields gets no line break");
            }
            else
            {
                item.Approx(Key, "Paragraph/TextRuns", "the lines form one paragraph with the first line's alignment and indents; a line of empty embedded fields gets no line break");
            }
        }

        XElement MapText(CNode item, SectionSlot slot)
        {
            Placement p = Place(item, "Text");
            item.NotApplicable("FieldObjectName", "the field a heading labels (Crystal designer link)");
            var paragraphs = new List<XElement>();
            var paragraphStyles = new List<XElement>();
            var runStyles = new List<XElement>();
            var markerNotes = new List<string>();
            // Per line: its runs, and the VB condition under which it is blank (only embedded fields, all empty), or null.
            var textLines = new List<(List<XElement> runs, string blank)>();
            double objectSize = item.PeekNumber("FontColor/Font/Size") ?? 10;

            foreach (CNode paragraph in item.Items("Paragraphs"))
            {
                var paragraphStyle = R.E("Style");
                string alignment = paragraph.Peek("Alignment");
                if ((alignment ?? string.Empty).EndsWith("Justified", StringComparison.Ordinal))
                {
                    paragraph.Approx("Alignment", "Paragraph/Style/TextAlign", "justified text: RDL aligns left");
                }
                else
                {
                    paragraph.Take("Alignment", "Paragraph/Style/TextAlign");
                }
                if (alignment != null && !alignment.EndsWith("Default", StringComparison.Ordinal))
                {
                    Styles.Set(paragraphStyle, "TextAlign", Styles.HorizontalAlign(alignment));
                }
                paragraph.RecordObject("FontColor", MapStatus.Mapped, "TextRun/Style", "paragraph font; each text run carries its own font");
                ApplyIndents(paragraph, "IndentAndSpacingFormat", paragraphStyle, paragraph.PeekNumber("FontColor/Font/Size") ?? objectSize);
                paragraph.Take("ReadingOrder", "Textbox/Style/Direction");

                var runs = new List<XElement>();
                var fieldValues = new List<string>();
                bool fixedText = false;
                foreach (CNode element in paragraph.Items("ParagraphElements"))
                {
                    var runStyle = R.E("Style");
                    Styles.ApplyFont(element, "FontColor", runStyle, "TextRun/Style");
                    double spacing = element.PeekNumber("CharacterSpacing") ?? 0;
                    if (spacing == 0)
                    {
                        element.Take("CharacterSpacing", "TextRun/Style", "default spacing");
                    }
                    else
                    {
                        element.None("CharacterSpacing", "RDL has no character spacing");
                    }
                    string kind = (element.Take("Kind", "TextRun") ?? string.Empty).Replace("crParagraphElementKind", string.Empty);
                    string value;
                    bool html = false;
                    switch (kind)
                    {
                        case "Field":
                        {
                            FormulaType type = FormulaType.Unknown;
                            string elementSource = element.Peek("DataSource");
                            value = TranslateDataSource(elementSource, slot.Scope, slot.Name + "/" + p.Name, ref type, out string error);
                            bool formulaFailed = false;
                            if (value == null)
                            {
                                formulaFailed = true;
                                markerNotes.Add(FormatMarkerNote(elementSource, error));
                                element.None("DataSource", "value not translated: " + error);
                                value = IsVisibleMarker() ? VisibleFormulaMarkerValue : "=Nothing";
                            }
                            else
                            {
                                element.Take("DataSource", "TextRun/Value", value);
                            }
                            ValueFormat format = FormatMapper.Map(element, "FieldFormat", type, _ctx.Context);
                            if (!(formulaFailed && IsVisibleMarker()))
                            {
                                value = format.Apply(value);
                            }
                            html = format.Html;
                            if (format.Format != null)
                            {
                                Styles.Set(runStyle, "Format", format.Format);
                            }
                            Styles.Set(runStyle, "Calendar", format.Calendar);
                            Styles.Set(runStyle, "Language", format.Language);
                            if (R.IsExpression(value))
                            {
                                fieldValues.Add(R.Body(value));
                            }
                            else
                            {
                                fixedText |= value.Trim().Length > 0;
                            }
                            break;
                        }
                        case "Tab":
                            value = "\t";
                            element.Take("Text", "TextRun/Value", "tab");
                            break;
                        default:
                            string text = element.Take("Text", "TextRun/Value");
                            value = R.Literal(text);
                            fixedText |= (text ?? string.Empty).Trim().Length > 0;
                            break;
                    }
                    runStyles.Add(runStyle);
                    runs.Add(Run(value, runStyle, html));
                }
                if (runs.Count == 0)
                {
                    var runStyle = R.E("Style");
                    Styles.ApplyFont(paragraph, "FontColor", runStyle, "TextRun/Style");
                    runStyles.Add(runStyle);
                    runs.Add(Run(string.Empty, runStyle));
                }
                paragraphStyles.Add(paragraphStyle);
                paragraphs.Add(R.E("Paragraph", R.E("TextRuns", runs), paragraphStyle));
                textLines.Add((runs, fixedText || fieldValues.Count == 0 ? null
                    : string.Join(" AndAlso ", fieldValues.Select(v => "Trim(CStr(" + v + ") & \"\") = \"\""))));
            }
            if (paragraphs.Count == 0)
            {
                var runStyle = R.E("Style");
                Styles.ApplyFont(item, "FontColor", runStyle, "TextRun/Style");
                runStyles.Add(runStyle);
                var paragraphStyle = R.E("Style");
                paragraphStyles.Add(paragraphStyle);
                paragraphs.Add(R.E("Paragraph", R.E("TextRuns", Run(R.Literal(item.Take("Text", "TextRun/Value")), runStyle)), paragraphStyle));
            }
            else
            {
                item.Take("Text", "Paragraphs/TextRuns", "the text, carried run by run");
                item.RecordObject("FontColor/Font", MapStatus.Mapped, "TextRun/Style", "object font; each text run carries its own font");
                item.Take("FontColor/Color", "TextRun/Style/Color", "object colour; each text run carries its own colour");
            }

            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Textbox/Style");
            ReadingOrder(item, "ReadingOrder", boxStyle);
            XElement textbox = NewTextbox(p, paragraphs, boxStyle);
            if (markerNotes.Count > 0 && (IsVisibleMarker() || IsAnnotationMarker()))
            {
                textbox.Add(new XAttribute(R.Rd + "BoldMigrateMarker", string.Join("; ", markerNotes.Distinct(StringComparer.Ordinal))));
            }

            double lines = item.PeekNumber("MaxNumberOfLines") ?? 0;
            if (lines == 0)
            {
                item.Take("MaxNumberOfLines", "CanGrow", "no line limit");
            }
            else
            {
                item.None("MaxNumberOfLines", "RDL cannot limit a textbox to a number of lines");
            }
            if (item.PeekBool("TextObjectFormat/EnableSuppressEmbedBlankLines"))
            {
                SuppressBlankLines(item, textLines, paragraphs, paragraphStyles);
            }
            else
            {
                item.Take("TextObjectFormat/EnableSuppressEmbedBlankLines", "Paragraphs", "blank lines kept, as in Crystal");
            }
            if (item.TakeBool("TextObjectFormat/EnableSuppressIfDuplicated", "HideDuplicates") && _ctx.DataSetName != null)
            {
                textbox.Add(R.E("HideDuplicates", _ctx.DataSetName));
            }

            Conditions(item, slot, textbox, () => paragraphStyles.ToArray(), null);
            ApplyObjectFormat(item, slot, textbox, boxStyle, paragraphStyles.ToArray(), true, null);
            foreach (XElement runStyle in runStyles)
            {
                Styles.ApplyConditions(item, "FontColor/ConditionFormulas", runStyle, boxStyle, "TextRun/Style");
            }
            RememberTextbox(slot, p.Name);
            return textbox;
        }

        // ----- Lines and boxes -------------------------------------------------------------------------------------------

        static string LineStyle(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crLineStyle", string.Empty))
            {
                case "Double": return "Double";
                case "Dash":
                case "Dashed": return "Dashed";
                case "Dot":
                case "Dotted": return "Dotted";
                case "NoLine": return "None";
                default: return "Solid";
            }
        }

        static string LineWidth(double thickness) => R.Points(Math.Max(0.25, Math.Min(20, thickness / R.TwipsPerPoint)));

        void MapLine(CNode item, SectionSlot slot, IReadOnlyList<SectionSlot> bodySlots)
        {
            string baseName = item.Name;
            double left = item.TakeNumber("Left", "Left") ?? 0;
            double right = item.TakeNumber("Right", "Left+Width") ?? left;
            double top = item.TakeNumber("Top", "Top") ?? 0;
            double bottom = item.TakeNumber("Bottom", "Top+Height") ?? top;
            item.Take("Width", "Width");
            item.Take("Height", "Height");
            string style = LineStyle(item.Take("LineStyle", "Style/Border/Style"));
            string width = LineWidth(item.TakeNumber("LineThickness", "Style/Border/Width") ?? 20);
            string color = R.Color(item.Take("LineColor", "Style/Border/Color")) ?? "Black";
            bool extend = item.TakeBool("EnableExtendToBottomOfSection", "Height (to the section bottom)");
            // Recorded below with how the line is drawn (a ledger value keeps the status it is first recorded with).
            string endSection = item.Peek("EndSectionName");
            item.Take("Kind", "Line");
            item.Take("SectionName", "placed in the section's container");
            item.Take("SectionCode", "placed in the section's container");
            item.Take("Name", "@Name");
            item.RecordObject("Border", MapStatus.NotApplicable, null, "a line draws itself; the object border does not apply");

            XElement LineElement(string name, double t, double l, double h, double w)
            {
                var line = R.E("Line", new XAttribute("Name", name),
                    R.E("Top", R.Inches(t)), R.E("Left", R.Inches(l)), R.E("Height", R.Inches(h)), R.E("Width", R.Inches(w)),
                    R.E("Style", R.E("Border", R.E("Color", color), R.E("Style", style), R.E("Width", width))));
                return line;
            }

            var lines = new List<(SectionSlot slot, XElement line)>();
            SectionSlot end = endSection == null ? slot : bodySlots.FirstOrDefault(s => s.Name == endSection) ?? slot;
            SectionSlot footer = endSection == null || slot.AreaKind != "PageHeader" ? null
                : _ctx.Slots.FirstOrDefault(s => s.Name == endSection && s.AreaKind == "PageFooter");
            if (footer != null && Math.Abs(right - left) < 1 && !_ctx.IsSubreport)
            {
                // A vertical line from the page header down to the page footer, on every page: its part in the page header
                // section is a line there; in the rows below it and in the page footer it is drawn on their background
                // images (ReportMapper.PageRulesImages). A line item across a band's items would make Bold Reports move
                // them down (checked with SLI.rpt).
                lines.Add((slot, LineElement(_ctx.Names.Unique(baseName, "Line"), top, left, Math.Max(0, slot.Height - top), 0)));
                _ctx.PageRules.Add(new PageRule
                {
                    Header = slot, Footer = footer, Left = left, Top = top, Bottom = Math.Min(bottom, footer.Height), Color = color, Style = style,
                    Thickness = item.PeekNumber("LineThickness") ?? 20,
                });
                item.Approx("EndSectionName", "Line (page header) + Rectangle/Style/BackgroundImage (rows) + PageFooter/Style/BackgroundImage",
                    "line from the page header to the page footer: its part in the page header is a line, and in each row below it and in the page footer " +
                    "it is drawn on their background images; it stops at the last row where Crystal draws it on down to the page footer");
            }
            else if (Spanned(slot, end, bodySlots) == null)
            {
                double b = extend ? slot.Height : bottom;
                if (end != slot)
                {
                    item.Approx("EndSectionName", "Line", "line drawn within its first section only");
                }
                else
                {
                    item.Take("EndSectionName", "spans to that section");
                }
                lines.Add((slot, LineElement(_ctx.Names.Unique(baseName, "Line"), top, left, Math.Max(0, b - top), right - left)));
            }
            else
            {
                if (slot.BodyOrder < 0)
                {
                    item.Approx("EndSectionName", "Line",
                                "line from a page section down to that section: the page section's part of it is drawn on every page");
                }
                else
                {
                    item.Take("EndSectionName", "spans to that section");
                }
                // A line through several sections becomes one segment per section; adjacent rows join up as in Crystal.
                foreach (SectionSlot s in Spanned(slot, end, bodySlots))
                {
                    double t = s == slot ? top : 0;
                    double b = s == end ? (extend ? s.Height : bottom) : s.Height;
                    lines.Add((s, LineElement(_ctx.Names.Unique(baseName, "Line"), t, left, Math.Max(0, b - t), right - left)));
                }
            }

            XElement first = lines[0].line;
            Conditions(item, slot, first, null, null);
            ApplyObjectFormat(item, slot, first, Styles.Style(first), null, false, null);
            XElement visibility = first.Element(R.Ns + "Visibility");
            foreach ((SectionSlot s, XElement line) in lines)
            {
                if (line != first && visibility != null)
                {
                    line.Add(new XElement(visibility));
                }
                s.Items.Add(line);
            }
        }

        /// <summary>
        /// The sections a box or line is drawn across, first to last, or null when it is drawn in its own section
        /// only. A drawing that starts in a page header or footer is not in the body's running order, so it used to
        /// stop where it started; it now carries on through the body sections down to the one it ends in, which is
        /// what Crystal shows. The page section's own part is still drawn once per page, so the caller records that.
        /// </summary>
        static List<SectionSlot> Spanned(SectionSlot slot, SectionSlot end, IReadOnlyList<SectionSlot> bodySlots)
        {
            if (end == slot)
            {
                return null;
            }
            if (slot.BodyOrder < 0)
            {
                if (end.BodyOrder < 0)
                {
                    return null;
                }
                var sections = new List<SectionSlot> { slot };
                sections.AddRange(bodySlots.Where(s => s.BodyOrder >= 0 && s.BodyOrder <= end.BodyOrder));
                return sections;
            }
            return end.BodyOrder <= slot.BodyOrder ? null
                : bodySlots.Where(s => s.BodyOrder >= slot.BodyOrder && s.BodyOrder <= end.BodyOrder).ToList();
        }

        void MapBox(CNode item, SectionSlot slot, IReadOnlyList<SectionSlot> bodySlots)
        {
            string baseName = item.Name;
            double left = item.TakeNumber("Left", "Left") ?? 0;
            double right = item.TakeNumber("Right", "Left+Width") ?? left;
            double top = item.TakeNumber("Top", "Top") ?? 0;
            double bottom = item.TakeNumber("Bottom", "Top+Height") ?? top;
            item.Take("Width", "Width");
            item.Take("Height", "Height");
            string style = LineStyle(item.Take("LineStyle", "Style/Border/Style"));
            string width = LineWidth(item.TakeNumber("LineThickness", "Style/Border/Width") ?? 20);
            string color = R.Color(item.Take("LineColor", "Style/Border/Color")) ?? "Black";
            string fill = R.Color(item.Take("FillColor", "Style/BackgroundColor"));
            bool extend = item.TakeBool("EnableExtendToBottomOfSection", "Height (to the section bottom)");
            // Recorded below with how the box is drawn (a ledger value keeps the status it is first recorded with),
            // so that a box drawn in its first section only is not recorded as having spanned.
            string endSection = item.Peek("EndSectionName");
            double corner = Math.Max(item.PeekNumber("CornerEllipseHeight") ?? 0, item.PeekNumber("CornerEllipseWidth") ?? 0);
            if (corner > 0)
            {
                item.Approx("CornerEllipseHeight", "Rectangle", "rounded corners drawn square");
                item.Approx("CornerEllipseWidth", "Rectangle", "rounded corners drawn square");
            }
            else
            {
                item.Take("CornerEllipseHeight", "Rectangle", "square corners");
                item.Take("CornerEllipseWidth", "Rectangle", "square corners");
            }
            item.Take("Kind", "Rectangle");
            item.Take("SectionName", "placed in the section's container");
            item.Take("SectionCode", "placed in the section's container");
            item.Take("Name", "@Name");
            item.NotApplicable("EnableCloseAtPageBreak", "RDL draws each page's part of the box");
            item.RecordObject("Border", MapStatus.NotApplicable, null, "a box draws its own lines; the object border does not apply");

            XElement Box(string name, double t, double h, bool topLine, bool bottomLine)
            {
                var boxStyle = R.E("Style");
                Styles.SetBorders(boxStyle, color, style, style, topLine ? style : "None", bottomLine ? style : "None");
                foreach (XElement border in boxStyle.Elements())
                {
                    border.Add(R.E("Width", width));
                }
                Styles.Set(boxStyle, "BackgroundColor", fill);
                // A box spanning sections is drawn as one piece per section; a piece records the sides it continues
                // across, for the design comparison.
                string continues = string.Join(" ", new[] { topLine ? null : "top", bottomLine ? null : "bottom" }.Where(s => s != null));
                return R.E("Rectangle", new XAttribute("Name", name), new XAttribute(Styles.Box, "true"), R.E("ReportItems"),
                    R.E("KeepTogether", "true"),
                    R.E("Top", R.Inches(t)), R.E("Left", R.Inches(left)), R.E("Height", R.Inches(h)), R.E("Width", R.Inches(right - left)), boxStyle,
                    continues.Length == 0 ? null : R.E("CustomProperties", R.E("CustomProperty", R.E("Name", "RptToRdl.Continues"), R.E("Value", continues))));
            }

            var boxes = new List<(SectionSlot slot, XElement box)>();
            SectionSlot end = endSection == null ? slot : bodySlots.FirstOrDefault(s => s.Name == endSection) ?? slot;
            List<SectionSlot> spanned = Spanned(slot, end, bodySlots);
            if (spanned == null)
            {
                if (end != slot)
                {
                    item.Approx("EndSectionName", "Rectangle", "box drawn within its first section only");
                }
                else
                {
                    item.Take("EndSectionName", "spans to that section");
                }
                double b = extend ? slot.Height : bottom;
                boxes.Add((slot, Box(_ctx.Names.Unique(baseName, "Box"), top, Math.Max(0, b - top), true, true)));
            }
            else
            {
                if (slot.BodyOrder < 0)
                {
                    item.Approx("EndSectionName", "Rectangle",
                                "box from a page section down to that section: the page section's part of it is drawn on every page");
                }
                else
                {
                    item.Take("EndSectionName", "spans to that section");
                }
                foreach (SectionSlot s in spanned)
                {
                    double t = s == slot ? top : 0;
                    double b = s == end ? (extend ? s.Height : bottom) : s.Height;
                    boxes.Add((s, Box(_ctx.Names.Unique(baseName, "Box"), t, Math.Max(0, b - t), s == slot, s == end)));
                }
            }
            XElement first = boxes[0].box;
            Conditions(item, slot, first, null, null);
            ApplyObjectFormat(item, slot, first, Styles.Style(first), null, false, null);
            XElement visibility = first.Element(R.Ns + "Visibility");
            foreach ((SectionSlot s, XElement box) in boxes)
            {
                if (box != first && visibility != null)
                {
                    box.Add(new XElement(visibility));
                }
                s.Items.Add(R.Tidy(box));
            }
        }

        // ----- Pictures --------------------------------------------------------------------------------------------------

        XElement MapPicture(CNode item, SectionSlot slot)
        {
            Placement p = Place(item, "Picture");
            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Image/Style");
            XElement image;
            string location = item.Peek("GraphicLocationFormula/Text");
            item.NotApplicable("GraphicLocationFormula/Syntax", "Crystal syntax, translated to VB");
            item.NotApplicable("GraphicLocationFormula/FormulaNullTreatment", "null treatment");
            string external = FormulaService.IsBlank(location) ? null : _ctx.Formulas.Translate(location, slot.Scope, slot.Name + "/" + p.Name);
            if (external != null)
            {
                // Crystal takes a file path or a URL. Bold Reports loads external images only from http(s)://, ftp://,
                // mailto: and news: URLs, so the image is shown for those, and the picture's own (embedded) image (a
                // second image in the same place) for anything else, as Crystal does when the location is empty.
                string body = R.Body(external);
                string text = "LCase(Trim(CStr(" + body + ") & \"\"))";
                string url = "(" + string.Join(" Or ", new[] { "http://*", "https://*", "ftp://*", "mailto:*", "news:*" }.Select(prefix => text + " Like \"" + prefix + "\"")) + ")";
                external = "=IIf(" + url + ", Trim(CStr(" + body + ") & \"\"), Nothing)";
                item.Approx("GraphicLocationFormula/Text", "Image/Value (External)", "URLs are loaded; a file path shows the embedded picture, as Bold Reports loads external images only from URLs");
                image = R.E("Image", new XAttribute("Name", p.Name), R.E("Source", "External"), R.E("Value", external), R.E("Sizing", "Fit"), PositionElements(p), boxStyle);
                int document = _ctx.IsSubreport ? SubreportIndex() : 0;
                string fallback = _ctx.Images == null ? null : _ctx.Images.ImageFor(document, _ctx.PictureIndex++, out _);
                image.Add(R.E("Visibility", R.E("Hidden", "=IIf(" + url + ", False, True)")));
                if (fallback != null)
                {
                    _ctx.UsedImages.Add(fallback);
                    slot.Items.Add(R.E("Image", new XAttribute("Name", _ctx.Names.Unique(p.Name + "_Default", "Picture")), R.E("Source", "Embedded"), R.E("Value", fallback),
                        R.E("Sizing", "Fit"), PositionElements(p), new XElement(boxStyle), R.E("Visibility", R.E("Hidden", "=" + url))));
                    item.Take("PictureType", "Image (External), and the embedded picture when the location is not a URL");
                }
                else
                {
                    item.Take("PictureType", "Image (External)", "no embedded picture to show when the location is not a URL");
                }
            }
            else
            {
                if (!FormulaService.IsBlank(location))
                {
                    item.None("GraphicLocationFormula/Text", "picture location not translated: " + _ctx.Formulas.LastError + "; the embedded picture is shown");
                }
                int document = _ctx.IsSubreport ? SubreportIndex() : 0;
                bool exact = true;
                string name = _ctx.Images == null ? null : _ctx.Images.ImageFor(document, _ctx.PictureIndex++, out exact);
                if (name != null)
                {
                    _ctx.UsedImages.Add(name);
                    image = R.E("Image", new XAttribute("Name", p.Name), R.E("Source", "Embedded"), R.E("Value", name), R.E("Sizing", "Fit"), PositionElements(p), boxStyle);
                    item.Take("PictureType", "EmbeddedImage/MIMEType", exact ? "picture data embedded" : "picture matched to the embedded image by order");
                }
                else
                {
                    image = R.E("Rectangle", new XAttribute("Name", p.Name), R.E("ReportItems"), PositionElements(p), boxStyle);
                    item.None("PictureType", "the picture's data was not found in the .rpt container");
                }
            }
            item.Take("OriginalWidth", "Image/Sizing", "Fit: scaled to the object size, as Crystal's scaling does");
            item.Take("OriginalHeight", "Image/Sizing", "Fit: scaled to the object size, as Crystal's scaling does");
            item.Take("XScaling", "Image/Sizing", "Fit");
            item.Take("YScaling", "Image/Sizing", "Fit");
            CNode crop = item.Obj("PictureFormat");
            if (crop != null)
            {
                bool cropped = new[] { "LeftCropping", "RightCropping", "TopCropping", "BottomCropping" }.Any(k => (crop.PeekNumber(k) ?? 0) != 0);
                crop.Rest(cropped ? MapStatus.Approximated : MapStatus.Mapped, "Image/Sizing", cropped ? "cropping not applied; the whole picture is scaled" : "no cropping");
            }
            Conditions(item, slot, image, null, null);
            ApplyObjectFormat(item, slot, image, boxStyle, null, false, null);
            return R.Tidy(image);
        }

        /// <summary>
        /// This subreport's position (1-based) among the subreports that have pictures: only those have a "Subdocument n"
        /// storage with embedded images, in the same order.
        /// </summary>
        int SubreportIndex()
        {
            XElement report = _ctx.Report.Element;
            bool HasPictures(XElement r) => r.Descendants("ReportItem").Any(i => (string)i.Attribute("kind") == "crReportObjectKindPicture");
            return report.ElementsBeforeSelf("Subreport").Count(HasPictures) + 1;
        }

        XElement MapBlob(CNode item, SectionSlot slot)
        {
            Placement p = Place(item, "Picture");
            FormulaType type = FormulaType.Unknown;
            // The engine's object model calls the field DataSource, the report application server's DataSourceName.
            string source = item.Peek("DataSource") ?? item.Peek("DataSourceName");
            string value = TranslateDataSource(source, slot.Scope, slot.Name + "/" + p.Name, ref type, out string error);
            item.Take("DataSource", "Image/Value (Database)", value);
            item.Take("DataSourceName", "Image/Value (Database)", value);
            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Image/Style");
            var image = R.E("Image", new XAttribute("Name", p.Name), R.E("Source", "Database"), R.E("Value", value ?? "=Nothing"),
                R.E("MIMEType", "image/bmp"), R.E("Sizing", "Fit"), PositionElements(p), boxStyle);
            item.Approx("FieldValueType", "Image/MIMEType", "image type assumed BMP (Crystal's default for blob pictures)");
            item.Take("OriginalWidth", "Image/Sizing", "Fit: scaled to the object size, as Crystal's scaling does");
            item.Take("OriginalHeight", "Image/Sizing", "Fit: scaled to the object size, as Crystal's scaling does");
            item.Take("XScaling", "Image/Sizing", "Fit");
            item.Take("YScaling", "Image/Sizing", "Fit");
            CNode crop = item.Obj("PictureFormat");
            if (crop != null)
            {
                bool cropped = new[] { "LeftCropping", "RightCropping", "TopCropping", "BottomCropping" }.Any(k => (crop.PeekNumber(k) ?? 0) != 0);
                crop.Rest(cropped ? MapStatus.Approximated : MapStatus.Mapped, "Image/Sizing", cropped ? "cropping not applied; the whole picture is scaled" : "no cropping");
            }
            Conditions(item, slot, image, null, null);
            ApplyObjectFormat(item, slot, image, boxStyle, null, false, null);
            return R.Tidy(image);
        }

        // ----- Subreports ------------------------------------------------------------------------------------------------

        XElement MapSubreport(CNode item, SectionSlot slot)
        {
            Placement p = Place(item, "Subreport");
            string subreportName = item.Take("SubreportName", "Subreport/ReportName");
            string reportName = _ctx.SubreportReportName(subreportName);
            item.NotApplicable("IsImported", "the subreport is converted to its own RDL file");
            item.NotApplicable("EnableReimport", "the subreport is converted to its own RDL file");
            if (File.Exists(item.Peek("SubreportLocation") ?? string.Empty))
            {
                item.Take("SubreportLocation", "Subreport/ReportName", "the child RDL file is named after the imported .rpt");
            }
            else
            {
                item.NotApplicable("SubreportLocation", "the imported .rpt is not at this path here; the child RDL file is named after the subreport");
            }

            var parameters = new List<XElement>();
            foreach (CNode link in item.Items("SubreportLinks"))
            {
                string linked = (link.Take("LinkedParameterName", "Subreport/Parameters/Parameter/@Name") ?? string.Empty).Trim();
                string source = link.Peek("MainReportFieldName");
                link.Take("SubreportFieldName", "subreport record selection uses the parameter");
                string parameterName = RdlNames.Parameter(linked.Trim('{', '}').TrimStart('?'));
                string value = _ctx.Formulas.Translate(source, slot.Scope, slot.Name + "/" + p.Name + " link");
                if (value == null)
                {
                    link.None("MainReportFieldName", "link value not translated: " + _ctx.Formulas.LastError);
                    continue;
                }
                link.Take("MainReportFieldName", "Subreport/Parameters/Parameter/Value", value);
                if (parameters.All(x => (string)x.Attribute("Name") != parameterName))
                {
                    parameters.Add(R.E("Parameter", new XAttribute("Name", parameterName), R.E("Value", value)));
                }
            }

            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Subreport/Style");
            XElement element;
            if (item.PeekBool("EnableOnDemand"))
            {
                // An on-demand subreport is a link that opens the subreport: a drillthrough action.
                item.Take("EnableOnDemand", "Textbox with a Drillthrough action");
                var drill = R.E("Drillthrough", R.E("ReportName", reportName),
                    parameters.Count == 0 ? null : R.E("Parameters", parameters.Select(x => R.E("Parameter", new XAttribute("Name", (string)x.Attribute("Name")), R.E("Value", x.Element(R.Ns + "Value").Value)))));
                var runStyle = R.E("Style", R.E("Color", "Blue"), R.E("TextDecoration", "Underline"));
                element = NewTextbox(p, new[] { R.E("Paragraph", R.E("TextRuns", Run(R.Literal(subreportName), runStyle)), R.E("Style")) }, boxStyle);
                SetAction(element, drill);
                Conditions(item, slot, element, null, null);
                ApplyObjectFormat(item, slot, element, boxStyle, null, false, null);
                return element;
            }
            item.Take("EnableOnDemand", "Subreport", "rendered in place");
            element = R.E("Subreport", new XAttribute("Name", p.Name), R.E("ReportName", reportName),
                parameters.Count == 0 ? null : R.E("Parameters", parameters),
                R.E("KeepTogether", "true"),
                PositionElements(p), boxStyle);
            Conditions(item, slot, element, null, null);
            ApplyObjectFormat(item, slot, element, boxStyle, null, false, null);
            return R.Tidy(element);
        }

        // ----- Cross tabs ---------------------------------------------------------------------------------------------

        /// <summary>
        /// One axis of a cross tab (rows or columns): its groups, outermost first, and where their totals print. A body
        /// row or column is identified by its level, the number of groups that fix it: all of them for the values, g + 1
        /// for group g's total, 0 for the grand total.
        /// </summary>
        sealed class CrossTabAxis
        {
            public string Name;                                       // "Row" or "Column"
            public List<CNode> Groups;
            public List<string> Values = new List<string>();          // each group's value: group, sort and header expression
            public List<string> Sorts = new List<string>();           // "Descending", "None" (data order) or null (ascending)
            public List<string> Names = new List<string>();           // RDL group names
            public List<string> Subtotals = new List<string>();       // where group g's total prints inside it: "before", "after" or null
            public string Grand;                                      // where the grand total prints: "before", "after" or null
            public Dictionary<int, CNode> Kinds = new Dictionary<int, CNode>(); // the measured body rows or columns by level

            public bool IsRow => Name == "Row";

            /// <summary>The body rows or columns in hierarchy order, as levels.</summary>
            public List<int> Leaves()
            {
                int n = Groups.Count;
                if (n == 0)
                {
                    return new List<int> { 0 };
                }
                List<int> Inside(int g) => g == n - 1 ? new List<int> { n } : Place(Inside(g + 1), g + 1, Subtotals[g]);
                return Place(Inside(0), 0, Grand);
            }

            static List<int> Place(List<int> inner, int total, string where) =>
                where == "before" ? new[] { total }.Concat(inner).ToList() : where == "after" ? inner.Concat(new[] { total }).ToList() : inner;
        }

        /// <summary>
        /// A cross tab with a recovered definition (row and column groups, summaries) becomes an RDL matrix: a dynamic
        /// member per group with its value header, each group's total as a static member inside it before or after the
        /// next group (rows kept with the group), the grand totals as top-level static members, and one body row and
        /// column per kind with every summary in its own paragraph. Sizes, fonts, alignment, labels and cell margins come
        /// from the recovery's measurement of Crystal's own rendering where it has them.
        /// </summary>
        XElement MapCrossTab(CNode item, SectionSlot slot)
        {
            CNode definition = item.Obj("CrossTabDefinition");
            var rows = definition?.Items("RowGroups").ToList() ?? new List<CNode>();
            var columns = definition?.Items("ColumnGroups").ToList() ?? new List<CNode>();
            var summaries = definition?.Items("Summaries").ToList() ?? new List<CNode>();
            if (definition == null || _ctx.DataSetName == null || rows.Concat(columns).Any(g => g.Peek("Field") == null) || summaries.Count == 0)
            {
                return MapPlaceholder(item, slot, "Crosstab");
            }

            Placement p = Place(item, "CrossTab");
            string where = slot.Name + "/" + p.Name;
            CNode style = item.Obj("CrossTabFormat/CrossTabStyle");
            bool grid = style?.TakeBool("EnableShowGrid", "Tablix cell borders", true) ?? true;
            bool margins = style?.TakeBool("EnableShowCellMargins", "Tablix cell padding", true) ?? true;
            bool noRowTotal = style?.TakeBool("EnableSuppressRowGrandTotals", "Tablix total row") ?? false;
            bool noColumnTotal = style?.TakeBool("EnableSuppressColumnGrandTotals", "Tablix total column") ?? false;
            string rowTotalColor = R.Color(style?.Take("RowGrandTotalColor", "total row BackgroundColor"));
            string columnTotalColor = R.Color(style?.Take("ColumnGrandTotalColor", "total column BackgroundColor"));
            bool repeatLabels = style?.TakeBool("EnableRepeatRowLabels", "Tablix/RepeatRowHeaders") ?? false;
            style?.Take("EnableSuppressEmptyRows", "Tablix rows", "RDL creates rows only for values that have data");
            style?.Take("EnableSuppressEmptyColumns", "Tablix columns", "RDL creates columns only for values that have data");
            style?.Take("EnableKeepColumnsTogether", "Tablix/KeepTogether");

            var headerFormats = new Dictionary<CNode, string>();
            CrossTabAxis Axis(string name, List<CNode> groups, string grandKey, bool suppressed)
            {
                var axis = new CrossTabAxis { Name = name, Groups = groups };
                string target = "Tablix " + name.ToLowerInvariant() + " group";
                foreach (CNode g in groups)
                {
                    string value = _ctx.Formulas.Translate(g.Peek("Field"), FieldScopeMode.Row, where + " " + name.ToLowerInvariant());
                    g.Take("Field", target, value);
                    value = value ?? "=Nothing";
                    // A date group groups, sorts and prints by the period the date falls in, as a report group does.
                    string date = g.Peek("DateCondition");
                    if (date != null)
                    {
                        (string period, bool exact) = LayoutMapper.DatePeriod(date, R.Body(value));
                        value = "=" + period;
                        if (exact)
                        {
                            g.Take("DateCondition", target + " GroupExpression, SortExpression and header Value", value);
                        }
                        else
                        {
                            g.Approx("DateCondition", target + " GroupExpression, SortExpression and header Value", "period approximated: " + value);
                        }
                    }
                    string condition = g.Peek("Condition");
                    if (condition != null && int.TryParse(condition, NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && (c & 0xFF) != 0)
                    {
                        g.Approx("Condition", target + " GroupExpression", "grouped on every change of the value; Crystal's boolean condition (" + c.ToString(CultureInfo.InvariantCulture) + ") is not reproduced");
                    }
                    else
                    {
                        g.Take("Condition", target + " GroupExpression", "on any change of the value");
                    }
                    string sort = g.Peek("SortDirection") ?? "Ascending";
                    if (sort == "Specified")
                    {
                        g.Approx("SortDirection", target + " SortExpressions", "specified order: sorted ascending");
                    }
                    else
                    {
                        g.Take("SortDirection", target + " SortExpressions", sort == "Original" ? "no sort: data order" : null);
                    }
                    headerFormats[g] = g.Take("HeaderFormat", target + " header TextRun/Style/Format");
                    axis.Values.Add(value);
                    axis.Sorts.Add(sort == "Descending" ? "Descending" : sort == "Original" ? "None" : null);
                    axis.Names.Add(_ctx.Names.Unique(p.Name + "_" + name + axis.Values.Count.ToString(CultureInfo.InvariantCulture), name));
                    string subtotal = g.Take("Subtotal", target + " total: static TablixMember inside the group") ?? "none";
                    axis.Subtotals.Add(subtotal == "none" ? null : subtotal);
                }
                string grand = suppressed ? "none" : definition.Take(grandKey, "Tablix " + name.ToLowerInvariant() + " grand total: top-level static TablixMember") ?? "after";
                axis.Grand = grand == "none" ? null : grand;
                foreach (CNode kind in definition.Items(name + "s"))
                {
                    if (int.TryParse(kind.Take("Level", "Tablix" + name + " kind (" + name.ToLowerInvariant() + " level)"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                    {
                        axis.Kinds[level] = kind;
                    }
                }
                return axis;
            }
            CrossTabAxis rowAxis = Axis("Row", rows, "RowGrandTotal", noRowTotal);
            CrossTabAxis columnAxis = Axis("Column", columns, "ColumnGrandTotal", noColumnTotal);
            List<int> rowLeaves = rowAxis.Leaves(), columnLeaves = columnAxis.Leaves();

            var values = new List<(string value, string format)>();
            foreach (CNode s in summaries)
            {
                string operation = s.Peek("Operation");
                string function = AggregateName(operation);
                string field = _ctx.Formulas.Translate(s.Peek("Field"), FieldScopeMode.Row, where + " summary");
                if (function == null || field == null)
                {
                    s.Rest(MapStatus.NoEquivalent, null, function == null ? "summary operation " + operation + " has no RDL aggregate" : "summary field not translated: " + _ctx.Formulas.LastError);
                    continue;
                }
                string aggregate = function + "(" + R.Body(field) + ")";
                // Crystal prints 0 where no rows meet; RDL's aggregate of no rows is Nothing.
                string value = operation == "Sum" || operation == "Average" || operation == "Count" || operation == "DistinctCount"
                    ? "=IIf(IsNothing(" + aggregate + "), 0, " + aggregate + ")"
                    : "=" + aggregate;
                s.Take("Field", "Tablix cell TextRun/Value", value);
                s.Take("Operation", "Tablix cell TextRun/Value", value);
                values.Add((value, s.Take("Format", "Tablix cell TextRun/Style/Format")));
                if (s.Peek("Label") != null)
                {
                    s.Approx("Label", "Tablix", "the summary label is not shown (no header level for summary labels)");
                }
                if (s.Peek("PercentOf") != null)
                {
                    s.Approx("PercentOf", "Tablix cell TextRun/Value", "shown as the summary's value: Crystal shows it as a percentage of the " + s.Peek("PercentOf") + " total");
                }
            }
            if (values.Count == 0)
            {
                return MapPlaceholder(item, slot, "Crosstab");
            }
            if (definition.Peek("SummaryLabels") != null)
            {
                definition.Approx("SummaryLabels", "Tablix", "the summary labels are not shown; the summaries stack in each cell");
            }

            // Sizes: Crystal's measured header columns and rows and body kinds, else the design size shared out evenly.
            int headerColumns = rows.Count, headerRows = columns.Count;
            double evenWidth = p.Width / Math.Max(1, headerColumns + columnLeaves.Count);
            double evenHeight = p.Height / Math.Max(1, headerRows + rowLeaves.Count);
            bool measured = rows.Concat(columns).All(g => g.PeekNumber("Size").HasValue)
                && rowLeaves.All(l => rowAxis.Kinds.ContainsKey(l) && rowAxis.Kinds[l].PeekNumber("Size").HasValue)
                && columnLeaves.All(l => columnAxis.Kinds.ContainsKey(l) && columnAxis.Kinds[l].PeekNumber("Size").HasValue);
            double HeaderSize(CrossTabAxis axis, int k) => measured
                ? axis.Groups[k].TakeNumber("Size", axis.IsRow ? "TablixRowHierarchy TablixHeader/Size (header column width)" : "TablixColumnHierarchy TablixHeader/Size (header row height)").Value
                : axis.IsRow ? evenWidth : evenHeight;
            double LeafSize(CrossTabAxis axis, int level) => measured
                ? axis.Kinds[level].TakeNumber("Size", axis.IsRow ? "TablixRow/Height" : "TablixColumn/Width").Value
                : axis.IsRow ? evenHeight : evenWidth;
            double? marginX = definition.PeekNumber("MarginX"), marginY = definition.PeekNumber("MarginY");
            string paddingX = margins && marginX.HasValue ? R.TwipsToPoints(marginX.Value) : margins ? "2pt" : "0pt";
            string paddingY = margins && marginY.HasValue ? R.TwipsToPoints(marginY.Value) : margins ? "2pt" : "0pt";
            // RDL lays text out in taller lines than Crystal (Arial 10pt: Bold about 12.6pt, Crystal 11.5pt), so a bottom
            // padding as deep as Crystal's margin would grow every measured row past Crystal's height.
            string paddingBottom = marginY.HasValue && measured ? "0pt" : paddingY;
            definition.Take("MarginX", "Tablix cell Textbox/Style/PaddingLeft and PaddingRight", paddingX);
            if (paddingBottom == paddingY)
            {
                definition.Take("MarginY", "Tablix cell Textbox/Style/PaddingTop and PaddingBottom", paddingY);
            }
            else
            {
                definition.Approx("MarginY", "Tablix cell Textbox/Style/PaddingTop", "PaddingTop " + paddingY + ", PaddingBottom 0pt: RDL's taller text lines would otherwise grow the rows past Crystal's heights");
            }
            bool cornerLines = !string.Equals(definition.Take("CornerLines", "TablixCorner cell borders"), "false", StringComparison.Ordinal);

            var cellFonts = new Dictionary<(int, int, int), CNode>();
            foreach (CNode cell in definition.Items("Cells"))
            {
                int Key(string key) => int.TryParse(cell.Take(key, "Tablix body cell (" + key.ToLowerInvariant() + ")"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) ? k : -1;
                cellFonts[(Key("Row"), Key("Column"), Key("Summary"))] = cell;
            }

            // A text run in Crystal's measured font, else Arial 9pt (bold for totals); the paragraph in its alignment.
            XElement Paragraph(string value, string format, CNode font, bool fallbackBold, string target)
            {
                var runStyle = R.E("Style");
                var paragraphStyle = R.E("Style");
                if (font != null && font.Peek("FontFamily") != null)
                {
                    Styles.Set(runStyle, "FontFamily", font.Take("FontFamily", target + " TextRun/Style/FontFamily"));
                    Styles.Set(runStyle, "FontSize", font.Peek("FontSize") == null ? null : font.Take("FontSize", target + " TextRun/Style/FontSize") + "pt");
                    Styles.Set(runStyle, "FontWeight", font.TakeBool("Bold", target + " TextRun/Style/FontWeight") ? "Bold" : "Normal");
                    Styles.Set(runStyle, "FontStyle", font.TakeBool("Italic", target + " TextRun/Style/FontStyle") ? "Italic" : "Normal");
                    bool underline = font.TakeBool("Underline", target + " TextRun/Style/TextDecoration");
                    bool strike = font.PeekBool("Strikeout");
                    if (underline && strike)
                    {
                        font.Approx("Strikeout", target + " TextRun/Style/TextDecoration", "RDL allows one decoration; underline kept");
                    }
                    else
                    {
                        font.Take("Strikeout", target + " TextRun/Style/TextDecoration");
                    }
                    Styles.Set(runStyle, "TextDecoration", underline ? "Underline" : strike ? "LineThrough" : "None");
                    Styles.Set(runStyle, "Color", font.Take("Color", target + " TextRun/Style/Color"));
                }
                else
                {
                    Styles.Set(runStyle, "FontFamily", "Arial");
                    Styles.Set(runStyle, "FontSize", "9pt");
                    Styles.Set(runStyle, "FontWeight", fallbackBold ? "Bold" : null);
                }
                Styles.Set(runStyle, "Format", format);
                string align = font?.Peek("Align");
                if (align == "justify")
                {
                    font.Approx("Align", target + " Paragraph/Style/TextAlign", "justified text: RDL aligns left");
                }
                else if (align != null)
                {
                    font.Take("Align", target + " Paragraph/Style/TextAlign");
                }
                Styles.Set(paragraphStyle, "TextAlign", align == "right" ? "Right" : align == "center" ? "Center" : align == null ? null : "Left");
                return R.E("Paragraph", R.E("TextRuns", R.E("TextRun", R.E("Value", value), runStyle)), paragraphStyle);
            }

            int cellIndex = 0;
            // hidden: border sides not drawn (a total label and the empty headers after it print as one merged cell).
            XElement Cell(IEnumerable<XElement> paragraphs, string background, bool borders, params string[] hidden)
            {
                var cellStyle = R.E("Style");
                if (borders)
                {
                    string Side(string side) => hidden.Contains(side) ? "None" : "Solid";
                    Styles.SetBorders(cellStyle, "Black", Side("Left"), Side("Right"), Side("Top"), Side("Bottom"));
                }
                Styles.Set(cellStyle, "BackgroundColor", background);
                Styles.Set(cellStyle, "PaddingLeft", paddingX);
                Styles.Set(cellStyle, "PaddingRight", paddingX);
                Styles.Set(cellStyle, "PaddingTop", paddingY);
                Styles.Set(cellStyle, "PaddingBottom", paddingBottom);
                string name = _ctx.Names.Unique(p.Name + "_Cell" + (++cellIndex).ToString(CultureInfo.InvariantCulture), "Cell");
                return R.E("CellContents", R.E("Textbox", new XAttribute("Name", name), R.E("CanGrow", "true"), R.E("KeepTogether", "true"),
                    R.E("Paragraphs", paragraphs), R.RdE("DefaultName", name), cellStyle));
            }

            XElement Header(CrossTabAxis axis, int k, XElement paragraph, string background, params string[] hidden) =>
                R.E("TablixHeader", R.E("Size", R.Inches(HeaderSize(axis, k))), Cell(new[] { paragraph }, background, grid, hidden));

            // A total at `level` spans the header levels from there down: static members, the first one labelled.
            XElement TotalMember(CrossTabAxis axis, int level, string placement)
            {
                CNode kind = axis.Kinds.TryGetValue(level, out CNode k) ? k : null;
                string target = "Tablix " + axis.Name.ToLowerInvariant() + " total header";
                string recovered = level == 0 ? definition.Take(axis.Name + "TotalLabel", target + " TextRun/Value") : null;
                string label = kind?.Take("Label", target + " TextRun/Value") ?? recovered ?? "Total";
                string background = level == 0 ? (axis.IsRow ? rowTotalColor : columnTotalColor) : null;
                string inward = axis.IsRow ? "Right" : "Bottom", outward = axis.IsRow ? "Left" : "Top";
                int last = axis.Groups.Count - 1;
                XElement member = null;
                for (int h = last; h >= level; h--)
                {
                    var hidden = new List<string>();
                    if (h < last)
                    {
                        hidden.Add(inward);
                    }
                    if (h > level)
                    {
                        hidden.Add(outward);
                    }
                    XElement paragraph = Paragraph(h == level ? R.Literal(label) : string.Empty, null, kind, level == 0 && h == level, target);
                    member = R.E("TablixMember", Header(axis, h, paragraph, background, hidden.ToArray()), member == null ? null : R.E("TablixMembers", member),
                        axis.IsRow && h == level ? R.E("KeepWithGroup", placement == "before" ? "After" : "Before") : null);
                }
                return member;
            }

            // Group g's member: its value header, and inside it group g + 1's member with group g's total before or after it.
            XElement GroupMember(CrossTabAxis axis, int g)
            {
                CNode group = axis.Groups[g];
                string value = axis.Values[g];
                string target = "Tablix " + axis.Name.ToLowerInvariant() + " group header";
                string background = R.Color(group.Peek("BackgroundColor"));
                if (background != null)
                {
                    group.Approx("BackgroundColor", target + " Textbox/Style/BackgroundColor", "applied to the group's header cells");
                }
                var inner = new List<XElement>();
                if (g + 1 < axis.Groups.Count)
                {
                    inner.Add(GroupMember(axis, g + 1));
                    string placement = axis.Subtotals[g];
                    if (placement != null)
                    {
                        inner.Insert(placement == "before" ? 0 : 1, TotalMember(axis, g + 1, placement));
                    }
                }
                string sort = axis.Sorts[g];
                return R.E("TablixMember",
                    R.E("Group", new XAttribute("Name", axis.Names[g]), R.E("GroupExpressions", R.E("GroupExpression", value))),
                    sort == "None" ? null : R.E("SortExpressions", R.E("SortExpression", R.E("Value", value), sort == null ? null : R.E("Direction", sort))),
                    Header(axis, g, Paragraph(value, headerFormats[group], group, false, target), background),
                    inner.Count == 0 ? null : R.E("TablixMembers", inner));
            }

            List<XElement> Members(CrossTabAxis axis)
            {
                if (axis.Groups.Count == 0)
                {
                    return new List<XElement> { R.E("TablixMember") };
                }
                var members = new List<XElement> { GroupMember(axis, 0) };
                if (axis.Grand != null)
                {
                    members.Insert(axis.Grand == "before" ? 0 : 1, TotalMember(axis, 0, axis.Grand));
                }
                return members;
            }
            List<XElement> columnMembers = Members(columnAxis), rowMembers = Members(rowAxis);

            // Body: a row per row kind, a column per column kind, every summary in its own paragraph.
            var bodyRows = new List<XElement>();
            foreach (int r in rowLeaves)
            {
                var cells = new List<XElement>();
                foreach (int c in columnLeaves)
                {
                    bool total = (rows.Count > 0 && r < rows.Count) || (columns.Count > 0 && c < columns.Count);
                    string background = rows.Count > 0 && r == 0 ? rowTotalColor : columns.Count > 0 && c == 0 ? columnTotalColor : null;
                    var paragraphs = values.Select((v, i) => Paragraph(v.value, v.format, cellFonts.TryGetValue((r, c, i), out CNode font) ? font : null, total, "Tablix cell")).ToList();
                    cells.Add(R.E("TablixCell", Cell(paragraphs, background, grid)));
                }
                bodyRows.Add(R.E("TablixRow", R.E("Height", R.Inches(LeafSize(rowAxis, r))), R.E("TablixCells", cells)));
            }

            XElement corner = null;
            if (headerRows > 0 && headerColumns > 0)
            {
                corner = R.E("TablixCorner", R.E("TablixCornerRows", Enumerable.Range(0, headerRows).Select(r =>
                    R.E("TablixCornerRow", Enumerable.Range(0, headerColumns).Select(c =>
                        R.E("TablixCornerCell", Cell(new[] { Paragraph(string.Empty, null, null, false, "Tablix corner") }, null, grid && cornerLines)))))));
            }

            var tablixStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", tablixStyle, "Tablix/Style");
            var tablix = R.E("Tablix", new XAttribute("Name", p.Name),
                corner,
                R.E("TablixBody",
                    R.E("TablixColumns", columnLeaves.Select(c => R.E("TablixColumn", R.E("Width", R.Inches(LeafSize(columnAxis, c)))))),
                    R.E("TablixRows", bodyRows)),
                R.E("TablixColumnHierarchy", R.E("TablixMembers", columnMembers)),
                R.E("TablixRowHierarchy", R.E("TablixMembers", rowMembers)),
                repeatLabels ? R.E("RepeatRowHeaders", "true") : null,
                R.E("RepeatColumnHeaders", "true"),
                R.E("DataSetName", _ctx.DataSetName),
                PositionElements(p),
                tablixStyle);
            foreach (XElement note in definition.Element.Elements("Value").Where(e => (string)e.Attribute("key") == "RecoveryNote"))
            {
                item.Ledger?.Set(note, MapStatus.NotApplicable, null, "a note of the cross-tab recovery");
            }
            definition.Rest(MapStatus.Mapped, "Tablix", "recovered cross-tab definition");
            Conditions(item, slot, tablix, null, null);
            ApplyObjectFormat(item, slot, tablix, tablixStyle, null, false, null);
            item.RecordObject("CrossTabFormat", MapStatus.Mapped, "Tablix", "cross-tab format");
            item.Rest(MapStatus.Mapped, "Tablix", "cross-tab property");
            return R.Tidy(tablix);
        }

        static string AggregateName(string operation)
        {
            switch (operation)
            {
                case "Sum": return "Sum";
                case "Average": return "Avg";
                case "Maximum": return "Max";
                case "Minimum": return "Min";
                case "Count": return "Count";
                case "DistinctCount": return "CountDistinct";
                case "SampleStandardDeviation": return "StDev";
                case "PopStandardDeviation": return "StDevP";
                case "SampleVariance": return "Var";
                case "PopVariance": return "VarP";
                default: return null;
            }
        }

        // ----- Objects without an RDL equivalent ------------------------------------------------------------------------

        XElement MapPlaceholder(CNode item, SectionSlot slot, string kind)
        {
            Placement p = Place(item, kind);
            var boxStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", boxStyle, "Rectangle/Style");
            var rectangle = R.E("Rectangle", new XAttribute("Name", p.Name), R.E("ReportItems"), PositionElements(p), boxStyle);
            Conditions(item, slot, rectangle, null, null);
            ApplyObjectFormat(item, slot, rectangle, boxStyle, null, false, null);
            string reason = kind == "Crosstab"
                ? "the Crystal runtime does not expose a cross-tab's rows, columns and summaries; a rectangle keeps its place and border"
                : "Crystal " + kind + " object has no RDL equivalent; a rectangle keeps its place and border";
            item.Rest(MapStatus.NoEquivalent, "Rectangle", reason);
            return R.Tidy(rectangle);
        }
    }
}
