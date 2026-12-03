using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace BoldReports.Convertor.CrystalReportToSSRS.BoldRender
{
    /// <summary>Renders PDF pages to PNG with Windows' own PDF renderer (Windows.Data.Pdf).</summary>
    internal static class PdfRaster
    {
        /// <summary>Pixels per inch of every snapshot (design and preview), so snapshots line up when compared.</summary>
        public const int Dpi = 96;

        /// <summary>Writes &lt;prefix&gt;-p1.png, -p2.png ... for up to <paramref name="maxPages"/> pages; returns the files.</summary>
        public static List<string> Render(string pdf, string prefix, int maxPages, out int pageCount)
        {
            // On a thread-pool (MTA) thread: WinRT objects made on BoldRender's [STAThread] main thread kept the process
            // from exiting after Main returned (it ran in the long-lived studio process before, where that never showed).
            var result = Task.Run(() => RenderAsync(pdf, prefix, maxPages)).GetAwaiter().GetResult();
            pageCount = result.pages;
            return result.files;
        }

        static async Task<(List<string> files, int pages)> RenderAsync(string pdf, string prefix, int maxPages)
        {
            var files = new List<string>();
            StorageFile file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdf));
            PdfDocument document = await PdfDocument.LoadFromFileAsync(file);
            StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(prefix)));
            for (uint i = 0; i < document.PageCount && i < maxPages; i++)
            {
                using (PdfPage page = document.GetPage(i))
                {
                    // Page.Size is in device-independent pixels (96 per inch).
                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Round(page.Size.Width * Dpi / 96.0),
                        DestinationHeight = (uint)Math.Round(page.Size.Height * Dpi / 96.0),
                        BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
                    };
                    string png = prefix + "-p" + (i + 1) + ".png";
                    StorageFile target = await folder.CreateFileAsync(Path.GetFileName(png), CreationCollisionOption.ReplaceExisting);
                    using (IRandomAccessStream stream = await target.OpenAsync(FileAccessMode.ReadWrite))
                    {
                        await page.RenderToStreamAsync(stream, options);
                    }
                    files.Add(png);
                }
            }
            return (files, (int)document.PageCount);
        }
    }
}
