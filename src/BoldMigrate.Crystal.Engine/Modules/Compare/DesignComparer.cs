using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Design;

namespace BoldReports.Convertor.CrystalReportToSSRS.Compare
{
    /// <summary>One compared attribute of a section or object.</summary>
    internal sealed class DesignCheck
    {
        public string Band;
        public string Item;
        public string Attribute;
        public string Crystal;
        public string Rdl;
        public bool Ok;

        /// <summary>A difference the mapping ledger records as an approximation (RDL has no exact equivalent).</summary>
        public bool Documented;
        public string Note;
    }

    internal sealed class DesignComparison
    {
        public List<DesignCheck> Checks = new List<DesignCheck>();
        public int Total => Checks.Count;
        public int Matched => Checks.Count(c => c.Ok);
        public int Documented => Checks.Count(c => !c.Ok && c.Documented);
        public int Unexplained => Checks.Count(c => !c.Ok && !c.Documented);
        public double Score => Total == 0 ? 1 : (double)Matched / Total;
        public bool Pass => Unexplained == 0;
    }

    /// <summary>
    /// Compares the Crystal design with the RDL design section by section and object by object (objects keep their
    /// Crystal names in the RDL): position and size (within 1/96 inch), font, colours, borders, alignment, rotation,
    /// static text and suppression. A difference is "documented" when the mapping ledger marks that property of the
    /// object as approximated.
    /// </summary>
    internal static class DesignComparer
    {
        const double Tolerance = 15;

        public static DesignComparison Compare(DesignModel crystal, DesignModel rdl, Ledger ledger)
        {
            var result = new DesignComparison();
            var rdlItems = rdl.Bands.SelectMany(b => b.Items.Select(i => (band: b, item: i))).GroupBy(p => p.item.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (DesignBand band in crystal.Bands)
            {
                DesignBand other = rdl.Band(band.Name);
                if (other == null || other.Missing)
                {
                    // A suppressed section, or one without height or objects, draws nothing.
                    bool suppressed = band.Suppressed || (band.Height <= 1 && band.Items.Count == 0);
                    result.Checks.Add(new DesignCheck
                    {
                        Band = band.Name, Item = "(section)", Attribute = "present", Crystal = suppressed ? "suppressed" : "yes", Rdl = "no",
                        Ok = suppressed, Note = suppressed ? "a suppressed section draws nothing and is not written" : null,
                    });
                    if (suppressed)
                    {
                        continue;
                    }
                }
                else
                {
                    Check(result, ledger, band.Name, "(section)", "height", Inches(band.Height), Inches(other.Height), Math.Abs(band.Height - other.Height) <= Tolerance || (band.Height <= 1 && other.Height <= 20), "Height");
                }
                foreach (DesignItem item in band.Items)
                {
                    DesignItem match = null;
                    bool moved = false;
                    if (rdlItems.TryGetValue(item.Name ?? string.Empty, out var candidates))
                    {
                        var same = candidates.FirstOrDefault(c => string.Equals(c.band.Name, band.Name, StringComparison.OrdinalIgnoreCase));
                        match = same.item ?? candidates[0].item;
                        moved = same.item == null;
                    }
                    if (match == null)
                    {
                        Check(result, ledger, band.Name, item.Name, "present", item.Kind, "missing", false, "Kind", "SectionCode");
                        continue;
                    }
                    Check(result, ledger, band.Name, item.Name, "kind", item.Kind, match.Kind, Compatible(item.Kind, match.Kind), "Kind");
                    if (moved)
                    {
                        Check(result, ledger, band.Name, item.Name, "section", band.Name, "another section", false, "SectionCode");
                    }
                    else
                    {
                        Check(result, ledger, band.Name, item.Name, "left", Inches(item.Left), Inches(match.Left), Near(item.Left, match.Left), "Left");
                        Check(result, ledger, band.Name, item.Name, "top", Inches(item.Top), Inches(match.Top), Near(item.Top, match.Top), "Top");
                        Check(result, ledger, band.Name, item.Name, "width", Inches(item.Width), Inches(match.Width), Near(item.Width, match.Width), "Width", "Right");
                        if (item.EndBand == null && item.Extra != "extend")
                        {
                            Check(result, ledger, band.Name, item.Name, "height", Inches(item.Height), Inches(match.Height), Near(item.Height, match.Height), "Height", "Bottom");
                        }
                    }
                    Check(result, ledger, band.Name, item.Name, "suppressed", Bool(item.Hidden), Bool(match.Hidden), item.Hidden == match.Hidden, "Format/EnableSuppress");
                    switch (item.Kind)
                    {
                        case "Text":
                        case "Field":
                            if (match.Kind == "Barcode")
                            {
                                // The barcode item draws bars from the value; the font, alignment and formatting of
                                // the Crystal text object were how it encoded them, and no longer apply.
                                result.Checks.Add(new DesignCheck
                                {
                                    Band = band.Name, Item = item.Name, Attribute = "barcode", Crystal = "drawn in a barcode font",
                                    Rdl = "Bold Reports barcode item", Ok = true,
                                    Note = "the barcode encodes the value itself, so the text object's font and formatting no longer apply",
                                });
                                break;
                            }
                            CompareText(result, ledger, band.Name, item, match);
                            break;
                        case "Line":
                        case "Box":
                            CompareLines(result, ledger, band.Name, item, match);
                            break;
                    }
                }
            }
            return result;
        }

        static void CompareText(DesignComparison result, Ledger ledger, string band, DesignItem c, DesignItem r)
        {
            _rdlItem = r;
            string n = c.Name;
            if (!c.Bound && !r.Bound)
            {
                Check(result, ledger, band, n, "text", c.Text, r.Text, Normalize(c.Text) == Normalize(r.Text), "Text", "Paragraphs");
            }
            Check(result, ledger, band, n, "font", c.FontFamily, r.FontFamily, string.Equals(c.FontFamily, r.FontFamily, StringComparison.OrdinalIgnoreCase), "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "font size", c.FontSize.ToString("0.##", CultureInfo.InvariantCulture), r.FontSize.ToString("0.##", CultureInfo.InvariantCulture), Math.Abs(c.FontSize - r.FontSize) < 0.11, "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "bold", Bool(c.Bold), Bool(r.Bold), c.Bold == r.Bold, "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "italic", Bool(c.Italic), Bool(r.Italic), c.Italic == r.Italic, "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "underline", Bool(c.Underline), Bool(r.Underline), c.Underline == r.Underline, "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "strikethrough", Bool(c.Strikeout), Bool(r.Strikeout), c.Strikeout == r.Strikeout, "FontColor/Font", "Paragraphs");
            Check(result, ledger, band, n, "colour", c.Color, r.Color, Same(c.Color, r.Color), "FontColor/Color", "Paragraphs");
            Check(result, ledger, band, n, "background", c.Background ?? "none", r.Background ?? "none", Same(c.Background, r.Background), "Border/BackgroundColor");
            Check(result, ledger, band, n, "alignment", c.HAlign, r.HAlign, SameAlign(c.HAlign, r.HAlign), "Format/HorizontalAlignment", "Paragraphs");
            Check(result, ledger, band, n, "rotation", c.Rotation.ToString(CultureInfo.InvariantCulture), r.Rotation.ToString(CultureInfo.InvariantCulture), c.Rotation == r.Rotation, "Format/TextRotationAngle");
            CompareBorders(result, ledger, band, c, r, "Border/");
            _rdlItem = null;
        }

        static void CompareLines(DesignComparison result, Ledger ledger, string band, DesignItem c, DesignItem r)
        {
            if (c.Kind == "Box")
            {
                CompareBorders(result, ledger, band, c, r, "LineStyle");
                Check(result, ledger, band, c.Name, "fill", c.Background ?? "none", r.Background ?? "none", Same(c.Background, r.Background), "FillColor");
            }
            else
            {
                string cs = c.BorderTop, rs = r.BorderTop == "None" ? r.BorderLeft : r.BorderTop;
                Check(result, ledger, band, c.Name, "line style", cs, rs, cs == rs, "LineStyle");
                Check(result, ledger, band, c.Name, "line colour", c.BorderColor, r.BorderColor, Same(c.BorderColor, r.BorderColor), "LineColor");
            }
            Check(result, ledger, band, c.Name, "line width", c.BorderWidth.ToString("0.##", CultureInfo.InvariantCulture) + "pt", r.BorderWidth.ToString("0.##", CultureInfo.InvariantCulture) + "pt",
                Math.Abs(c.BorderWidth - r.BorderWidth) <= 0.35, "LineThickness");
        }

        static void CompareBorders(DesignComparison result, Ledger ledger, string band, DesignItem c, DesignItem r, string property)
        {
            Check(result, ledger, band, c.Name, "border left", c.BorderLeft, r.BorderLeft, c.BorderLeft == r.BorderLeft, property);
            Check(result, ledger, band, c.Name, "border right", c.BorderRight, r.BorderRight, c.BorderRight == r.BorderRight, property);
            Check(result, ledger, band, c.Name, "border top", c.BorderTop, r.BorderTop, c.BorderTop == r.BorderTop, property);
            Check(result, ledger, band, c.Name, "border bottom", c.BorderBottom, r.BorderBottom, c.BorderBottom == r.BorderBottom, property);
            if (c.HasBorder)
            {
                Check(result, ledger, band, c.Name, "border colour", c.BorderColor, r.BorderColor, Same(c.BorderColor, r.BorderColor), property, "LineColor");
            }
        }

        // The RDL item being checked (CompareText / CompareLines set it): its attributes set by an expression match.
        [ThreadStatic]
        static DesignItem _rdlItem;

        static void Check(DesignComparison result, Ledger ledger, string band, string item, string attribute, string crystal, string rdl, bool ok, params string[] properties)
        {
            var check = new DesignCheck { Band = band, Item = item, Attribute = attribute, Crystal = crystal, Rdl = rdl, Ok = ok };
            if (!ok && _rdlItem != null && _rdlItem.Name == item && _rdlItem.ByFormula.Contains(attribute))
            {
                check.Ok = true;
                check.Rdl = "(by formula)";
                check.Note = "set by the Crystal condition formula's expression";
            }
            if (!ok && ledger != null)
            {
                string note = ledger.Approximation(item, properties);
                if (note != null)
                {
                    check.Documented = true;
                    check.Note = note;
                }
            }
            result.Checks.Add(check);
        }

        static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;

        static bool Compatible(string crystal, string rdl) =>
            crystal == rdl || (crystal == "Field" && rdl == "Text") || (crystal == "Picture" && (rdl == "Box" || rdl == "Text")) ||
            (crystal == "OnDemandSubreport" && (rdl == "Text" || rdl == "Subreport")) ||
            // Crystal has no barcode object: it draws one as a field or text object in a barcode font, which the
            // converter maps to the Bold Reports barcode item.
            ((crystal == "Field" || crystal == "Text") && rdl == "Barcode");

        static bool Same(string a, string b) => string.Equals(a ?? "none", b ?? "none", StringComparison.OrdinalIgnoreCase);

        // General (Crystal's default) aligns text left and numbers right.
        static bool SameAlign(string a, string b) =>
            a == b || (a == "General" && (b == "Left" || b == "Right")) || (b == "General" && (a == "Left" || a == "Right")) || (a == "Justify" && b == "Left");

        static string Normalize(string text) => string.Join(" ", (text ?? string.Empty).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));

        static string Bool(bool value) => value ? "yes" : "no";

        static string Inches(double twips) => (twips / 1440).ToString("0.000", CultureInfo.InvariantCulture) + "in";
    }
}
