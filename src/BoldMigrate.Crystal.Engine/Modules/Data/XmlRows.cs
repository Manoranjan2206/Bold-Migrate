using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;

namespace BoldReports.Convertor.CrystalReportToSSRS.Data
{
    /// <summary>
    /// Rows for the preview, read from an XML data set in a data folder.
    /// <para>
    /// A customer who has their data usually has it as the document their ERP exports and Crystal reads — Prophet 21's
    /// Datastream XML, for one — not as a CSV per table. Without this the preview falls back to dummy rows and the
    /// Crystal-against-Bold-Reports preview comparison never runs on the customer's own data, which is the comparison
    /// that shows the conversion is faithful.
    /// </para>
    /// </summary>
    internal static class XmlRows
    {
        /// <summary>
        /// The one XML data set in <paramref name="dataFolders"/> that best covers <paramref name="tables"/>, or null
        /// when none covers enough of them.
        /// <para>
        /// One document is chosen for the whole report rather than the first document holding each table on its own.
        /// In an ERP schema every report shares table names — in Prophet 21 every one of them has FORMXXXDEF and
        /// HDRXXXXDEF — so a folder of exports would otherwise supply each table from whichever document happened to
        /// be read first, and the preview would show rows from several different documents at once.
        /// </para>
        /// </summary>
        public static string ChooseDocument(IEnumerable<string> dataFolders, IReadOnlyCollection<string> tables) =>
            XmlDataFile.Find(dataFolders, tables);

        /// <summary>
        /// Writes <paramref name="table"/>'s rows out of <paramref name="file"/> as a CSV of
        /// <paramref name="columns"/> at <paramref name="target"/>. Returns the document the rows came from, or null
        /// when it does not hold that table or the table has no rows in it.
        /// </summary>
        public static string TryWriteCsv(string file, string table, IReadOnlyList<string> columns, string target)
        {
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(table) || columns == null || columns.Count == 0)
            {
                return null;
            }

            XmlDataFile data = XmlDataFile.Read(file);
            string path = data == null || !data.HasData ? null : data.PathOf(table);
            if (path == null || data.Rows(path) == 0)
            {
                return null;
            }
            return Write(file, path, columns, target) ? Path.GetFullPath(file) : null;
        }

        /// <summary>
        /// Writes a CSV of <paramref name="columns"/> with no rows: the report's data set covers this table and it is
        /// empty, which is not the same as having no data for it.
        /// </summary>
        public static void WriteEmpty(IReadOnlyList<string> columns, string target) =>
            System.IO.File.WriteAllText(target, string.Join(",", columns.Select(Csv.Field)) + "\r\n", new UTF8Encoding(false));

        /// <summary>Streams the elements at <paramref name="path"/> out of <paramref name="file"/> into a CSV.</summary>
        static bool Write(string file, string path, IReadOnlyList<string> columns, string target)
        {
            try
            {
                var csv = new StringBuilder();
                csv.Append(string.Join(",", columns.Select(Csv.Field))).Append("\r\n");
                int rows = 0;
                var open = new List<string>();

                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true };
                using (XmlReader reader = XmlReader.Create(file, settings))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType == XmlNodeType.EndElement)
                        {
                            if (open.Count > reader.Depth)
                            {
                                open.RemoveRange(reader.Depth, open.Count - reader.Depth);
                            }
                            continue;
                        }
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            continue;
                        }
                        if (open.Count > reader.Depth)
                        {
                            open.RemoveRange(reader.Depth, open.Count - reader.Depth);
                        }
                        open.Add(reader.LocalName);

                        if (!string.Equals(string.Join("/", open), path, StringComparison.OrdinalIgnoreCase))
                        {
                            if (reader.IsEmptyElement)
                            {
                                open.RemoveAt(open.Count - 1);
                            }
                            continue;
                        }

                        // A row element: take its child elements and attributes as the columns.
                        XElement row = reader.IsEmptyElement ? new XElement(reader.LocalName) : (XElement)XNode.ReadFrom(reader);
                        csv.Append(string.Join(",", columns.Select(c => Csv.Field(ValueOf(row, c))))).Append("\r\n");
                        rows++;
                        open.RemoveAt(open.Count - 1);
                    }
                }

                if (rows == 0)
                {
                    return false;
                }
                System.IO.File.WriteAllText(target, csv.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex) when (ex is XmlException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>A column's value: the child element of that name, else the attribute, else empty.</summary>
        static string ValueOf(XElement row, string column)
        {
            XElement child = row.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, column, StringComparison.OrdinalIgnoreCase));
            if (child != null)
            {
                return child.Value;
            }
            XAttribute attribute = row.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, column, StringComparison.OrdinalIgnoreCase));
            return attribute?.Value ?? string.Empty;
        }

        /// <summary>Formats a number the way the CSV reader expects, regardless of the machine's locale.</summary>
        public static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
