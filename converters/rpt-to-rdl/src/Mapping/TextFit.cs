using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// A one-line text that only just fits its box at Crystal's text measurements ("Robert King" in Arial Bold 21pt in a
    /// 120pt box) is measured a hair wider by Bold Reports, which then wraps its last word onto a second line that the
    /// box (not growing) hides: "Robert", "Email:". Such a text is widened to its measured width, into the free space
    /// beside it (it grows the way it is aligned; its neighbours, and its container less the clearance Bold Reports
    /// needs at the right edge, are the limits), so the whole line shows as Crystal shows it.
    /// </summary>
    internal static class TextFit
    {
        /// <summary>A textbox ends this far inside its container's right edge (DesignerShape.KeepInside: 2.5pt).</summary>
        const double RightClearance = 50;

        /// <summary>Kept beyond the measured width, for the rounding of positions and of text measurement.</summary>
        const double Slack = 20;

        /// <summary>A text this much wider than its box is not one that only just fits: it is left as Crystal clips it.</summary>
        const double MaxGrowth = 1.3;

        /// <summary>
        /// Widens the one-line static texts of <paramref name="items"/> (and of the rectangles among them) that their box
        /// cannot hold. <paramref name="width"/> is the container's width in twips; <paramref name="changed"/> gets each
        /// textbox's name with its old and new left and width (twips).
        /// </summary>
        public static void Fit(IList<XElement> items, double width, Action<string, double, double, double, double> changed)
        {
            foreach (XElement item in items)
            {
                if (item.Name.LocalName == "Rectangle")
                {
                    List<XElement> inner = item.Element(R.Ns + "ReportItems")?.Elements().ToList();
                    if (inner != null)
                    {
                        Fit(inner, Twips(item, "Width"), changed);
                    }
                }
                else if (item.Name.LocalName == "Textbox")
                {
                    FitOne(item, items, width, changed);
                }
            }
        }

        static void FitOne(XElement textbox, IList<XElement> siblings, double containerWidth, Action<string, double, double, double, double> changed)
        {
            if (!string.Equals(textbox.Element(R.Ns + "CanGrow")?.Value, "false", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            List<XElement> paragraphs = textbox.Element(R.Ns + "Paragraphs")?.Elements(R.Ns + "Paragraph").ToList();
            if (paragraphs == null || paragraphs.Count != 1)
            {
                return;
            }
            List<XElement> runs = paragraphs[0].Element(R.Ns + "TextRuns")?.Elements(R.Ns + "TextRun").ToList();
            if (runs == null || runs.Count == 0)
            {
                return;
            }
            double text = 0, largest = 0;
            foreach (XElement run in runs)
            {
                string value = run.Element(R.Ns + "Value")?.Value ?? string.Empty;
                if (value.StartsWith("=", StringComparison.Ordinal) || value.IndexOf('\n') >= 0)
                {
                    return; // an expression's text is not known here, and a text of several lines wraps where Crystal does
                }
                XElement style = run.Element(R.Ns + "Style");
                double size = Points(style?.Element(R.Ns + "FontSize")?.Value) ?? 10;
                largest = Math.Max(largest, size);
                double? measured = Measure(value, style?.Element(R.Ns + "FontFamily")?.Value ?? "Arial", size,
                    IsBold(style?.Element(R.Ns + "FontWeight")?.Value), string.Equals(style?.Element(R.Ns + "FontStyle")?.Value, "Italic", StringComparison.OrdinalIgnoreCase));
                if (measured == null)
                {
                    return;
                }
                text += measured.Value * 20;
            }
            XElement boxStyle = textbox.Element(R.Ns + "Style");
            double padding = (Points(boxStyle?.Element(R.Ns + "PaddingLeft")?.Value) ?? 0) * 20 + (Points(boxStyle?.Element(R.Ns + "PaddingRight")?.Value) ?? 0) * 20;
            double left = Twips(textbox, "Left"), top = Twips(textbox, "Top"), width = Twips(textbox, "Width"), height = Twips(textbox, "Height");
            // A box reaching the container's right edge is narrowed later to keep Bold Reports' clearance there: that
            // narrower width is the one to fit.
            width = Math.Min(width, containerWidth - RightClearance - left);
            double needed = Math.Ceiling(text + padding + Slack);
            // One line only: a box tall enough for two lines wraps on purpose.
            if (needed <= width || width <= 0 || needed > width * MaxGrowth || height >= largest * 20 * 1.15 * 2)
            {
                return;
            }

            // The free space beside it: up to its neighbours on the same lines, and within its container.
            double lowest = 0, highest = containerWidth - RightClearance;
            foreach (XElement other in siblings.Where(s => s != textbox))
            {
                double l = Twips(other, "Left"), t = Twips(other, "Top"), w = Twips(other, "Width"), h = Twips(other, "Height");
                if (t >= top + height || t + h <= top)
                {
                    continue; // above or below it
                }
                if (l + w <= left)
                {
                    lowest = Math.Max(lowest, l + w);
                }
                else if (l >= left + width)
                {
                    highest = Math.Min(highest, l);
                }
            }
            if (highest - lowest < needed)
            {
                return;
            }
            string align = paragraphs[0].Element(R.Ns + "Style")?.Element(R.Ns + "TextAlign")?.Value ?? boxStyle?.Element(R.Ns + "TextAlign")?.Value ?? "General";
            double extra = needed - width;
            double newLeft = align == "Right" ? left - extra : align == "Center" ? left - extra / 2 : left;
            // Kept inside the free space: what does not fit on the side it grows to goes to the other side.
            newLeft = Math.Min(Math.Max(newLeft, lowest), highest - needed);
            textbox.SetElementValue(R.Ns + "Left", R.Inches(newLeft));
            textbox.SetElementValue(R.Ns + "Width", R.Inches(needed));
            changed((string)textbox.Attribute("Name"), left, newLeft, width, needed);
        }

        static readonly Dictionary<string, double?> Widths = new Dictionary<string, double?>(StringComparer.Ordinal);

        /// <summary>The width in points of <paramref name="text"/> in a font, by its glyph advances (as a browser lays it out), or null.</summary>
        static double? Measure(string text, string family, double size, bool bold, bool italic)
        {
            string key = family + "|" + size.ToString(CultureInfo.InvariantCulture) + "|" + bold + "|" + italic + "|" + text;
            lock (Widths)
            {
                if (Widths.TryGetValue(key, out double? known))
                {
                    return known;
                }
                double? width;
                try
                {
                    using (var font = new Font(family, (float)size, (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular), GraphicsUnit.Point))
                    using (var bitmap = new Bitmap(1, 1))
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                    using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
                    {
                        graphics.PageUnit = GraphicsUnit.Point;
                        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
                        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                        width = graphics.MeasureString(text, font, new PointF(0, 0), format).Width;
                    }
                }
                catch (Exception)
                {
                    width = null; // no such font or no GDI+: the text is left as it is
                }
                Widths[key] = width;
                return width;
            }
        }

        static bool IsBold(string weight) => weight != null && (weight.Equals("Bold", StringComparison.OrdinalIgnoreCase) || weight.Equals("ExtraBold", StringComparison.OrdinalIgnoreCase) ||
                                                                weight.Equals("Heavy", StringComparison.OrdinalIgnoreCase) || weight.Equals("SemiBold", StringComparison.OrdinalIgnoreCase));

        static double? Points(string value) =>
            value != null && value.EndsWith("pt", StringComparison.Ordinal) &&
            double.TryParse(value.Substring(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double points) ? points : (double?)null;

        static double Twips(XElement item, string name)
        {
            string value = item.Element(R.Ns + name)?.Value;
            return value != null && value.EndsWith("in", StringComparison.Ordinal) &&
                   double.TryParse(value.Substring(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double inches)
                ? inches * R.TwipsPerInch : 0;
        }
    }
}
