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
        /// How much of a report's tables one candidate document covers.
        /// </summary>
        public sealed class Match
        {
            public string File;
            public int Covered;
            public int Total;

            /// <summary>The tables the document has no element for, as the report spells them.</summary>
            public List<string> Missing = new List<string>();

            public bool IsComplete => Missing.Count == 0;
        }

        /// <summary>
        /// A document must cover at least this much of a report's tables to be taken as its data set. A report's own
        /// data set regularly leaves out the tables that happened to be empty when it was saved — an export of one
        /// order carries no rows for the note and attachment tables, and writes no element for them — so requiring
        /// every table rejects the very file the customer sent. Below this, the document is more likely to belong to
        /// a different report than to be an incomplete export of this one. The bar is low because the document that covers
        /// the most tables already wins, so this only rejects a folder holding nothing relevant; what a chosen document
        /// did not supply is reported rather than hidden.
        /// </summary>
        public const double MinimumCoverage = 0.25;

        /// <summary>
        /// The .xml or .xsd document in <paramref name="folders"/> that best covers <paramref name="tables"/>: the data
        /// set the report was designed against, saved under another name. A document covering every table wins; failing
        /// that, the one covering the most, if it reaches <see cref="MinimumCoverage"/>.
        /// </summary>
        public static string Find(IEnumerable<string> folders, IReadOnlyCollection<string> tables) => Find(folders, tables, out _);

        /// <inheritdoc cref="Find(IEnumerable{string}, IReadOnlyCollection{string})"/>
        /// <param name="match">What the chosen document covers, so the caller can say which tables it did not supply;
        /// null when no document reached <see cref="MinimumCoverage"/>.</param>
        public static string Find(IEnumerable<string> folders, IReadOnlyCollection<string> tables, out Match match)
        {
            match = null;
            if (folders == null || tables == null || tables.Count == 0)
            {
                return null;
            }

            Match best = null;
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
                    if (data == null || !data.HasData)
                    {
                        continue;
                    }

                    var candidate = new Match { File = Path.GetFullPath(file), Total = tables.Count };
                    foreach (string table in tables)
                    {
                        if (data.PathOf(table) != null)
                        {
                            candidate.Covered++;
                        }
                        else
                        {
                            candidate.Missing.Add(table);
                        }
                    }

                    if (candidate.IsComplete)
                    {
                        match = candidate;
                        return candidate.File;
                    }
                    if (best == null || candidate.Covered > best.Covered)
                    {
                        best = candidate;
                    }
                }
            }

            if (best != null && best.Covered >= Math.Max(1, (int)Math.Ceiling(tables.Count * MinimumCoverage)))
            {
                match = best;
                return best.File;
            }
            return null;
        }
    }
}
