using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Design
{
    /// <summary>
    /// Draws a <see cref="DesignModel"/> the way a report designer shows it: each section as a labelled band with its
    /// objects at their positions, in their fonts, colours and borders; data-bound text shows as «object name».
    /// The Crystal and the RDL design are drawn by this one renderer at 96 dpi, so equal designs give equal images.
    /// For the image comparison, <c>itemsOnly</c> leaves out what only explains the picture (the title, the section bars
    /// and labels, the marks of suppressed sections): a box that spans sections covers the section bars in Crystal's
    /// drawing but not in the RDL's, where it is split per section, and that is not a difference in the report.
    /// </summary>
    internal static class DesignRenderer
    {
        const int Gutter = 54;
        const int Bar = 16;
        const double TwipsPerPixel = 15;

        static int Px(double twips) => (int)Math.Round(twips / TwipsPerPixel);

        public static void Render(DesignModel model, string png, string title, bool itemsOnly = false)
        {
            double width = Math.Max(model.Width, model.Bands.SelectMany(b => b.Items).Select(i => i.Left + Math.Max(0, i.Width)).DefaultIfEmpty(0).Max());
            int pageWidth = Gutter + Px(width) + 12;
            // Items only: the sections follow each other with nothing between them, as on the page.
            int titleHeight = itemsOnly ? 4 : 22, bar = itemsOnly ? 0 : Bar;
            var tops = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int y = titleHeight;
            foreach (DesignBand band in model.Bands)
            {
                tops[band.Name] = y + bar;
                y += bar + Math.Max(3, Px(band.Height));
            }
            int height = y + 8;

            using (var bitmap = new Bitmap(Math.Max(pageWidth, 300), Math.Max(height, 60), PixelFormat.Format24bppRgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                bitmap.SetResolution(96, 96);
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.None;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (itemsOnly)
                {
                    foreach (DesignBand band in model.Bands)
                    {
                        foreach (DesignItem item in band.Items)
                        {
                            DrawItem(g, item, Gutter, tops[band.Name], tops);
                        }
                    }
                    bitmap.Save(png, ImageFormat.Png);
                    return;
                }
                using (var titleFont = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point))
                {
                    g.DrawString(title, titleFont, Brushes.Black, 4, 3);
                }
                using (var barFont = new Font("Segoe UI", 7.5f, FontStyle.Regular, GraphicsUnit.Point))
                using (var barBrush = new SolidBrush(Color.FromArgb(222, 228, 236)))
                using (var missingBrush = new SolidBrush(Color.FromArgb(255, 205, 205)))
                using (var gutterBrush = new SolidBrush(Color.FromArgb(244, 244, 244)))
                using (var hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(70, 128, 128, 128), Color.Transparent))
                {
                    foreach (DesignBand band in model.Bands)
                    {
                        int top = tops[band.Name];
                        int bandHeight = Math.Max(3, Px(band.Height));
                        g.FillRectangle(band.Missing ? missingBrush : barBrush, 0, top - Bar, pageWidth, Bar);
                        string label = band.Label + "  (" + band.Name + ")" + (band.Missing ? "  - not in the RDL" : band.Suppressed ? "  - suppressed" : string.Empty);
                        g.DrawString(label, barFont, Brushes.Black, Gutter + 2, top - Bar + 1);
                        g.FillRectangle(gutterBrush, 0, top, Gutter - 2, bandHeight);
                        g.DrawString(band.Short, barFont, Brushes.DimGray, 3, top + 2);
                        g.DrawLine(Pens.Silver, Gutter - 2, top + bandHeight, pageWidth, top + bandHeight);
                        if (band.Suppressed)
                        {
                            g.FillRectangle(hatch, Gutter, top, pageWidth - Gutter, bandHeight);
                        }
                    }
                }
                foreach (DesignBand band in model.Bands)
                {
                    foreach (DesignItem item in band.Items)
                    {
                        DrawItem(g, item, Gutter, tops[band.Name], tops);
                    }
                }
                bitmap.Save(png, ImageFormat.Png);
            }
        }

        static void DrawItem(Graphics g, DesignItem item, int originX, int originY, Dictionary<string, int> tops)
        {
            int x = originX + Px(item.Left), y = originY + Px(item.Top);
            int w = Px(item.Width), h = Px(item.Height);
            if (item.EndBand != null && tops.TryGetValue(item.EndBand, out int endTop))
            {
                h = endTop + Px(item.EndBottom) - y;
            }
            if (item.Kind == "Line")
            {
                using (Pen pen = MakePen(item.BorderColor, item.BorderWidth, item.BorderTop == "None" ? item.BorderLeft : item.BorderTop))
                {
                    g.DrawLine(pen, x, y, x + w, y + Math.Max(0, h));
                }
                return;
            }
            var bounds = new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
            if (item.Shadow)
            {
                // As the converter draws it: black, 0.05in (72 twips) to the right and below.
                g.FillRectangle(Brushes.Black, new Rectangle(bounds.X + Px(72), bounds.Y + Px(72), bounds.Width, bounds.Height));
            }
            string background = item.Background;
            if (background == null)
            {
                switch (item.Kind)
                {
                    case "Picture": background = "#f0f0f0"; break;
                    case "Subreport":
                    case "OnDemandSubreport": background = "#fff6dc"; break;
                    case "Chart": background = "#e8f2ff"; break;
                    case "CrossTab": background = "#ecfaec"; break;
                    case "Other": background = "#f5f5f5"; break;
                }
            }
            if (background != null)
            {
                using (var brush = new SolidBrush(Units.ToColor(background, Color.White)))
                {
                    g.FillRectangle(brush, bounds);
                }
            }
            // The designer frame of every object (thin dotted), then its own borders; a piece of a box that spans
            // sections stays open where the box goes on.
            bool openTop = item.Continues?.Contains("top") == true, openBottom = item.Continues?.Contains("bottom") == true;
            using (var frame = new Pen(Color.FromArgb(185, 185, 185)) { DashStyle = DashStyle.Dot })
            {
                if (!openTop && !openBottom)
                {
                    g.DrawRectangle(frame, bounds);
                }
                else
                {
                    g.DrawLine(frame, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom);
                    g.DrawLine(frame, bounds.Right, bounds.Top, bounds.Right, bounds.Bottom);
                    if (!openTop)
                    {
                        g.DrawLine(frame, bounds.Left, bounds.Top, bounds.Right, bounds.Top);
                    }
                    if (!openBottom)
                    {
                        g.DrawLine(frame, bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom);
                    }
                }
            }
            DrawBorders(g, item, bounds, openTop, openBottom);
            if (item.Kind == "Barcode")
            {
                // Both sides draw a barcode the same way: what Crystal shows depends on a commercial font being
                // installed, and what Bold Reports shows is drawn by the barcode item, so comparing either one's
                // glyphs would measure the font rather than the conversion.
                DrawBars(g, bounds);
                return;
            }
            string text = item.Bound ? "«" + item.Name + "»" : item.Text;
            if (!string.IsNullOrEmpty(text) && item.Kind != "Box")
            {
                DrawText(g, item, bounds, text);
            }
        }

        /// <summary>A barcode, drawn schematically as evenly spaced bars filling the item.</summary>
        static void DrawBars(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 2 || bounds.Height <= 2)
            {
                return;
            }
            int step = Math.Max(2, bounds.Width / 24);
            int bar = Math.Max(1, step / 2);
            for (int x = bounds.Left + 1; x + bar <= bounds.Right - 1; x += step)
            {
                g.FillRectangle(Brushes.Black, new Rectangle(x, bounds.Top + 1, bar, Math.Max(1, bounds.Height - 2)));
            }
        }

        static void DrawBorders(Graphics g, DesignItem item, Rectangle r, bool openTop = false, bool openBottom = false)
        {
            void Side(string style, int x1, int y1, int x2, int y2)
            {
                if (style == "None")
                {
                    return;
                }
                using (Pen pen = MakePen(item.BorderColor, item.BorderWidth, style))
                {
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
            }
            Side(openTop ? "None" : item.BorderTop, r.Left, r.Top, r.Right, r.Top);
            Side(openBottom ? "None" : item.BorderBottom, r.Left, r.Bottom, r.Right, r.Bottom);
            Side(item.BorderLeft, r.Left, r.Top, r.Left, r.Bottom);
            Side(item.BorderRight, r.Right, r.Top, r.Right, r.Bottom);
        }

        static Pen MakePen(string color, double widthPoints, string style)
        {
            var pen = new Pen(Units.ToColor(color, Color.Black), (float)Math.Max(1, widthPoints * 96 / 72));
            if (style == "Dashed")
            {
                pen.DashStyle = DashStyle.Dash;
            }
            else if (style == "Dotted")
            {
                pen.DashStyle = DashStyle.Dot;
            }
            return pen;
        }

        static void DrawText(Graphics g, DesignItem item, Rectangle bounds, string text)
        {
            FontStyle style = FontStyle.Regular;
            if (item.Bold) style |= FontStyle.Bold;
            if (item.Italic) style |= FontStyle.Italic;
            if (item.Underline) style |= FontStyle.Underline;
            if (item.Strikeout) style |= FontStyle.Strikeout;
            using (var font = new Font(item.FontFamily, (float)Math.Max(1, item.FontSize), style, GraphicsUnit.Point))
            using (var brush = new SolidBrush(Units.ToColor(item.Color, Color.Black)))
            using (var format = new StringFormat())
            {
                format.Alignment = item.HAlign == "Center" ? StringAlignment.Center : item.HAlign == "Right" ? StringAlignment.Far : StringAlignment.Near;
                format.LineAlignment = item.VAlign == "Middle" ? StringAlignment.Center : item.VAlign == "Bottom" ? StringAlignment.Far : StringAlignment.Near;
                format.Trimming = StringTrimming.None;
                GraphicsState state = g.Save();
                g.SetClip(bounds);
                if (item.Rotation == 0)
                {
                    g.DrawString(text, font, brush, bounds, format);
                }
                else
                {
                    // 270 reads top to bottom (turned clockwise), 90 bottom to top.
                    g.TranslateTransform(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f);
                    g.RotateTransform(item.Rotation == 270 ? 90 : -90);
                    g.DrawString(text, font, brush, new RectangleF(-bounds.Height / 2f, -bounds.Width / 2f, bounds.Height, bounds.Width), format);
                }
                g.Restore(state);
            }
        }
    }
}
