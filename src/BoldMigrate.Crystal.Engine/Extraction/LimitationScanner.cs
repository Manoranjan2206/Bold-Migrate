using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Conversion review: flags report content that falls under a known Crystal-to-RDL converter limitation
    /// (features RDL has no direct equivalent for). The content itself is fully extracted; each hit carries the
    /// owning item and all of that item's extracted properties, so the converter or a reviewer has everything
    /// needed to handle it. Rules match on member names and values, because both object models are walked generically.
    /// </summary>
    internal sealed class LimitationScanner
    {
        public static readonly string[] Columns =
        {
            "Area", "Feature", "Report", "Model", "Item", "Location", "Property", "Value", "ItemDetails",
        };

        // Excel's limit for one cell is 32,767 characters.
        const int MaxDetailsLength = 30000;

        // Collection item segments: "[3](Field1)" is named, "[0]" is not.
        static readonly Regex ItemSegment = new Regex(@"\[\d+\](\([^)]*\))?", RegexOptions.Compiled);

        sealed class Observed
        {
            public string Report;
            public string Model;
            public string Location;
            public string Value;
        }

        sealed class Hit
        {
            public string Area;
            public string Feature;
            public string Item;
            public int RowIndex;
        }

        sealed class Row
        {
            public string Location;
            /// <summary>Short type names from the root to the owning object, e.g. "...>BoxObject>ObjectFormat".</summary>
            public string OwnerType;
            public string Property;
            public string Value;
        }

        sealed class Rule
        {
            public Rule(string area, string feature, Func<Row, bool> match)
            {
                Area = area;
                Feature = feature;
                Match = match;
            }

            public string Area { get; }
            public string Feature { get; }
            public Func<Row, bool> Match { get; }
        }

        // A section's own format, not the format of an object inside the section:
        // Engine ...Sections[n](Name).SectionFormat.X, RAS ...Sections[n](Name).Format.X
        static readonly Regex SectionFormat = new Regex(@"\.Sections\[\d+\](\([^)]*\))?\.(SectionFormat|Format)\.[^.]+$", RegexOptions.Compiled);

        static readonly Rule[] Rules =
        {
            new Rule("Report layout and sections", "Keep Together Section",
                r => r.Property == "EnableKeepTogether" && IsTrue(r.Value) && SectionFormat.IsMatch(r.Location)),
            new Rule("Report layout and sections", "Underlay Following Sections",
                r => r.Property == "EnableUnderlaySection" && IsTrue(r.Value) && SectionFormat.IsMatch(r.Location)),

            // RAS connection attribute "Database DLL" (e.g. crdb_odbc.dll); QE_DatabaseDLL in older reports.
            new Rule("Data connections and sources", "Data Source Provider",
                r => (r.Property == "Database DLL" || r.Property == "QE_DatabaseDLL") && r.Value.Length > 0),
            new Rule("Data connections and sources", "Record Selection Formula",
                r => (r.Property == "RecordSelectionFormula" || (r.Property == "FreeEditingText" && Has(r.Location, "RecordFilter"))) &&
                     r.Value.Trim().Length > 0),
            new Rule("Data connections and sources", "XML Datasource",
                r => ((r.Property == "Database DLL" || r.Property == "QE_DatabaseDLL") && Has(r.Value, "xml")) ||
                     ((r.Property == "File Path" || r.Property == "QE_ServerDescription") &&
                      (r.Value.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || r.Value.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase)))),

            new Rule("Report objects", "Text Box Formatting (rotation)",
                r => Has(r.Property, "Rotation") && !IsZero(r.Value) && !Has(r.Value, "Rotate0")),
            new Rule("Report objects", "Border Drop Shadow",
                r => r.Property == "HasDropShadow" && IsTrue(r.Value)),
            new Rule("Report objects", "Box Formatting (rounding)",
                r => (r.Property == "CornerEllipseWidth" || r.Property == "CornerEllipseHeight") && !IsZero(r.Value)),
            new Rule("Report objects", "Box Formatting (close border on page break)",
                r => r.Property == "EnableCloseAtPageBreak" && IsTrue(r.Value) && Has(r.OwnerType, "BoxObject")),
            new Rule("Report objects", "Picture Object",
                r => r.Property == "Kind" && Has(r.Value, "Picture")),
            new Rule("Report objects", "Embedded Picture Data",
                r => Has(r.Value, ObjectDumper.AssetMarker)),
            new Rule("Report objects", "Cross Tab",
                r => r.Property == "Kind" && Has(r.Value, "CrossTab")),
            new Rule("Report objects", "Text Formatting Formula",
                r => Has(r.Location, "ConditionFormulas[") && r.Property == "Text" && r.Value.Trim().Length > 0),
            new Rule("Report objects", "Chart",
                r => r.Property == "Kind" && Has(r.Value, "Chart")),
            new Rule("Report objects", "Chart Type / Variant",
                r => Has(r.OwnerType, "Chart") && (r.Property == "Type" || r.Property == "SubType" || Has(r.Property, "ChartType") || Has(r.Property, "StyleType"))),
            new Rule("Report objects", "Chart Grouping / Top N",
                r => Has(r.OwnerType, "Chart") && (Has(r.Property, "TopN") || Has(r.Location, "ConditionFields"))),
            new Rule("Report objects", "Gauge",
                r => Has(r.Value, "Gauge")),

            new Rule("Sub reports", "Subreport",
                r => r.Property == "Kind" && Has(r.Value, "Subreport")),
            new Rule("Sub reports", "On-demand Subreport",
                r => Has(r.Property, "OnDemand") && IsTrue(r.Value)),
            new Rule("Sub reports", "Subreport Links",
                r => Has(r.Location, "SubreportLinks[")),

            new Rule("Grouping and sorting", "Formula-based Group",
                r => Has(r.Location, "Groups[") && Has(r.Property, "FormulaName") && r.Value.StartsWith("{@", StringComparison.Ordinal)),
            new Rule("Grouping and sorting", "Conditional / Specified-order Group",
                r => Has(r.Location, "Groups[") && (Has(r.Property, "SpecifiedOrder") || Has(r.Value, "SpecifiedOrder"))),

            new Rule("Parameters", "Parameter Default Values",
                r => Has(r.Location, "ParameterFields") && Has(r.Location, "DefaultValues")),
            new Rule("Parameters", "Parameter Range Values",
                r => Has(r.Location, "ParameterFields") && (Has(r.Location, "RangeValue") || (Has(r.Property, "RangeKind") && Has(r.Value, "Range")))),
            new Rule("Parameters", "Dynamic / Multi-dataset Parameter",
                r => Has(r.Location, "ParameterFields") &&
                     (Has(r.Property, "BrowseField") || Has(r.Property, "Dynamic") || Has(r.Property, "LOV")) &&
                     r.Value.Length > 0 && !IsFalse(r.Value)),
        };

        // Every observed value in walk order. The walk is depth-first, so all rows of one item are contiguous.
        readonly List<Observed> _rows = new List<Observed>();
        readonly List<Hit> _hits = new List<Hit>();
        readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);

        public int HitCount => _hits.Count;

        public void Observe(string report, string model, string location, string ownerChain, string property, string value)
        {
            var row = new Row { Location = location, OwnerType = ownerChain ?? "", Property = property ?? "", Value = value ?? "" };
            _rows.Add(new Observed { Report = report, Model = model, Location = location, Value = row.Value });

            foreach (Rule rule in Rules)
            {
                if (!rule.Match(row))
                {
                    continue;
                }

                // One hit per feature and owning item, not one per property of that item.
                string item = ItemOf(location);
                string key = string.Join("|", rule.Feature, report, model, item);
                if (_seen.Add(key))
                {
                    _hits.Add(new Hit { Area = rule.Area, Feature = rule.Feature, Item = item, RowIndex = _rows.Count - 1 });
                }
            }
        }

        public void Write(CsvWriter csv)
        {
            foreach (Hit hit in _hits)
            {
                Observed row = _rows[hit.RowIndex];
                string property = row.Location.Substring(row.Location.LastIndexOfAny(new[] { '.', ']' }) + 1);
                csv.WriteRow(hit.Area, hit.Feature, row.Report, row.Model, hit.Item, row.Location, property, row.Value, DetailsOf(hit));
            }
        }

        /// <summary>Hit count per feature, including features the report does not use.</summary>
        public IEnumerable<KeyValuePair<string, int>> Summary() =>
            Rules.Select(r => new KeyValuePair<string, int>(r.Feature, _hits.Count(h => h.Feature == r.Feature)));

        /// <summary>
        /// The item a value belongs to: the deepest named collection item in its location (a section, report
        /// object, table, parameter or formula field), else the deepest unnamed one (a group, a sort), else itself.
        /// </summary>
        static string ItemOf(string location)
        {
            Match named = null, last = null;
            foreach (Match match in ItemSegment.Matches(location))
            {
                last = match;
                if (match.Groups[1].Success)
                {
                    named = match;
                }
            }
            Match item = named ?? last;
            return item == null ? location : location.Substring(0, item.Index + item.Length);
        }

        /// <summary>
        /// The item's own extracted values, as "relative.path=value" pairs. Named child items (the objects in a
        /// section, the fields of a table) are left out: each has its own rows in properties.csv and items.csv.
        /// </summary>
        string DetailsOf(Hit hit)
        {
            Observed origin = _rows[hit.RowIndex];
            bool InItem(Observed r) =>
                r.Report == origin.Report && r.Model == origin.Model &&
                (r.Location == hit.Item || r.Location.StartsWith(hit.Item + ".", StringComparison.Ordinal) ||
                 r.Location.StartsWith(hit.Item + "[", StringComparison.Ordinal));

            int first = hit.RowIndex;
            while (first > 0 && InItem(_rows[first - 1]))
            {
                first--;
            }

            var details = new System.Text.StringBuilder();
            for (int i = first; i < _rows.Count && InItem(_rows[i]); i++)
            {
                Observed r = _rows[i];
                if (r.Value.Length == 0)
                {
                    continue;
                }
                string relative = r.Location.Length > hit.Item.Length ? r.Location.Substring(hit.Item.Length).TrimStart('.') : r.Location;
                if (ItemSegment.Matches(relative).Cast<Match>().Any(m => m.Groups[1].Success))
                {
                    continue;
                }
                string pair = (details.Length > 0 ? "; " : "") + relative + "=" + r.Value.Replace("\r", " ").Replace("\n", " ");
                if (details.Length + pair.Length > MaxDetailsLength)
                {
                    details.Append($"; … truncated: filter properties.csv on Location starting with {hit.Item}");
                    break;
                }
                details.Append(pair);
            }
            return details.ToString();
        }

        static bool Has(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        static bool IsTrue(string value) => string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);

        static bool IsFalse(string value) => string.Equals(value, "False", StringComparison.OrdinalIgnoreCase);

        static bool IsZero(string value) =>
            value.Length == 0 || (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number == 0);
    }
}
