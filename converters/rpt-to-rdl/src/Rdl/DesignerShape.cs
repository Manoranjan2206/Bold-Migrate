using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Rdl
{
    /// <summary>
    /// Brings an RDL document into the shape the Bold Reports designer reads: the designer's renderer reads every item's
    /// Style and that Style's Border without checking for them (an item without them stops the whole body from
    /// rendering), and it lays out items inside tablix cells from their own position and size. RDL's schema allows all
    /// of these to be left out; the designer writes them, so they are written here too.
    /// </summary>
    internal static class DesignerShape
    {
        // Elements whose Style must exist and hold a Border (designer default: no border).
        static readonly HashSet<string> Boxed = new HashSet<string>
        {
            "Body", "PageHeader", "PageFooter", "Textbox", "Rectangle", "Line", "Image", "Subreport", "Tablix", "Chart",
            "GaugePanel", "Map", "CustomReportItem",
            "ChartArea", "ChartAxis", "ChartAxisTitle", "ChartLegend", "ChartLegendTitle", "ChartTitle", "ChartSeries",
            "ChartDataPoint", "ChartDataLabel", "ChartMarker", "ChartNoDataMessage", "ChartBorderSkin",
            "ChartMajorGridLines", "ChartMinorGridLines",
            // A RadialGauge has no Style in Bold Reports' report model (its load check reports one as an unknown element).
            "RadialScale", "RadialPointer", "PointerCap", "BackFrame", "FrameBackground", "ScaleLabels",
            "GaugeMajorTickMarks", "GaugeMinorTickMarks", "GaugeLabel",
        };

        // Elements whose Style must exist (it may be empty).
        static readonly HashSet<string> Styled = new HashSet<string> { "Page", "Paragraph", "TextRun" };

        static readonly HashSet<string> ReportItems = new HashSet<string>
        {
            "Textbox", "Rectangle", "Line", "Image", "Subreport", "Tablix", "Chart", "GaugePanel", "Map", "CustomReportItem",
        };

        public static void Apply(XElement root)
        {
            // Converter-internal marks left on items outside a section (none of them is RDL).
            foreach (XAttribute mark in root.Descendants().Attributes().Where(a => a.Name.NamespaceName.StartsWith("urn:rpttordl", System.StringComparison.Ordinal)).ToList())
            {
                mark.Remove();
            }
            foreach (XElement element in root.Descendants().ToList())
            {
                string name = element.Name.LocalName;
                if (element.Name.Namespace != R.Ns)
                {
                    continue;
                }
                if (Boxed.Contains(name))
                {
                    XElement style = StyleOf(element);
                    if (style.Element(R.Ns + "Border") == null)
                    {
                        // A line's Border is the line itself; Crystal lines always have one, a missing one is solid.
                        style.Add(R.E("Border", R.E("Style", name == "Line" ? "Solid" : "None")));
                    }
                }
                else if (Styled.Contains(name))
                {
                    StyleOf(element);
                }
                if (ReportItems.Contains(name) && element.Parent?.Name.LocalName == "CellContents")
                {
                    Place(element);
                }
            }
            KeepInside(root);
        }

        /// <summary>
        /// Bold Reports prints a second, horizontal page for every page when an item reaches past its container's right
        /// edge: positions are rounded to 5 decimals, so an item ending at the edge (6.61111in + 1.38889in in an 8in
        /// body) can end a hair beyond it, and Bold counts a textbox about 2pt wider than it is. Such an item is
        /// narrowed to end 0.00001in (a textbox 2.5pt) inside the edge.
        /// </summary>
        static void KeepInside(XElement root)
        {
            const decimal Rounding = 0.00001m, TextboxClearance = 0.03472m;
            decimal? Inches(XElement e, string name)
            {
                string value = e?.Element(R.Ns + name)?.Value;
                return value != null && value.EndsWith("in", System.StringComparison.Ordinal) &&
                       decimal.TryParse(value.Substring(0, value.Length - 2), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal d)
                    ? d : (decimal?)null;
            }
            decimal? bodyWidth = Inches(root.Descendants(R.Ns + "ReportSection").FirstOrDefault(), "Width");
            string Text(decimal inches) => inches.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + "in";

            // Bold Reports also prints a horizontal page when a tablix's columns add up to its whole width: its last
            // column is made 0.01in narrower (with what that column's cells hold), the tablix keeps its width.
            const decimal TablixClearance = 0.01m;
            foreach (XElement tablix in root.Descendants(R.Ns + "Tablix").ToList())
            {
                decimal? width = Inches(tablix, "Width");
                List<XElement> columns = tablix.Element(R.Ns + "TablixBody")?.Element(R.Ns + "TablixColumns")?.Elements(R.Ns + "TablixColumn").ToList();
                decimal? sum = columns?.Sum(c => Inches(c, "Width") ?? 0);
                if (width == null || columns == null || columns.Count == 0 || sum < width - TablixClearance / 2)
                {
                    continue;
                }
                decimal cut = sum.Value - (width.Value - TablixClearance);
                XElement last = columns[columns.Count - 1].Element(R.Ns + "Width");
                decimal? lastWidth = Inches(columns[columns.Count - 1], "Width");
                if (last == null || lastWidth == null || lastWidth <= cut * 2)
                {
                    continue;
                }
                last.Value = Text(lastWidth.Value - cut);
                foreach (XElement row in tablix.Element(R.Ns + "TablixBody").Element(R.Ns + "TablixRows").Elements(R.Ns + "TablixRow"))
                {
                    XElement content = row.Element(R.Ns + "TablixCells")?.Elements(R.Ns + "TablixCell").ElementAtOrDefault(columns.Count - 1)?.Element(R.Ns + "CellContents")?.Elements().FirstOrDefault();
                    decimal? contentWidth = Inches(content, "Width");
                    if (contentWidth != null)
                    {
                        content.SetElementValue(R.Ns + "Width", Text(contentWidth.Value - cut));
                    }
                }
            }

            foreach (XElement items in root.Descendants(R.Ns + "ReportItems"))
            {
                XElement owner = items.Parent;
                decimal? width = owner?.Name.LocalName == "Rectangle" ? Inches(owner, "Width")
                    : owner?.Name.LocalName == "Body" || owner?.Name.LocalName == "PageHeader" || owner?.Name.LocalName == "PageFooter" ? bodyWidth : null;
                if (width == null)
                {
                    continue;
                }
                // A tablix's width comes from its columns.
                foreach (XElement item in items.Elements().Where(e => e.Name.LocalName != "Tablix"))
                {
                    decimal? left = Inches(item, "Left"), itemWidth = Inches(item, "Width");
                    decimal margin = item.Name.LocalName == "Textbox" ? TextboxClearance : Rounding;
                    if (left != null && itemWidth != null && itemWidth > margin * 2 && left + itemWidth > width - margin)
                    {
                        decimal narrower = System.Math.Max(0, System.Math.Floor((width.Value - left.Value - margin) * 100000m) / 100000m);
                        item.SetElementValue(R.Ns + "Width", narrower.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + "in");
                        // The Crystal width, for the design comparison.
                        XElement custom = item.Element(R.Ns + "CustomProperties");
                        if (custom == null)
                        {
                            custom = R.E("CustomProperties");
                            item.Add(custom);
                        }
                        custom.Add(R.E("CustomProperty", R.E("Name", "RptToRdl.Width"),
                            R.E("Value", (itemWidth.Value * 1440m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))));
                    }
                }
            }
        }

        static XElement StyleOf(XElement element)
        {
            XElement style = element.Element(R.Ns + "Style");
            if (style == null)
            {
                style = R.E("Style");
                element.Add(style);
            }
            return style;
        }

        /// <summary>An item filling a tablix cell: at the cell's origin, with the cell's row height and column width.</summary>
        static void Place(XElement item)
        {
            XElement cell = item.Parent.Parent;
            XElement row = cell.Parent?.Parent;
            if (cell.Name.LocalName != "TablixCell" || row?.Name.LocalName != "TablixRow")
            {
                // Corner and header cells: their size comes from the hierarchy; only the origin is written.
                SetIfMissing(item, "Left", "0in");
                SetIfMissing(item, "Top", "0in");
                return;
            }
            int column = cell.ElementsBeforeSelf(R.Ns + "TablixCell").Count();
            string width = row.Ancestors(R.Ns + "TablixBody").FirstOrDefault()?
                .Element(R.Ns + "TablixColumns")?.Elements(R.Ns + "TablixColumn").ElementAtOrDefault(column)?.Element(R.Ns + "Width")?.Value;
            SetIfMissing(item, "Left", "0in");
            SetIfMissing(item, "Top", "0in");
            SetIfMissing(item, "Height", row.Element(R.Ns + "Height")?.Value);
            SetIfMissing(item, "Width", width);
        }

        static void SetIfMissing(XElement item, string name, string value)
        {
            if (value != null && item.Element(R.Ns + name) == null)
            {
                item.Add(R.E(name, value));
            }
        }
    }
}
