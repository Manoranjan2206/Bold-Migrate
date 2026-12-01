using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS.Compare
{
    /// <summary>The converter's mapping ledger (&lt;name&gt;.mapping.csv): every extracted property with its RDL target and status.</summary>
    internal sealed class Ledger
    {
        internal sealed class Row
        {
            public string Report, Element, Name, Property, Value, Status, Target, Note;
        }

        public List<Row> Rows { get; } = new List<Row>();

        public static Ledger Load(string csv)
        {
            var ledger = new Ledger();
            if (!File.Exists(csv))
            {
                return ledger;
            }
            List<List<string>> records = Csv.Parse(File.ReadAllText(csv, Encoding.UTF8));
            foreach (List<string> r in records.Skip(1).Where(r => r.Count >= 6))
            {
                ledger.Rows.Add(new Row
                {
                    Report = r[0], Element = r[1], Name = r[2], Property = r[3], Value = r[4], Status = r[5],
                    Target = r.Count > 6 ? r[6] : null, Note = r.Count > 7 ? r[7] : null,
                });
            }
            return ledger;
        }

        /// <summary>The note of an approximated property of a main-report object, or null.</summary>
        public string Approximation(string item, params string[] properties)
        {
            Row row = Rows.FirstOrDefault(r => r.Report == "(main)" && r.Element == "ReportItem" && string.Equals(r.Name, item, StringComparison.OrdinalIgnoreCase) &&
                                              r.Status == "Approximated" && properties.Any(p => r.Property.StartsWith(p, StringComparison.Ordinal)));
            return row == null ? null : row.Property + ": " + row.Note;
        }

        public int Count(string status) => Rows.Count(r => r.Status == status);
    }

    internal static class Csv
    {
        /// <summary>RFC 4180 records: quoted fields may hold commas, quotes ("") and line breaks.</summary>
        public static List<List<string>> Parse(string text)
        {
            var records = new List<List<string>>();
            var record = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            quoted = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c == ',')
                {
                    record.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    record.Add(field.ToString());
                    field.Clear();
                    records.Add(record);
                    record = new List<string>();
                }
                else if (c != '﻿')
                {
                    field.Append(c);
                }
            }
            if (field.Length > 0 || record.Count > 0)
            {
                record.Add(field.ToString());
                records.Add(record);
            }
            return records;
        }

        public static string Field(string value)
        {
            value = value ?? string.Empty;
            return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }
}
