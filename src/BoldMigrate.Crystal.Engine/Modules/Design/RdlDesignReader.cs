using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Design
{
    /// <summary>
    /// Reads the design of a converted RDL into the <see cref="DesignModel"/>. The converter writes each Crystal section
    /// as a rectangle named after it (in a page band, the body or a tablix row), so the bands are found by the Crystal
    /// section names and shown in Crystal's order; rectangles of the RDL that hold no Crystal section are left out.
    /// </summary>
    internal static class RdlDesignReader
    {
        public static DesignModel Read(string rdlPath, DesignModel crystal)
        {
            XDocument doc = SafeCrystalXml.LoadFile(rdlPath);
            XNamespace ns = doc.Root.Name.Namespace;
            var model = new DesignModel { Source = rdlPath, Width = crystal.Width };
            var rectangles = doc.Root.Descendants(ns + "Rectangle").Where(r => r.Attribute("Name") != null)
                .GroupBy(r => (string)r.Attribute("Name"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            // Items the converter moved out of their section (the report header split across page 1's page-header band
            // and the body) name their Crystal section and position; copies made for page 1 are left out.
            var moved = doc.Root.Descendants().Where(e => Custom(e, ns, "RptToRdl.Section") != null && Custom(e, ns, "RptToRdl.Copy") == null)
                .GroupBy(e => Custom(e, ns, "RptToRdl.Section"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (DesignBand source in crystal.Bands)
            {
                var band = new DesignBand { Name = source.Name, Label = source.Label, Short = source.Short };
                bool hasRectangle = rectangles.TryGetValue(source.Name, out XElement rectangle);
                moved.TryGetValue(source.Name, out List<XElement> movedHere);
                if (!hasRectangle && movedHere == null)
                {
                    band.Missing = true;
                    band.Height = source.Height;
                    model.Bands.Add(band);
                    continue;
                }
                band.Height = hasRectangle ? Units.Twips(rectangle.Element(ns + "Height")?.Value) : source.Height;
                band.Suppressed = hasRectangle && (string)rectangle.Element(ns + "Visibility")?.Element(ns + "Hidden") == "true";
                IEnumerable<XElement> own = hasRectangle ? rectangle.Element(ns + "ReportItems")?.Elements().Where(e => Custom(e, ns, "RptToRdl.Section") == null) ?? Enumerable.Empty<XElement>()
                    : Enumerable.Empty<XElement>();
                foreach (XElement item in own.Concat(movedHere ?? Enumerable.Empty<XElement>()))
                {
                    DesignItem read = Item(item, ns, crystal);
                    if (read == null)
                    {
                        continue;
                    }
                    if (double.TryParse(Custom(item, ns, "RptToRdl.Top"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double top))
                    {
                        read.Top = top;
                    }
                    // A subreport is shown by its name, as in Crystal; the RDL refers to the child report by its full path.
                    if (read.Kind == "Subreport" && source.Items.FirstOrDefault(c => string.Equals(c.Name, read.Name, StringComparison.OrdinalIgnoreCase)) is DesignItem child &&
                        child.Kind.EndsWith("Subreport", StringComparison.Ordinal))
                    {
                        read.Text = child.Text;
                    }
                    band.Items.Add(read);
                    AddNested(band, item, ns, read.Left, read.Top, crystal);
                }
                model.Bands.Add(band);
            }
            return model;
        }

        /// <summary>The items the converter nested in a box's rectangle, at their place in the section.</summary>
        static void AddNested(DesignBand band, XElement box, XNamespace ns, double left, double top, DesignModel crystal)
        {
            if (box.Name.LocalName != "Rectangle")
            {
                return;
            }
            foreach (XElement child in box.Element(ns + "ReportItems")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                if (((string)child.Attribute("Name") ?? string.Empty).Contains("_Edge"))
                {
                    continue;
                }
                DesignItem read = Item(child, ns, crystal);
                if (read == null)
                {
                    continue;
                }
                read.Left += left;
                read.Top += top;
                band.Items.Add(read);
                AddNested(band, child, ns, read.Left, read.Top, crystal);
            }
        }

        static string Custom(XElement e, XNamespace ns, string name) =>
            e.Element(ns + "CustomProperties")?.Elements(ns + "CustomProperty").FirstOrDefault(p => (string)p.Element(ns + "Name") == name)?.Element(ns + "Value")?.Value;


        /// <summary>
        /// Marks the Crystal object a barcode item was made from as a barcode on the Crystal side of the comparison,
        /// so both designs draw it the same way.
        /// </summary>
        static void MarkCrystalBarcode(DesignModel crystal, string name)
        {
            if (crystal == null || string.IsNullOrEmpty(name))
            {
                return;
            }
            foreach (DesignBand band in crystal.Bands)
            {
                foreach (DesignItem source in band.Items)
                {
                    if (string.Equals(source.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        source.Kind = "Barcode";
                    }
                }
            }
        }

        static DesignItem Item(XElement e, XNamespace ns, DesignModel crystal)
        {
            var item = new DesignItem
            {
                Name = (string)e.Attribute("Name"),
                Left = Units.Twips(e.Element(ns + "Left")?.Value),
                Top = Units.Twips(e.Element(ns + "Top")?.Value),
                Width = Units.Twips(e.Element(ns + "Width")?.Value),
                Height = Units.Twips(e.Element(ns + "Height")?.Value),
                Hidden = (string)e.Element(ns + "Visibility")?.Element(ns + "Hidden") == "true",
            };
            // An item the converter narrowed (to keep it inside its container) or made a tablix cell (a repeated group
            // header) records its Crystal position and size.
            double Recorded(string name, double fallback) =>
                double.TryParse(Custom(e, ns, "RptToRdl." + name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : fallback;
            item.Width = Recorded("Width", item.Width);
            item.Left = Recorded("Left", item.Left);
            item.Height = Recorded("Height", item.Height);
            XElement style = e.Element(ns + "Style");
            // A group-header textbox that is its tablix cell carries the section's background; its own is recorded.
            string background = Custom(e, ns, "RptToRdl.Background");
            item.Background = background != null ? (background == "none" ? null : Units.RdlColor(background)) : Units.RdlColor(style?.Element(ns + "BackgroundColor")?.Value);
            ReadBorders(style, ns, item);
            switch (e.Name.LocalName)
            {
                case "Textbox":
                    item.Kind = "Text";
                    ReadTextbox(e, style, ns, item);
                    break;
                case "CustomReportItem":
                    // A Crystal field drawn in a barcode font becomes a Bold Reports barcode item. Its value is the
                    // text it encodes, so the comparison can still see what the item shows.
                    item.Kind = "Barcode";
                    item.Text = e.Descendants(ns + "CustomProperty")
                        .Where(p => p.Element(ns + "Name")?.Value == "BarcodeValue")
                        .Select(p => p.Element(ns + "Value")?.Value)
                        .FirstOrDefault();
                    // Crystal has no barcode object, so its side of the comparison still reads this as a text object
                    // in a substituted font. Mark it there too, so both drawings show a barcode and the comparison
                    // measures the conversion rather than the difference between a barcode and the text behind it.
                    MarkCrystalBarcode(crystal, item.Name);
                    break;
                case "Line":
                    item.Kind = "Line";
                    break;
                case "Rectangle":
                    item.Kind = "Box";
                    // A piece of a box spanning sections: the sides it continues across are the box's sides.
                    string continues = Custom(e, ns, "RptToRdl.Continues") ?? string.Empty;
                    item.Continues = continues.Length == 0 ? null : continues;
                    if (continues.Contains("top"))
                    {
                        item.BorderTop = item.BorderLeft;
                    }
                    if (continues.Contains("bottom"))
                    {
                        item.BorderBottom = item.BorderLeft;
                    }
                    // Dashed or dotted sides drawn as lines inside the box (Bold draws a rectangle's dashed border solid).
                    foreach (XElement edge in e.Element(ns + "ReportItems")?.Elements(ns + "Line") ?? Enumerable.Empty<XElement>())
                    {
                        string edgeName = (string)edge.Attribute("Name") ?? string.Empty;
                        int at = edgeName.LastIndexOf("_Edge", StringComparison.Ordinal);
                        if (at < 0)
                        {
                            continue;
                        }
                        XElement line = edge.Element(ns + "Style")?.Element(ns + "Border");
                        string lineStyle = line?.Element(ns + "Style")?.Value ?? "Solid";
                        switch (edgeName.Substring(at + 5))
                        {
                            case "Top": item.BorderTop = lineStyle; break;
                            case "Bottom": item.BorderBottom = lineStyle; break;
                            case "Left": item.BorderLeft = lineStyle; break;
                            case "Right": item.BorderRight = lineStyle; break;
                        }
                        item.BorderColor = Units.RdlColor(line?.Element(ns + "Color")?.Value) ?? item.BorderColor;
                        double width = Units.Points(line?.Element(ns + "Width")?.Value);
                        item.BorderWidth = width > 0 ? width : item.BorderWidth;
                    }
                    break;
                case "Image":
                    item.Kind = "Picture";
                    item.Text = "Picture";
                    break;
                case "Subreport":
                    item.Kind = "Subreport";
                    item.Extra = e.Element(ns + "ReportName")?.Value;
                    item.Text = "Subreport: " + item.Extra;
                    break;
                case "Chart":
                case "GaugePanel":
                    item.Kind = "Chart";
                    item.Text = "Chart";
                    break;
                case "Tablix":
                    item.Kind = "CrossTab";
                    item.Text = "Cross-tab";
                    break;
                default:
                    item.Kind = "Other";
                    item.Text = e.Name.LocalName;
                    break;
            }
            return item;
        }

        static void ReadTextbox(XElement e, XElement style, XNamespace ns, DesignItem item)
        {
            List<XElement> runs = e.Descendants(ns + "TextRun").ToList();
            List<string> values = runs.Select(r => r.Element(ns + "Value")?.Value ?? string.Empty).ToList();
            item.Bound = values.Any(v => v.StartsWith("=", StringComparison.Ordinal));
            // Paragraphs are lines of the text.
            item.Text = string.Join("\n", e.Descendants(ns + "Paragraph").Select(p => string.Concat(p.Descendants(ns + "TextRun").Select(r => r.Element(ns + "Value")?.Value ?? string.Empty))));
            XElement first = runs.FirstOrDefault()?.Element(ns + "Style");
            if (first != null)
            {
                string Get(string name) => first.Element(ns + name)?.Value;
                // A style set by an expression (a Crystal condition formula) has no fixed value to compare.
                bool Formula(string name, params string[] attributes)
                {
                    bool expression = (Get(name) ?? string.Empty).StartsWith("=", StringComparison.Ordinal);
                    if (expression)
                    {
                        item.ByFormula.UnionWith(attributes);
                    }
                    return expression;
                }
                string family = Get("FontFamily");
                item.FontFamily = family != null && !Formula("FontFamily", "font") ? family : item.FontFamily;
                double size = Formula("FontSize", "font size") ? 0 : Units.Points(Get("FontSize"));
                item.FontSize = size > 0 ? size : item.FontSize;
                Formula("FontWeight", "bold");
                Formula("FontStyle", "italic");
                Formula("TextDecoration", "underline", "strikethrough");
                Formula("Color", "colour");
                string weight = Get("FontWeight") ?? string.Empty;
                item.Bold = weight == "Bold" || weight == "ExtraBold" || weight == "Heavy" || weight == "SemiBold";
                item.Italic = Get("FontStyle") == "Italic";
                string decoration = Get("TextDecoration") ?? string.Empty;
                item.Underline = decoration == "Underline";
                item.Strikeout = decoration == "LineThrough";
                item.Color = Units.RdlColor(Get("Color")) ?? "#000000";
            }
            if ((style?.Element(ns + "BackgroundColor")?.Value ?? string.Empty).StartsWith("=", StringComparison.Ordinal))
            {
                item.ByFormula.Add("background");
            }
            string align = e.Descendants(ns + "Paragraph").FirstOrDefault()?.Element(ns + "Style")?.Element(ns + "TextAlign")?.Value;
            item.HAlign = align == "Center" || align == "Right" || align == "Justify" ? align : align == "General" ? "General" : "Left";
            string valign = style?.Element(ns + "VerticalAlign")?.Value;
            item.VAlign = valign == "Middle" || valign == "Bottom" ? valign : "Top";
            string mode = style?.Element(ns + "WritingMode")?.Value;
            item.Rotation = mode == "Vertical" || mode == "tb-rl" ? 270 : mode == "Rotate270" ? 90 : 0;
        }

        static void ReadBorders(XElement style, XNamespace ns, DesignItem item)
        {
            XElement all = style?.Element(ns + "Border");
            string Side(string name, out string color, out double width)
            {
                XElement side = style?.Element(ns + name);
                string s = side?.Element(ns + "Style")?.Value ?? all?.Element(ns + "Style")?.Value ?? "None";
                color = Units.RdlColor(side?.Element(ns + "Color")?.Value ?? all?.Element(ns + "Color")?.Value) ?? "#000000";
                width = Units.Points(side?.Element(ns + "Width")?.Value ?? all?.Element(ns + "Width")?.Value);
                return s.StartsWith("=", StringComparison.Ordinal) ? "None" : s;
            }
            item.BorderLeft = Side("LeftBorder", out string c1, out double w1);
            item.BorderRight = Side("RightBorder", out string c2, out double w2);
            item.BorderTop = Side("TopBorder", out string c3, out double w3);
            item.BorderBottom = Side("BottomBorder", out string c4, out double w4);
            string[] colors = { c1, c2, c3, c4 };
            double[] widths = { w1, w2, w3, w4 };
            string[] styles = { item.BorderLeft, item.BorderRight, item.BorderTop, item.BorderBottom };
            int used = Array.FindIndex(styles, s => s != "None");
            item.BorderColor = used >= 0 ? colors[used] : c1;
            item.BorderWidth = used >= 0 && widths[used] > 0 ? widths[used] : 1;
        }
    }
}
