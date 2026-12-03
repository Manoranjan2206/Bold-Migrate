using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// An XML document Crystal's ADO.NET (XML) driver reads: a data set written with its schema (DataSet.WriteXml with
    /// XmlWriteMode.WriteSchema, often saved as .xsd), or a schema alone. Only a document with data rows can be read by
    /// Bold Reports' XML data source; a schema alone means the application supplies the rows at run time.
    /// </summary>
    internal sealed class XmlDataFile
    {
        const string SchemaNamespace = "http://www.w3.org/2001/XMLSchema";

        /// <summary>The element path of each data element from the root (Root/Parent/Row), in document order, once each.</summary>
        public List<string> Paths { get; } = new List<string>();

        /// <summary>The local names of the data elements (the schema's own elements left out), as spelled.</summary>
        public HashSet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>How many elements the document has at each path (the rows of a table).</summary>
        public Dictionary<string, int> Counts { get; } = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Whether the document holds data elements besides its schema.</summary>
        public bool HasData => Paths.Count > 1;

        /// <summary>The number of elements at <paramref name="path"/> (0 when there are none).</summary>
        public int Rows(string path) => path != null && Counts.TryGetValue(path, out int n) ? n : 0;

        /// <summary>Reads a document's data elements; null when it cannot be read as XML.</summary>
        public static XmlDataFile Read(string file)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file))
                {
                    return null;
                }
                var data = new XmlDataFile();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var path = new List<string>();
                using (XmlReader reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            continue;
                        }
                        while (path.Count > reader.Depth)
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                        // The inline schema (xsd:schema) describes the rows; its elements are not data.
                        while (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == SchemaNamespace)
                        {
                            reader.Skip();
                        }
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            continue;
                        }
                        while (path.Count > reader.Depth)
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                        path.Add(reader.LocalName);
                        data.Names.Add(reader.LocalName);
                        string joined = string.Join("/", path);
                        if (seen.Add(joined))
                        {
                            data.Paths.Add(joined);
                        }
                        data.Counts[joined] = data.Rows(joined) + 1;
                        if (reader.IsEmptyElement)
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                    }
                }
                return data;
            }
            catch (Exception ex) when (ex is XmlException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>The element path of the first data element named <paramref name="table"/> (any case), or null.</summary>
        public string PathOf(string table)
        {
            string name = (table ?? string.Empty).Trim().TrimStart('/');
            if (name.Contains("/"))
            {
                return name;
            }
            return Paths.FirstOrDefault(p => string.Equals(p.Substring(p.LastIndexOf('/') + 1), name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The first .xml or .xsd document in <paramref name="folders"/> that holds data with an element for every one of
        /// <paramref name="tables"/>: the data set the report was designed against, saved under another name.
        /// </summary>
        public static string Find(IEnumerable<string> folders, IReadOnlyCollection<string> tables)
        {
            if (folders == null || tables == null || tables.Count == 0)
            {
                return null;
            }
            foreach (string folder in folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)))
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(folder, "*.xml").Concat(Directory.EnumerateFiles(folder, "*.xsd")).ToList();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (string file in files)
                {
                    XmlDataFile data = Read(file);
                    if (data != null && data.HasData && tables.All(t => data.PathOf(t) != null))
                    {
                        return Path.GetFullPath(file);
                    }
                }
            }
            return null;
        }
    }
}
