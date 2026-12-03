using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    /// <summary>
    /// Renders PDF pages to PNG with Windows' own PDF renderer (Windows.Data.Pdf). It runs in BoldRender (--raster):
    /// the WinRT contracts package it needs cannot be used by this old-style project.
    /// </summary>
    internal static class PdfRaster
    {
        /// <summary>Writes &lt;prefix&gt;-p1.png, -p2.png ... for up to <paramref name="maxPages"/> pages; returns the files.</summary>
        public static List<string> Render(Settings settings, string pdf, string prefix, int maxPages, out int pageCount)
        {
            ProcessRunner.Run run = ProcessRunner.Start(settings.BoldRender, "--raster " + ProcessRunner.Quote(pdf) + " " + ProcessRunner.Quote(prefix) + " " +
                                                        maxPages.ToString(CultureInfo.InvariantCulture), settings.TimeoutSeconds);
            Match pages = Regex.Match(run.Output ?? string.Empty, @"^pages (\d+)", RegexOptions.Multiline);
            pageCount = pages.Success ? int.Parse(pages.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            return Enumerable.Range(1, maxPages).Select(i => prefix + "-p" + i.ToString(CultureInfo.InvariantCulture) + ".png").Where(File.Exists).ToList();
        }
    }
}
