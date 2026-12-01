using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Model
{
    /// <summary>What happened to one extracted Crystal property.</summary>
    public enum MapStatus
    {
        /// <summary>No mapping rule handled it (a gap in this tool).</summary>
        Unmapped,
        /// <summary>Carried to an RDL property with the same meaning (including RDL defaults that match).</summary>
        Mapped,
        /// <summary>Carried to the closest RDL construct; the note says what differs.</summary>
        Approximated,
        /// <summary>RDL has nothing that can express it; the note says why.</summary>
        NoEquivalent,
        /// <summary>Not report content RDL describes (Crystal engine, designer or printer settings).</summary>
        NotApplicable,
    }

    internal sealed class LedgerEntry
    {
        public string Report;
        public string Element;
        public string Name;
        public string Property;
        public string CrystalValue;
        public MapStatus Status;
        public string RdlTarget;
        public string Note;
    }

    /// <summary>
    /// Every leaf value of the extraction XML, and what the mapper did with it. Values no rule touched stay
    /// <see cref="MapStatus.Unmapped"/>, so the mapping report shows real gaps instead of hiding them.
    /// </summary>
    internal sealed class Ledger
    {
        static readonly HashSet<string> Anchors = new HashSet<string>(StringComparer.Ordinal)
        {
            "ReportItem", "Section", "Area", "Table", "TableLink", "TableJoin", "Parameter", "FormulaField",
            "SQLExpressionField", "RunningTotalField", "SummaryField", "Group", "Sort", "SubreportLink", "CustomFunction",
            "ReportInformation", "ReportOptions", "PrintOptions", "MainReport", "Subreport",
        };

        readonly Dictionary<XElement, LedgerEntry> _entries = new Dictionary<XElement, LedgerEntry>();
        readonly List<LedgerEntry> _ordered = new List<LedgerEntry>();

        public IReadOnlyList<LedgerEntry> Entries => _ordered;

        /// <summary>Registers every leaf value under a MainReport or Subreport element.</summary>
        public void Register(XElement report, string reportName)
        {
            foreach (XElement leaf in report.Descendants().Where(e => !e.HasElements && !string.IsNullOrEmpty(e.Value)))
            {
                if (_entries.ContainsKey(leaf))
                {
                    continue;
                }
                XElement anchor = leaf.Ancestors().FirstOrDefault(a => Anchors.Contains(a.Name.LocalName)) ?? report;
                var entry = new LedgerEntry
                {
                    Report = reportName,
                    Element = anchor.Name.LocalName,
                    Name = (string)anchor.Attribute("name") ?? string.Empty,
                    Property = PropertyPath(anchor, leaf),
                    CrystalValue = leaf.Value,
                    Status = MapStatus.Unmapped,
                };
                _entries[leaf] = entry;
                _ordered.Add(entry);
            }
        }

        /// <summary>Adds an entry for a value that is not a leaf element (attributes of embedded objects).</summary>
        public LedgerEntry Add(string report, string element, string name, string property, string value)
        {
            var entry = new LedgerEntry
            {
                Report = report, Element = element, Name = name, Property = property, CrystalValue = value, Status = MapStatus.Unmapped,
            };
            _ordered.Add(entry);
            return entry;
        }

        /// <summary>Records what happened to <paramref name="leaf"/>. The first decision stands unless <paramref name="overwrite"/>.</summary>
        public void Set(XElement leaf, MapStatus status, string target, string note, bool overwrite = false)
        {
            if (leaf == null || !_entries.TryGetValue(leaf, out LedgerEntry entry))
            {
                return;
            }
            if (entry.Status != MapStatus.Unmapped && !overwrite)
            {
                return;
            }
            entry.Status = status;
            entry.RdlTarget = target;
            entry.Note = note;
        }

        /// <summary>Records the same decision for every leaf under <paramref name="element"/> not decided yet.</summary>
        public void SetAll(XElement element, MapStatus status, string target, string note)
        {
            if (element == null)
            {
                return;
            }
            if (!element.HasElements)
            {
                Set(element, status, target, note);
                return;
            }
            foreach (XElement leaf in element.Descendants().Where(e => !e.HasElements))
            {
                Set(leaf, status, target, note);
            }
        }

        /// <summary>Every value under <paramref name="element"/> recorded as <paramref name="from"/> is recorded again as <paramref name="to"/>.</summary>
        public void Reclassify(XElement element, MapStatus from, MapStatus to, string target, string note)
        {
            foreach (XElement leaf in element?.DescendantsAndSelf().Where(e => !e.HasElements) ?? Enumerable.Empty<XElement>())
            {
                if (_entries.TryGetValue(leaf, out LedgerEntry entry) && entry.Status == from)
                {
                    entry.Status = to;
                    entry.RdlTarget = target;
                    entry.Note = note;
                }
            }
        }

        public bool IsDecided(XElement leaf) => leaf != null && _entries.TryGetValue(leaf, out LedgerEntry e) && e.Status != MapStatus.Unmapped;

        public void WriteCsv(string path, string report = null)
        {
            var csv = new StringBuilder();
            csv.AppendLine("Report,Element,Name,Property,CrystalValue,Status,RdlTarget,Note");
            foreach (LedgerEntry e in _ordered.Where(e => report == null || e.Report == report))
            {
                csv.AppendLine(string.Join(",", new[] { e.Report, e.Element, e.Name, e.Property, e.CrystalValue, e.Status.ToString(), e.RdlTarget, e.Note }.Select(Csv)));
            }
            File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
        }

        public Dictionary<MapStatus, int> Counts(string report = null) =>
            Enum.GetValues(typeof(MapStatus)).Cast<MapStatus>()
                .ToDictionary(s => s, s => _ordered.Count(e => e.Status == s && (report == null || e.Report == report)));

        static string PropertyPath(XElement anchor, XElement leaf)
        {
            var parts = new List<string>();
            for (XElement e = leaf; e != null && e != anchor; e = e.Parent)
            {
                string key = (string)e.Attribute("key");
                if (key != null)
                {
                    parts.Add(key);
                }
                else if (e.Name.LocalName == "Item" || (e.Name.LocalName == "Value" && e.Parent?.Name.LocalName == "List"))
                {
                    parts.Add("[" + e.ElementsBeforeSelf(e.Name).Count() + "]");
                }
                else
                {
                    parts.Add(e.Name.LocalName);
                }
            }
            parts.Reverse();
            return string.Join("/", parts).Replace("/[", "[");
        }

        static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            value = value.Replace("\r\n", "\n");
            return value.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }
}
