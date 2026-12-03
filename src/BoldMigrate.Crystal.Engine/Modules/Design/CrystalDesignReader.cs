using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Design
{
    /// <summary>
    /// Reads the Crystal design from the extractor's &lt;name&gt;.report.xml: the sections in the order Crystal's
    /// designer shows them (report header, page header, group headers, details, group footers, report footer, page
    /// footer) and every object with its position, size, text, font, colours, borders and rotation.
    /// </summary>
    internal static class CrystalDesignReader
    {
        public static DesignModel Read(string reportXml)
        {
            XElement main = SafeCrystalXml.LoadFile(reportXml).Root.Element("MainReport");
            var model = new DesignModel { Source = reportXml };
            var areas = main.Element("ReportItems")?.Elements("Area").ToList() ?? new List<XElement>();
            foreach (XElement area in areas.OrderBy(Order))
            {
                List<XElement> sections = area.Elements("Section").ToList();
                for (int i = 0; i < sections.Count; i++)
                {
                    XElement section = sections[i];
                    string letter = sections.Count > 1 ? " " + (char)('a' + i) : string.Empty;
                    (string label, string shortName) = Names((string)area.Attribute("kind"), (string)area.Attribute("name"));
                    var band = new DesignBand
                    {
                        Name = (string)section.Attribute("name"),
                        Label = label + letter,
                        Short = shortName + letter.Trim(),
                        Height = Number(section, "Height"),
                        // Hidden in Crystal's main view: the section or its area suppressed, or the area hidden for
                        // drill-down (shown only after the user drills into a group).
                        Suppressed = Value(section, "Format/EnableSuppress") == "true" || Value(area, "Format/EnableSuppress") == "true" ||
                                     Value(area, "Format/EnableHideForDrillDown") == "true",
                    };
                    model.Width = Math.Max(model.Width, Number(section, "Width"));
                    foreach (XElement item in section.Elements("ReportItem"))
                    {
                        band.Items.Add(Item(item, band.Name));
                    }
                    model.Bands.Add(band);
                }
            }
            return model;
        }

        static double Order(XElement area)
        {
            string kind = (string)area.Attribute("kind") ?? string.Empty;
            int group = GroupNumber((string)area.Attribute("name"));
            if (kind.EndsWith("ReportHeader", StringComparison.Ordinal)) return 0;
            if (kind.EndsWith("PageHeader", StringComparison.Ordinal)) return 1;
            if (kind.EndsWith("GroupHeader", StringComparison.Ordinal)) return 2 + group / 1000.0;
            if (kind.EndsWith("Detail", StringComparison.Ordinal)) return 3;
            if (kind.EndsWith("GroupFooter", StringComparison.Ordinal)) return 4 + (999 - group) / 1000.0;
            if (kind.EndsWith("ReportFooter", StringComparison.Ordinal)) return 5;
            return 6;
        }

        static int GroupNumber(string areaName)
        {
            Match m = Regex.Match(areaName ?? string.Empty, @"(\d+)$");
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        static (string label, string shortName) Names(string kind, string areaName)
        {
            int group = GroupNumber(areaName);
            kind = kind ?? string.Empty;
            if (kind.EndsWith("ReportHeader", StringComparison.Ordinal)) return ("Report Header", "RH");
            if (kind.EndsWith("PageHeader", StringComparison.Ordinal)) return ("Page Header", "PH");
            if (kind.EndsWith("GroupHeader", StringComparison.Ordinal)) return ("Group Header #" + group, "GH" + group);
            if (kind.EndsWith("Detail", StringComparison.Ordinal)) return ("Details", "D");
            if (kind.EndsWith("GroupFooter", StringComparison.Ordinal)) return ("Group Footer #" + group, "GF" + group);
            if (kind.EndsWith("ReportFooter", StringComparison.Ordinal)) return ("Report Footer", "RF");
            return ("Page Footer", "PF");
        }

        static DesignItem Item(XElement e, string sectionName)
        {
            string kind = ((string)e.Attribute("kind") ?? string.Empty).Replace("crReportObjectKind", string.Empty);
            var item = new DesignItem
            {
                Name = (string)e.Attribute("name"),
                Left = Number(e, "Left"),
                Top = Number(e, "Top"),
                Width = Number(e, "Width"),
                Height = Number(e, "Height"),
                Hidden = Value(e, "Format/EnableSuppress") == "true",
                Shadow = Value(e, "Border/HasDropShadow") == "true",
                Background = Units.CrystalColor(Value(e, "Border/BackgroundColor")),
                BorderColor = Units.CrystalColor(Value(e, "Border/BorderColor")) ?? "#000000",
                BorderLeft = LineStyle(Value(e, "Border/LeftLineStyle")),
                BorderRight = LineStyle(Value(e, "Border/RightLineStyle")),
                BorderTop = LineStyle(Value(e, "Border/TopLineStyle")),
                BorderBottom = LineStyle(Value(e, "Border/BottomLineStyle")),
            };
            ReadFont(e, item);
            switch (kind)
            {
                case "Text":
                case "FieldHeading":
                    item.Kind = "Text";
                    item.Text = Value(e, "Text") ?? string.Empty;
                    item.Bound = e.Descendants("Value").Any(v => (string)v.Attribute("key") == "Kind" && v.Value.StartsWith("crParagraphElementKind", StringComparison.Ordinal) && v.Value != "crParagraphElementKindText");
                    break;
                case "Field":
                    item.Kind = "Field";
                    item.Text = Value(e, "DataSource") ?? item.Name;
                    item.Bound = true;
                    break;
                case "Line":
                case "Box":
                    item.Kind = kind;
                    double right = Number(e, "Right"), bottom = Number(e, "Bottom");
                    string style = LineStyle(Value(e, "LineStyle"));
                    item.BorderLeft = item.BorderRight = item.BorderTop = item.BorderBottom = style;
                    item.BorderColor = Units.CrystalColor(Value(e, "LineColor")) ?? "#000000";
                    item.BorderWidth = Math.Max(0.25, Number(e, "LineThickness") / 20);
                    item.Background = kind == "Box" ? Units.CrystalColor(Value(e, "FillColor")) : null;
                    item.Width = right - item.Left;
                    string end = Value(e, "EndSectionName");
                    if (!string.IsNullOrEmpty(end) && !string.Equals(end, sectionName, StringComparison.OrdinalIgnoreCase))
                    {
                        item.EndBand = end;
                        item.EndBottom = bottom;
                    }
                    else
                    {
                        item.Height = bottom - item.Top;
                    }
                    if (Value(e, "EnableExtendToBottomOfSection") == "true")
                    {
                        item.Extra = "extend";
                    }
                    break;
                case "Picture":
                case "BlobField":
                    item.Kind = "Picture";
                    item.Text = "Picture";
                    break;
                case "Subreport":
                    // An on-demand subreport opens when its link is clicked: the RDL has a drill-through text link.
                    item.Kind = Value(e, "EnableOnDemand") == "true" ? "OnDemandSubreport" : "Subreport";
                    item.Extra = Value(e, "SubreportName");
                    item.Text = "Subreport: " + item.Extra;
                    break;
                case "Chart":
                    item.Kind = "Chart";
                    item.Text = "Chart";
                    // Crystal draws the chart's frame with its template's background (recovered from the chart template).
                    item.Background = Units.RdlColor(Value(e, "ChartTemplate/ChartBackground")) ?? item.Background;
                    break;
                case "Crosstab":
                    item.Kind = "CrossTab";
                    item.Text = "Cross-tab";
                    break;
                default:
                    item.Kind = "Other";
                    item.Text = kind;
                    break;
            }
            item.HAlign = HAlign(Value(e, "Format/HorizontalAlignment"), Value(e, "FieldValueType"));
            item.VAlign = VAlign(Value(e, "Format/VerticalAlignment"));
            string rotation = Value(e, "Format/TextRotationAngle") ?? string.Empty;
            item.Rotation = rotation.EndsWith("Rotate90", StringComparison.Ordinal) ? 90 : rotation.EndsWith("Rotate270", StringComparison.Ordinal) ? 270 : 0;
            return item;
        }

        static void ReadFont(XElement e, DesignItem item)
        {
            XElement font = Find(e, "FontColor/Font");
            if (font == null)
            {
                return;
            }
            item.FontFamily = Value(font, "Name") ?? item.FontFamily;
            item.FontSize = double.TryParse(Value(font, "Size"), NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ? size : item.FontSize;
            item.Bold = Value(font, "Bold") == "true";
            item.Italic = Value(font, "Italic") == "true";
            item.Underline = Value(font, "Underline") == "true";
            item.Strikeout = Value(font, "Strikethrough") == "true";
            item.Color = Units.CrystalColor(Value(e, "FontColor/Color")) ?? "#000000";
        }

        static string LineStyle(string style)
        {
            switch (style)
            {
                case "crLineStyleSingle": return "Solid";
                case "crLineStyleDashed": return "Dashed";
                case "crLineStyleDotted": return "Dotted";
                case "crLineStyleDouble": return "Double";
                default: return "None";
            }
        }

        static string HAlign(string align, string valueType)
        {
            switch (align)
            {
                case "crAlignmentHorizontalCenter": return "Center";
                case "crAlignmentRight": return "Right";
                case "crAlignmentJustified": return "Justify";
                case "crAlignmentLeft": return "Left";
                default:
                    // Crystal's default (numbers right, everything else left) is RDL's General.
                    return "General";
            }
        }

        static string VAlign(string align)
        {
            switch (align)
            {
                case "crAlignmentVerticalCenter": return "Middle";
                case "crAlignmentBottom": return "Bottom";
                default: return "Top";
            }
        }

        /// <summary>A child Object/List/Value by a path of keys ("Format/EnableSuppress").</summary>
        static XElement Find(XElement e, string path)
        {
            foreach (string key in path.Split('/'))
            {
                e = e?.Elements().FirstOrDefault(c => (string)c.Attribute("key") == key);
            }
            return e;
        }

        static string Value(XElement e, string path)
        {
            XElement found = Find(e, path);
            return found == null || found.HasElements ? null : found.Value;
        }

        static double Number(XElement e, string path) =>
            double.TryParse(Value(e, path), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0;
    }
}
