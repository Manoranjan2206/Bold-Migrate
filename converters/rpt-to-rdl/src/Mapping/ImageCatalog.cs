using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// The pictures the extractor saved from the .rpt's OLE container (EmbeddedObjects), as RDL embedded images. The
    /// main report's pictures live in root "Embedding n" storages, each subreport's in a "Subdocument n" storage.
    /// </summary>
    internal sealed class ImageCatalog
    {
        sealed class Embedded
        {
            public string Location;
            public string File;
            public string Format;
            public int Document; // 0 = main report, n = Subdocument n
            public int Number;
            public LedgerEntry[] Entries;
        }

        static readonly Regex Subdocument = new Regex(@"^/Subdocument (\d+)/", RegexOptions.Compiled);
        static readonly Regex EmbeddingNumber = new Regex(@"Embedding (\d+)/", RegexOptions.Compiled);

        readonly List<Embedded> _images = new List<Embedded>();
        readonly string _directory;
        readonly Dictionary<string, (string mime, string data)> _encoded = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        public ImageCatalog(XElement root, string xmlDirectory, Ledger ledger)
        {
            _directory = xmlDirectory;
            foreach (XElement e in root.Elements("EmbeddedObjects").Elements("EmbeddedObject"))
            {
                string location = (string)e.Attribute("location") ?? string.Empty;
                Match sub = Subdocument.Match(location);
                Match number = EmbeddingNumber.Match(location);
                _images.Add(new Embedded
                {
                    Location = location,
                    File = (string)e.Attribute("file"),
                    Format = (string)e.Attribute("format"),
                    Document = sub.Success ? int.Parse(sub.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                    Number = number.Success ? int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                    Entries = new[] { "location", "format", "size", "file" }
                        .Select(a => ledger.Add("(file)", "EmbeddedObject", location, a, (string)e.Attribute(a)))
                        .ToArray(),
                });
            }
        }

        public bool AllSame => _images.Select(i => i.File).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;

        /// <summary>
        /// The embedded image for the <paramref name="pictureIndex"/>-th picture of a report. <paramref name="documentIndex"/>
        /// is 0 for the main report and the subreport's 1-based position otherwise. <paramref name="exact"/> is false when the
        /// image was matched by order only.
        /// </summary>
        public string ImageFor(int documentIndex, int pictureIndex, out bool exact)
        {
            exact = true;
            if (_images.Count == 0)
            {
                return null;
            }
            Embedded chosen;
            if (AllSame)
            {
                chosen = _images[0];
            }
            else
            {
                exact = false;
                List<int> documents = _images.Select(i => i.Document).Distinct().OrderBy(d => d).ToList();
                int document = documentIndex == 0 ? 0 : documents.Where(d => d > 0).ElementAtOrDefault(documentIndex - 1);
                List<Embedded> candidates = _images.Where(i => i.Document == document).OrderBy(i => i.Number).ToList();
                chosen = candidates.ElementAtOrDefault(pictureIndex) ?? candidates.FirstOrDefault() ?? _images[0];
            }
            foreach (LedgerEntry entry in _images.Where(i => string.Equals(i.File, chosen.File, StringComparison.OrdinalIgnoreCase)).SelectMany(i => i.Entries))
            {
                if (entry.Status == MapStatus.Unmapped)
                {
                    entry.Status = MapStatus.Mapped;
                    entry.RdlTarget = "EmbeddedImages/EmbeddedImage";
                    entry.Note = "picture data, stored as PNG";
                }
            }
            return NameOf(chosen);
        }

        static string NameOf(Embedded image) => RdlNames.Identifier(Path.GetFileNameWithoutExtension(image.File ?? "image"), "Image");

        /// <summary>The EmbeddedImage elements for the images a report uses.</summary>
        public IEnumerable<XElement> EmbeddedImages(IEnumerable<string> names)
        {
            foreach (string name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                Embedded image = _images.FirstOrDefault(i => NameOf(i) == name);
                if (image == null)
                {
                    continue;
                }
                if (!_encoded.TryGetValue(name, out (string mime, string data) encoded))
                {
                    encoded = Encode(Path.Combine(_directory, image.File));
                    _encoded[name] = encoded;
                }
                yield return R.E("EmbeddedImage", new XAttribute("Name", name), R.E("MIMEType", encoded.mime), R.E("ImageData", encoded.data));
            }
        }

        /// <summary>BMP and metafiles become PNG (lossless, far smaller); JPEG, PNG and GIF are kept as they are.</summary>
        static (string mime, string data) Encode(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                    return ("image/jpeg", Convert.ToBase64String(bytes));
                case ".png":
                    return ("image/png", Convert.ToBase64String(bytes));
                case ".gif":
                    return ("image/gif", Convert.ToBase64String(bytes));
            }
            try
            {
                using (var input = new MemoryStream(bytes))
                using (Image image = Image.FromStream(input))
                using (var bitmap = new Bitmap(image.Width, image.Height))
                using (var output = new MemoryStream())
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Color.Transparent);
                        g.DrawImage(image, 0, 0, image.Width, image.Height);
                    }
                    bitmap.Save(output, ImageFormat.Png);
                    return ("image/png", Convert.ToBase64String(output.ToArray()));
                }
            }
            catch (Exception)
            {
                return ("image/bmp", Convert.ToBase64String(bytes));
            }
        }
    }
}
