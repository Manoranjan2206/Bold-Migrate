using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// XXE-safe XML helpers for .NET Framework 4.8 where <see cref="XDocument"/> and
    /// <see cref="XElement"/> permit DTD processing and external resolvers by default.
    /// </summary>
    internal static class SafeCrystalXml
    {
        public static XmlReaderSettings CreateReaderSettings() => new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        public static XDocument LoadFile(string path, LoadOptions options = LoadOptions.None)
        {
            using (var fs = File.OpenRead(path))
            using (var reader = XmlReader.Create(fs, CreateReaderSettings()))
            {
                return XDocument.Load(reader, options);
            }
        }

        public static XDocument Load(Stream stream, LoadOptions options = LoadOptions.None)
        {
            using (var reader = XmlReader.Create(stream, CreateReaderSettings()))
            {
                return XDocument.Load(reader, options);
            }
        }

        public static XDocument LoadBytes(byte[] bytes, LoadOptions options = LoadOptions.None)
        {
            using (var ms = new MemoryStream(bytes))
            using (var reader = XmlReader.Create(ms, CreateReaderSettings()))
            {
                return XDocument.Load(reader, options);
            }
        }

        public static XDocument Parse(string xml, LoadOptions options = LoadOptions.None)
        {
            using (var sr = new StringReader(xml))
            using (var reader = XmlReader.Create(sr, CreateReaderSettings()))
            {
                return XDocument.Load(reader, options);
            }
        }

        public static XElement LoadElement(Stream stream, LoadOptions options = LoadOptions.None)
        {
            using (var reader = XmlReader.Create(stream, CreateReaderSettings()))
            {
                return XElement.Load(reader, options);
            }
        }
    }
}
