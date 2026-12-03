using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Design
{
    /// <summary>
    /// A report's design: its sections (bands) in designer order and the objects in each, in twips relative to the
    /// band. The Crystal design is read from the extracted .rpt and the RDL design from the RDL file into this same
    /// model, so both are drawn by the same renderer and compared object by object.
    /// </summary>
    internal sealed class DesignModel
    {
        public string Source;
        public double Width;
        public List<DesignBand> Bands = new List<DesignBand>();

        public DesignBand Band(string name) => Bands.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class DesignBand
    {
        public string Name;
        public string Label;
        public string Short;
        public double Height;
        public bool Suppressed;
        public bool Missing;
        public List<DesignItem> Items = new List<DesignItem>();
    }

    internal sealed class DesignItem
    {
        public string Name;

        /// <summary>Text, Field, Line, Box, Picture, Subreport, Chart, CrossTab or Other.</summary>
        public string Kind;

        public double Left, Top, Width, Height;

        /// <summary>A line or box that ends in another band: that band and the bottom within it.</summary>
        public string EndBand;
        public double EndBottom;

        /// <summary>
        /// For a piece of an RDL box that spans sections: the sides ("top", "bottom") where the box goes on into the next
        /// section. They carry the box's border for the comparison, but the drawing leaves them open, as the box is.
        /// </summary>
        public string Continues;

        public string Text;

        /// <summary>The text comes from data or a formula (drawn as «name»).</summary>
        public bool Bound;

        public string FontFamily = "Arial";
        public double FontSize = 10;
        public bool Bold, Italic, Underline, Strikeout;
        public string Color = "#000000";
        public string Background;
        public string HAlign = "Left";
        public string VAlign = "Top";

        /// <summary>0, 90 (reads bottom to top) or 270 (reads top to bottom).</summary>
        public int Rotation;

        public string BorderLeft = "None", BorderRight = "None", BorderTop = "None", BorderBottom = "None";
        public string BorderColor = "#000000";
        public double BorderWidth = 1;
        public bool Hidden;

        /// <summary>Crystal's drop shadow (the RDL draws it as a black rectangle behind the object).</summary>
        public bool Shadow;

        /// <summary>Subreport name, chart kind and the like.</summary>
        public string Extra;

        /// <summary>Attributes (as the design comparison names them) the RDL sets by an expression.</summary>
        public HashSet<string> ByFormula = new HashSet<string>();

        public bool HasBorder => BorderLeft != "None" || BorderRight != "None" || BorderTop != "None" || BorderBottom != "None";
    }

    internal static class Units
    {
        public const double TwipsPerInch = 1440;

        /// <summary>An RDL size ("1.5in", "2cm", "10mm", "12pt", "1pc") in twips; 0 when absent.</summary>
        public static double Twips(string size)
        {
            if (string.IsNullOrWhiteSpace(size))
            {
                return 0;
            }
            size = size.Trim();
            string unit = new string(size.Reverse().TakeWhile(char.IsLetter).Reverse().ToArray()).ToLowerInvariant();
            if (!double.TryParse(size.Substring(0, size.Length - unit.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                return 0;
            }
            switch (unit)
            {
                case "in": return value * TwipsPerInch;
                case "cm": return value * TwipsPerInch / 2.54;
                case "mm": return value * TwipsPerInch / 25.4;
                case "pt": return value * 20;
                case "pc": return value * 240;
                default: return value * TwipsPerInch;
            }
        }

        /// <summary>A size in points ("10pt", "1px"...).</summary>
        public static double Points(string size) => Twips(size) / 20;

        /// <summary>A Crystal colour (0x00BBGGRR) as #rrggbb; null for "no colour".</summary>
        public static string CrystalColor(string value)
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) || n < 0 || n > 0xFFFFFF)
            {
                return null;
            }
            return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", n & 0xFF, (n >> 8) & 0xFF, (n >> 16) & 0xFF);
        }

        /// <summary>An RDL colour (#rrggbb, #aarrggbb or a name) as #rrggbb; null for none or transparent.</summary>
        public static string RdlColor(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("=", StringComparison.Ordinal))
            {
                return null;
            }
            try
            {
                Color c = ColorTranslator.FromHtml(value.Trim());
                if (c.A == 0)
                {
                    return null;
                }
                return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", c.R, c.G, c.B);
            }
            catch
            {
                return null;
            }
        }

        public static Color ToColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex))
            {
                return fallback;
            }
            try
            {
                return ColorTranslator.FromHtml(hex);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
