using System;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Crystal font, colour, border and alignment → RDL Style elements.</summary>
    internal static class Styles
    {
        public static XElement Style(XElement owner)
        {
            XElement style = owner.Element(R.Ns + "Style");
            if (style == null)
            {
                style = R.E("Style");
                owner.Add(style);
            }
            return style;
        }

        /// <summary>Sets (or replaces) a style property. Null values leave the RDL default.</summary>
        public static void Set(XElement style, string name, string value)
        {
            if (value == null)
            {
                return;
            }
            XElement existing = style.Element(R.Ns + name);
            if (existing != null)
            {
                existing.Value = value;
            }
            else
            {
                style.Add(R.E(name, value));
            }
        }

        public static string Get(XElement style, string name) => style.Element(R.Ns + name)?.Value;

        /// <summary>Applies a Crystal FontColor object (font and colour) to an RDL style.</summary>
        public static void ApplyFont(CNode owner, string path, XElement style, string target)
        {
            CNode font = owner.Obj(path);
            if (font == null)
            {
                return;
            }
            Set(style, "FontFamily", font.Take("Font/Name", target + "/FontFamily"));
            double? size = font.TakeNumber("Font/Size", target + "/FontSize");
            if (size.HasValue)
            {
                Set(style, "FontSize", R.Points(size.Value));
            }
            bool bold = font.TakeBool("Font/Bold", target + "/FontWeight");
            double? weight = font.TakeNumber("Font/Weight", target + "/FontWeight");
            Set(style, "FontWeight", WeightName(weight, bold));
            Set(style, "FontStyle", font.TakeBool("Font/Italic", target + "/FontStyle") ? "Italic" : "Normal");
            bool underline = font.TakeBool("Font/Underline", target + "/TextDecoration");
            bool strike = font.PeekBool("Font/Strikethrough");
            if (underline && strike)
            {
                font.Approx("Font/Strikethrough", target + "/TextDecoration", "RDL allows one decoration; underline kept");
            }
            else
            {
                font.Take("Font/Strikethrough", target + "/TextDecoration");
            }
            Set(style, "TextDecoration", underline ? "Underline" : strike ? "LineThrough" : "None");
            font.NotApplicable("Font/Charset", "character set: RDL text is Unicode");
            string color = R.Color(font.Take("Color", target + "/Color"));
            Set(style, "Color", color ?? "Black");
        }

        static string WeightName(double? weight, bool bold)
        {
            if (!weight.HasValue || weight.Value <= 0)
            {
                return bold ? "Bold" : "Normal";
            }
            int w = (int)Math.Round(weight.Value / 100.0) * 100;
            switch (w)
            {
                case 100: return "Thin";
                case 200: return "ExtraLight";
                case 300: return "Light";
                case 500: return "Medium";
                case 600: return "SemiBold";
                case 700: return "Bold";
                case 800: return "ExtraBold";
                case 900: return "Heavy";
                default: return "Normal";
            }
        }

        static string LineStyle(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crLineStyle", string.Empty))
            {
                case "Single": return "Solid";
                case "Double": return "Double";
                case "Dash":
                case "Dashed": return "Dashed";
                case "Dot":
                case "Dotted": return "Dotted";
                default: return "None";
            }
        }

        /// <summary>Marks an item style whose Crystal object has a drop shadow; the mark never reaches the RDL.</summary>
        public static readonly XName DropShadow = XName.Get("dropShadow", "urn:rpttordl:internal");

        /// <summary>How far Crystal's drop shadow lies to the right of and below its object, in twips (0.05in).</summary>
        public const double DropShadowOffset = 72;

        /// <summary>Marks the rectangle of a Crystal box (removed with the other internal marks before the RDL is written).</summary>
        public static readonly XName Box = XName.Get("box", "urn:rpttordl:internal");

        /// <summary>Applies a Crystal Border object (lines, colours, background) to an RDL style.</summary>
        public static void ApplyBorder(CNode owner, string path, XElement style, string target)
        {
            CNode border = owner.Obj(path);
            if (border == null)
            {
                return;
            }
            string color = R.Color(border.Take("BorderColor", target + "/Border/Color")) ?? "Black";
            string left = LineStyle(border.Take("LeftLineStyle", target + "/LeftBorder/Style"));
            string right = LineStyle(border.Take("RightLineStyle", target + "/RightBorder/Style"));
            string top = LineStyle(border.Take("TopLineStyle", target + "/TopBorder/Style"));
            string bottom = LineStyle(border.Take("BottomLineStyle", target + "/BottomBorder/Style"));
            SetBorders(style, color, left, right, top, bottom);

            Set(style, "BackgroundColor", R.Color(border.Take("BackgroundColor", target + "/BackgroundColor")));
            if (border.PeekBool("HasDropShadow"))
            {
                // Drawn by the section (LayoutMapper.SectionRectangle): RDL has no drop shadow.
                style.SetAttributeValue(DropShadow, "true");
                border.Approx("HasDropShadow", target, "drawn as a black rectangle behind the object, 0.05in to the right and below (RDL has no drop shadow)");
            }
            else
            {
                border.Take("HasDropShadow", target, "no shadow");
            }
            border.NotApplicable("EnableTightHorizontal", "Crystal fits the border to the text width; RDL borders follow the item");
        }

        public static void SetBorders(XElement style, string color, string left, string right, string top, string bottom)
        {
            string[] sides = { left, right, top, bottom };
            string common = sides.All(s => s == sides[0]) ? sides[0] : "None";
            var border = R.E("Border", R.E("Color", color), R.E("Style", common));
            if (common == "Double")
            {
                border.Add(R.E("Width", "2.25pt"));
            }
            Replace(style, border);
            if (sides.Any(s => s != common))
            {
                string[] names = { "LeftBorder", "RightBorder", "TopBorder", "BottomBorder" };
                for (int i = 0; i < 4; i++)
                {
                    if (sides[i] != common)
                    {
                        Replace(style, R.E(names[i], R.E("Color", color), R.E("Style", sides[i]), sides[i] == "Double" ? R.E("Width", "2.25pt") : null));
                    }
                }
            }
        }

        static void Replace(XElement style, XElement element)
        {
            style.Element(element.Name)?.Remove();
            style.Add(element);
        }

        public static string HorizontalAlign(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crAlignment", string.Empty))
            {
                case "Left": return "Left";
                case "Right": return "Right";
                case "HorizontalCenter": return "Center";
                case "Justified": return "Left";
                default: return "General";
            }
        }

        public static string VerticalAlign(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crAlignment", string.Empty))
            {
                case "VerticalCenter": return "Middle";
                case "Bottom": return "Bottom";
                default: return "Top";
            }
        }

        /// <summary>Context for condition formulas: the formula service and the scope the item is evaluated in.</summary>
        [ThreadStatic]
        public static ConditionContext Conditions;

        /// <summary>
        /// Applies the condition formulas under <paramref name="path"/> (a ConditionFormulas object) of a font or border
        /// object to the style, as expressions. Properties RDL cannot set by expression are recorded as such.
        /// </summary>
        public static void ApplyConditions(CNode owner, string path, XElement runStyle, XElement boxStyle, string target)
        {
            CNode conditions = owner.Obj(path);
            if (conditions == null || Conditions == null)
            {
                return;
            }
            foreach (XElement formulaElement in conditions.Element.Elements())
            {
                var formula = new CNode(formulaElement, owner.Ledger);
                string type = (string)formulaElement.Attribute("key") ?? string.Empty;
                string text = formula.Peek("Text");
                formula.NotApplicable("FormulaNullTreatment", "null treatment: SSRS expressions see Nothing for null values");
                formula.NotApplicable("Syntax", "Crystal syntax, translated to VB");
                if (FormulaService.IsBlank(text))
                {
                    formula.NotApplicable("Text", "empty condition formula");
                    continue;
                }
                string property = type.Substring(type.IndexOf("Type", StringComparison.Ordinal) + 4);
                Conditions.Apply(formula, property, text, runStyle, boxStyle, target);
            }
        }
    }

    /// <summary>Translates condition formulas for one report item and writes them as RDL expressions.</summary>
    internal sealed class ConditionContext
    {
        public FormulaService Formulas;
        public Formula.FieldScopeMode Scope;
        public string Where;

        /// <summary>Visibility element of the item being mapped (Hidden expression goes here).</summary>
        public Func<XElement> Visibility;

        /// <summary>Paragraph styles of the item (TextAlign goes there).</summary>
        public Func<XElement[]> ParagraphStyles;

        /// <summary>Sets an action hyperlink on the item.</summary>
        public Action<string> Hyperlink;

        /// <summary>Sets the tooltip on the item.</summary>
        public Action<string> ToolTip;

        /// <summary>Replaces the displayed value (Crystal Display String).</summary>
        public Action<string> DisplayString;

        public void Apply(CNode formula, string property, string text, XElement runStyle, XElement boxStyle, string target)
        {
            string StyleValue(XElement style, string name, string fallback) => style == null ? fallback : Styles.Get(style, name) ?? fallback;
            string Translate(string defaultAttribute) => Formulas.TranslateCondition(text, Scope, Where + " " + property, defaultAttribute);
            void Done(string rdlTarget, string expression)
            {
                if (expression == null)
                {
                    formula.None("Text", "condition formula not translated: " + Formulas.LastError);
                }
                else if (Formulas.LastApproximation != null)
                {
                    formula.Approx("Text", rdlTarget, Formulas.LastApproximation + ": " + expression);
                }
                else
                {
                    formula.Take("Text", rdlTarget, expression);
                }
            }

            XElement run = runStyle ?? boxStyle;
            switch (property)
            {
                case "Color":
                {
                    string e = Translate(R.Quote(StyleValue(run, "Color", "Black")));
                    if (e != null) Styles.Set(run, "Color", e);
                    Done(target + "/Color", e);
                    return;
                }
                case "Style":
                {
                    string weight = StyleValue(run, "FontWeight", "Normal"), style = StyleValue(run, "FontStyle", "Normal");
                    string current = weight == "Bold" ? (style == "Italic" ? "BoldItalic" : "Bold") : style == "Italic" ? "Italic" : "Normal";
                    string e = Translate(R.Quote(current));
                    if (e != null)
                    {
                        string body = R.Body(e);
                        Styles.Set(run, "FontWeight", "=IIf(InStr(" + body + ", \"Bold\") > 0, \"Bold\", \"Normal\")");
                        Styles.Set(run, "FontStyle", "=IIf(InStr(" + body + ", \"Italic\") > 0, \"Italic\", \"Normal\")");
                    }
                    Done(target + "/FontWeight+FontStyle", e);
                    return;
                }
                case "Size":
                {
                    string size = StyleValue(run, "FontSize", "10pt").Replace("pt", string.Empty);
                    string e = Translate(size);
                    if (e != null) Styles.Set(run, "FontSize", "=CStr(" + R.Body(e) + ") & \"pt\"");
                    Done(target + "/FontSize", e);
                    return;
                }
                case "Font":
                {
                    string e = Translate(R.Quote(StyleValue(run, "FontFamily", "Arial")));
                    if (e != null) Styles.Set(run, "FontFamily", e);
                    Done(target + "/FontFamily", e);
                    return;
                }
                case "Strikeout":
                case "Underline":
                {
                    string decoration = property == "Underline" ? "Underline" : "LineThrough";
                    string e = Translate(StyleValue(run, "TextDecoration", "None") == decoration ? "True" : "False");
                    if (e != null) Styles.Set(run, "TextDecoration", "=IIf(" + R.Body(e) + ", \"" + decoration + "\", \"None\")");
                    Done(target + "/TextDecoration", e);
                    return;
                }
                case "BackgroundColor":
                {
                    XElement box = boxStyle ?? runStyle;
                    string e = Translate(R.Quote(StyleValue(box, "BackgroundColor", "Transparent")));
                    if (e != null) Styles.Set(box, "BackgroundColor", e);
                    Done(target + "/BackgroundColor", e);
                    return;
                }
                case "BorderColor":
                {
                    XElement border = (boxStyle ?? runStyle).Element(R.Ns + "Border");
                    string e = Translate(R.Quote(border?.Element(R.Ns + "Color")?.Value ?? "Black"));
                    if (e != null && border != null) Styles.Set(border, "Color", e);
                    Done(target + "/Border/Color", e);
                    return;
                }
                case "LeftLineStyle":
                case "RightLineStyle":
                case "TopLineStyle":
                case "BottomLineStyle":
                {
                    string side = property.Replace("LineStyle", string.Empty) + "Border";
                    XElement box = boxStyle ?? runStyle;
                    XElement border = box.Element(R.Ns + side);
                    if (border == null)
                    {
                        border = R.E(side, R.E("Style", box.Element(R.Ns + "Border")?.Element(R.Ns + "Style")?.Value ?? "None"));
                        box.Add(border);
                    }
                    string e = Translate(R.Quote(border.Element(R.Ns + "Style")?.Value ?? "None"));
                    if (e != null) Styles.Set(border, "Style", e);
                    Done(target + "/" + side + "/Style", e);
                    return;
                }
                case "EnableSuppress":
                {
                    string e = Translate("False");
                    if (e != null && Visibility != null)
                    {
                        XElement visibility = Visibility();
                        XElement hidden = visibility.Element(R.Ns + "Hidden");
                        string existing = hidden?.Value;
                        string combined = existing == null || existing == "false" ? e
                            : existing == "true" ? "true"
                            : "=(" + R.Body(existing) + ") Or (" + R.Body(e) + ")";
                        Styles.Set(visibility, "Hidden", combined);
                    }
                    Done("Visibility/Hidden", e);
                    return;
                }
                case "HorizontalAlignment":
                {
                    string e = Translate(R.Quote("General"));
                    if (e != null && ParagraphStyles != null)
                    {
                        foreach (XElement p in ParagraphStyles())
                        {
                            Styles.Set(p, "TextAlign", "=Replace(" + R.Body(e) + ", \"Justify\", \"Left\")");
                        }
                    }
                    Done("Paragraph/Style/TextAlign", e);
                    return;
                }
                case "Hyperlink":
                {
                    string e = Translate(R.Quote(string.Empty));
                    if (e != null) Hyperlink?.Invoke(e);
                    Done("ActionInfo/Action/Hyperlink", e);
                    return;
                }
                case "ToolTipText":
                {
                    string e = Translate(R.Quote(string.Empty));
                    if (e != null) ToolTip?.Invoke(e);
                    Done("ToolTip", e);
                    return;
                }
                case "DisplayString":
                {
                    string e = Translate(R.Quote(string.Empty));
                    if (e != null) DisplayString?.Invoke(e);
                    Done("TextRun/Value", e);
                    return;
                }
                case "DeltaX":
                {
                    // Crystal moves the object right by the formula's value (twips). RDL positions are fixed, so the
                    // content moves instead, by the left padding (the border and background stay in place).
                    XElement box = boxStyle ?? runStyle;
                    string padding = StyleValue(box, "PaddingLeft", "0pt");
                    double points = padding.EndsWith("pt", StringComparison.Ordinal) &&
                                    double.TryParse(padding.Substring(0, padding.Length - 2), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p) ? p : 0;
                    string e = Translate("0");
                    if (e == null)
                    {
                        formula.None("Text", "condition formula not translated: " + Formulas.LastError);
                        return;
                    }
                    // No Math.Max: Bold Reports reads Max( as the aggregate.
                    string offset = "(" + points.ToString(System.Globalization.CultureInfo.InvariantCulture) + " + CDbl(" + R.Body(e) + ") / 20)";
                    Styles.Set(box, "PaddingLeft", "=CStr(IIf(" + offset + " < 0, 0, " + offset + ")) & \"pt\"");
                    formula.Approx("Text", target + "/PaddingLeft", "horizontal offset applied to the content (left padding); the border and background stay in place: " + e);
                    return;
                }
                case "NDecimalPlaces":
                {
                    // The number of decimals by formula: the format's decimal part ("0.00" in "#,##0.00;(#,##0.00)")
                    // becomes as many zeros as the formula gives.
                    string format = StyleValue(run, "Format", "#,##0.00");
                    string decimals = System.Text.RegularExpressions.Regex.Match(format, @"\.0+").Value;
                    string e = Translate(Math.Max(0, decimals.Length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (e != null)
                    {
                        string count = "CInt(" + R.Body(e) + ")";
                        string digits = "IIf(" + count + " > 0, \".\" & Left(\"0000000000\", " + count + "), \"\")";
                        string written = decimals.Length > 0
                            ? "=Replace(" + R.Quote(format) + ", " + R.Quote(decimals) + ", " + digits + ")"
                            : "=\"#,##0\" & " + digits;
                        Styles.Set(run, "Format", written);
                    }
                    Done(target + "/Format", e);
                    return;
                }
                case "SuppressIfDuplicated":
                case "EnableCanGrow":
                case "EnableKeepTogether":
                case "EnableCloseAtPageBreak":
                case "CssClass":
                case "HasDropShadow":
                case "EnableTightHorizontal":
                    formula.None("Text", "RDL sets " + property + " only as a fixed value, not by expression");
                    return;
                default:
                    formula.None("Text", "condition formula for " + property + " is not mapped");
                    return;
            }
        }
    }
}
