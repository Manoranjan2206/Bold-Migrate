using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Rdl
{
    /// <summary>
    /// Crystal shows a subreport inside its object's frame: what reaches past the frame's right edge is cut off. A child
    /// report keeps the width of its sections (the page width), and Bold Reports lays it out at that width and widens the
    /// parent's page around it, so the parent's items to the right of it move right. The child report is made as wide as
    /// the widest subreport object that shows it; what is wider is narrowed to end at that edge (DesignerShape keeps the
    /// nested items inside their containers).
    /// </summary>
    internal static class SubreportFrames
    {
        /// <param name="documents">every RDL of one conversion, with the file name (without .rdl) each is written to</param>
        public static void Fit(IList<(string file, XDocument rdl)> documents)
        {
            List<XElement> frames = documents.SelectMany(d => d.rdl.Root.Descendants(R.Ns + "Subreport")).ToList();
            foreach ((string file, XDocument rdl) in documents)
            {
                List<double> widths = frames
                    .Where(s => string.Equals(Path.GetFileNameWithoutExtension(((string)s.Element(R.Ns + "ReportName") ?? string.Empty).Trim()), file, StringComparison.OrdinalIgnoreCase))
                    .Select(s => Inches(s, "Width")).Where(w => w > 0).ToList();
                if (widths.Count > 0)
                {
                    Narrow(rdl.Root, widths.Max());
                }
            }
        }

        static void Narrow(XElement root, double frame)
        {
            XElement section = root.Element(R.Ns + "ReportSections")?.Element(R.Ns + "ReportSection") ?? root.Descendants(R.Ns + "ReportSection").FirstOrDefault();
            double width = Inches(section, "Width");
            if (section == null || width <= frame + 0.0001)
            {
                return;
            }
            section.SetElementValue(R.Ns + "Width", Text(frame));
            XElement page = section.Element(R.Ns + "Page");
            foreach (string name in new[] { "PageWidth", "InteractiveWidth" })
            {
                if (page?.Element(R.Ns + name) != null && Inches(page, name) > frame)
                {
                    page.SetElementValue(R.Ns + name, Text(frame));
                }
            }
            foreach (XElement item in section.Element(R.Ns + "Body")?.Element(R.Ns + "ReportItems")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                double left = Inches(item, "Left");
                if (item.Name.LocalName == "Tablix")
                {
                    NarrowTablix(item, Math.Max(0, frame - left));
                }
                else if (left + Inches(item, "Width") > frame)
                {
                    item.SetElementValue(R.Ns + "Width", Text(Math.Max(0, frame - left)));
                }
            }
        }

        // The columns from the right give up what is past the edge; each cell's content keeps its column's width.
        static void NarrowTablix(XElement tablix, double room)
        {
            List<XElement> columns = tablix.Element(R.Ns + "TablixBody")?.Element(R.Ns + "TablixColumns")?.Elements(R.Ns + "TablixColumn").ToList();
            if (columns == null || columns.Count == 0)
            {
                return;
            }
            double excess = columns.Sum(c => Inches(c, "Width")) - room;
            for (int i = columns.Count - 1; i >= 0 && excess > 0.00001; i--)
            {
                double w = Inches(columns[i], "Width");
                double cut = Math.Min(excess, Math.Max(0, w - 0.01));
                columns[i].SetElementValue(R.Ns + "Width", Text(w - cut));
                excess -= cut;
                foreach (XElement row in tablix.Element(R.Ns + "TablixBody").Element(R.Ns + "TablixRows").Elements(R.Ns + "TablixRow"))
                {
                    XElement content = row.Element(R.Ns + "TablixCells")?.Elements(R.Ns + "TablixCell").ElementAtOrDefault(i)?.Element(R.Ns + "CellContents")?.Elements().FirstOrDefault();
                    if (content?.Element(R.Ns + "Width") != null)
                    {
                        content.SetElementValue(R.Ns + "Width", Text(Math.Max(0, Inches(content, "Width") - cut)));
                    }
                }
            }
            if (Inches(tablix, "Width") > room)
            {
                tablix.SetElementValue(R.Ns + "Width", Text(room));
            }
        }

        static double Inches(XElement element, string name)
        {
            string value = element?.Element(R.Ns + name)?.Value;
            return value != null && value.EndsWith("in", StringComparison.Ordinal) &&
                   double.TryParse(value.Substring(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        }

        static string Text(double inches) => inches.ToString("0.#####", CultureInfo.InvariantCulture) + "in";
    }
}
