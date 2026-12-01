using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Writes &lt;name&gt;.report.xml: only the content stored in the .rpt, per report and subreport: report information,
    /// options, print options, report items (Area &gt; Section &gt; ReportItem), data connections, parameters, formulas,
    /// selection formulas, groups, sorts, subreport links and embedded objects.
    ///
    /// It is built from report.json, using the RAS model (the richer of the two) plus the Engine-only SQL expression
    /// fields. Left out: extractor information, Crystal API type names, internal bookkeeping (ClassName, property-bag
    /// Count/PropertyIDs, connection handles), per-locale copies of names, and values that are null or empty.
    /// Every remaining node is &lt;Value key="..."&gt;value&lt;/Value&gt;, &lt;Object key="..."&gt; or &lt;List key="..."&gt;.
    /// </summary>
    internal static class XmlExport
    {
        const string MainReport = "(main)";

        static readonly XmlWriterSettings Settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        // Internal bookkeeping, not report content.
        static readonly HashSet<string> SkippedKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "ClassName", "DBConnHandler", "PropertyIDs", "ReportPartBookmark",
        };

        // Recovered cross-tab definitions (CrossTabRecovery), by "report|object name".
        static Dictionary<string, System.Xml.Linq.XElement> _crossTabs = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.OrdinalIgnoreCase);

        // Recovered chart templates (ChartTemplateRecovery), by "report|section code|chart index in the section".
        static Dictionary<string, System.Xml.Linq.XElement> _charts = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The subreport names of an extracted report (from its JSON), for the chart template recovery.</summary>
        public static List<string> SubreportNames(string baseName)
        {
            using (JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(baseName + ".report.json"), new JsonDocumentOptions { MaxDepth = 1024 }))
            {
                TryGet(json.RootElement, out JsonElement ras, "reportAppServer");
                TryGet(json.RootElement, out JsonElement engine, "engine");
                return ReportNames(ras, engine).Where(n => n != MainReport).ToList();
            }
        }

        public static void Write(string baseName, string rptPath)
        {
            _crossTabs = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(baseName + ".crosstabs.xml"))
            {
                foreach (System.Xml.Linq.XElement ct in System.Xml.Linq.XDocument.Load(baseName + ".crosstabs.xml").Root.Elements("CrossTab"))
                {
                    _crossTabs[(string)ct.Attribute("report") + "|" + (string)ct.Attribute("name")] = ct;
                }
            }
            _charts = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(baseName + ".charts.xml"))
            {
                foreach (System.Xml.Linq.XElement chart in System.Xml.Linq.XDocument.Load(baseName + ".charts.xml").Root.Elements("ChartTemplate"))
                {
                    _charts[(string)chart.Attribute("report") + "|" + (string)chart.Attribute("section") + "|" + (string)chart.Attribute("index")] = chart;
                }
            }
            using (JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(baseName + ".report.json"), new JsonDocumentOptions { MaxDepth = 1024 }))
            using (XmlWriter w = XmlWriter.Create(baseName + ".report.xml", Settings))
            {
                JsonElement root = json.RootElement;
                w.WriteStartDocument();
                w.WriteStartElement("CrystalReport");
                w.WriteAttributeString("file", Path.GetFileName(rptPath));

                TryGet(root, out JsonElement ras, "reportAppServer");
                TryGet(root, out JsonElement engine, "engine");
                foreach (string report in ReportNames(ras, engine))
                {
                    TryGet(ras, out JsonElement rasReport, report);
                    TryGet(engine, out JsonElement engineReport, report);
                    WriteReport(w, report, rasReport, engineReport);
                }

                WriteEmbeddedObjects(w, root);

                w.WriteEndElement();
                w.WriteEndDocument();
            }
        }

        static IEnumerable<string> ReportNames(JsonElement ras, JsonElement engine)
        {
            var names = new List<string>();
            foreach (JsonElement model in new[] { ras, engine })
            {
                if (model.ValueKind == JsonValueKind.Object)
                {
                    names.AddRange(model.EnumerateObject().Select(p => p.Name).Where(n => !names.Contains(n)));
                }
            }
            return names;
        }

        static void WriteReport(XmlWriter w, string report, JsonElement ras, JsonElement engine)
        {
            bool isMain = report == MainReport;
            w.WriteStartElement(isMain ? "MainReport" : "Subreport");
            if (!isMain)
            {
                w.WriteAttributeString("name", report);
            }

            if (isMain)
            {
                w.WriteStartElement("ReportInformation");
                WriteContent(w, ras, "SummaryInfo");
                if (TryGet(ras, out JsonElement definition, "ReportDefController.ReportDefinition") && definition.ValueKind == JsonValueKind.Object)
                {
                    WriteProperties(w, definition, "Areas");
                }
                foreach (string key in new[] { "MajorVersion", "MinorVersion", "LocaleID" })
                {
                    if (TryGet(ras, out JsonElement value, key))
                    {
                        WriteNode(w, null, key, value);
                    }
                }
                w.WriteEndElement();
                WriteSection(w, "ReportOptions", ras, "ReportOptions");
                WriteSection(w, "PrintOptions", ras, "PrintOutputController.GetPrintOptions()");
            }

            WriteReportItems(w, ras, report);
            WriteList(w, "DataConnections", "Table", ras, "DataDefController.Database", "Tables");
            WriteList(w, "TableLinks", "TableLink", ras, "DataDefController.Database", "TableLinks");
            WriteList(w, "TableJoins", "TableJoin", ras, "DataDefController.Database", "TableJoins");
            WriteList(w, "Parameters", "Parameter", ras, "DataDefController.DataDefinition", "ParameterFields");

            if (HasContent(ras, "DataDefController.DataDefinition", "FormulaFields") ||
                HasContent(engine, "DataDefinition", "SQLExpressionFields") ||
                HasContent(ras, "DataDefController.DataDefinition", "RunningTotalFields") ||
                HasContent(ras, "DataDefController.DataDefinition", "SummaryFields"))
            {
                w.WriteStartElement("Formulas");
                WriteItems(w, "FormulaField", ras, "DataDefController.DataDefinition", "FormulaFields");
                WriteItems(w, "SQLExpressionField", engine, "DataDefinition", "SQLExpressionFields");
                WriteItems(w, "RunningTotalField", ras, "DataDefController.DataDefinition", "RunningTotalFields");
                WriteItems(w, "SummaryField", ras, "DataDefController.DataDefinition", "SummaryFields");
                w.WriteEndElement();
            }
            WriteText(w, "RecordSelectionFormula", ras, "DataDefController.RecordFilterController.GetFormulaText()");
            WriteText(w, "GroupSelectionFormula", ras, "DataDefController.GroupFilterController.GetFormulaText()");
            WriteText(w, "SavedDataSelectionFormula", ras, "DataDefController.SavedDataFilterController.GetFormulaText()");
            WriteList(w, "CustomFunctions", "CustomFunction", ras, "CustomFunctionController.GetCustomFunctions()");
            WriteList(w, "Groups", "Group", ras, "DataDefController.DataDefinition", "Groups");
            WriteList(w, "Sorts", "Sort", ras, "DataDefController.DataDefinition", "Sorts");
            WriteList(w, "SubreportLinks", "SubreportLink", ras, "SubreportController.GetSubreportLinks()");

            w.WriteEndElement();
        }

        static void WriteReportItems(XmlWriter w, JsonElement ras, string report)
        {
            if (!TryGet(ras, out JsonElement areas, "ReportDefController.ReportDefinition", "Areas") || areas.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            w.WriteStartElement("ReportItems");
            var chartsInSection = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (JsonElement area in areas.EnumerateArray())
            {
                w.WriteStartElement("Area");
                NameAndKind(w, area);
                WriteProperties(w, area, "Sections");
                if (TryGet(area, out JsonElement sections, "Sections") && sections.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement section in sections.EnumerateArray())
                    {
                        w.WriteStartElement("Section");
                        NameAndKind(w, section);
                        WriteProperties(w, section, "ReportObjects");
                        if (TryGet(section, out JsonElement objects, "ReportObjects") && objects.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement reportObject in objects.EnumerateArray())
                            {
                                w.WriteStartElement("ReportItem");
                                NameAndKind(w, reportObject);
                                WriteProperties(w, reportObject);
                                if (_crossTabs.TryGetValue(report + "|" + Text(reportObject, "Name"), out System.Xml.Linq.XElement crossTab))
                                {
                                    WriteCrossTab(w, crossTab);
                                }
                                if (Text(reportObject, "Kind") == "crReportObjectKindChart")
                                {
                                    // The print engine numbers a section's charts in the order the section lists them.
                                    string sectionCode = Text(reportObject, "SectionCode") ?? string.Empty;
                                    chartsInSection.TryGetValue(sectionCode, out int index);
                                    chartsInSection[sectionCode] = index + 1;
                                    if (_charts.TryGetValue(report + "|" + sectionCode + "|" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), out System.Xml.Linq.XElement chart))
                                    {
                                        WriteChartTemplate(w, chart);
                                    }
                                }
                                w.WriteEndElement();
                            }
                        }
                        w.WriteEndElement();
                    }
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        /// <summary>
        /// A recovered cross-tab definition: row and column groups (field, sort, subtotal, header size and font) and
        /// summaries (field, operation, format), and the measured row, column and cell kinds (size, label, font).
        /// </summary>
        internal static void WriteCrossTab(XmlWriter w, System.Xml.Linq.XElement crossTab)
        {
            w.WriteStartElement("Object");
            w.WriteAttributeString("key", "CrossTabDefinition");
            // How it prints (grand totals, total labels, summary labels), read from Crystal's own export.
            foreach (System.Xml.Linq.XAttribute a in crossTab.Attributes().Where(a => a.Name.LocalName != "report" && a.Name.LocalName != "name"))
            {
                w.WriteStartElement("Value");
                w.WriteAttributeString("key", char.ToUpperInvariant(a.Name.LocalName[0]) + a.Name.LocalName.Substring(1));
                w.WriteString(Clean(a.Value));
                w.WriteEndElement();
            }
            foreach ((string list, string item) in new[] { ("RowGroups", "RowGroup"), ("ColumnGroups", "ColumnGroup"), ("Summaries", "Summary"), ("Rows", "Row"), ("Columns", "Column"), ("Cells", "Cell") })
            {
                var entries = crossTab.Elements(item).ToList();
                if (entries.Count == 0)
                {
                    continue;
                }
                w.WriteStartElement("List");
                w.WriteAttributeString("key", list);
                foreach (System.Xml.Linq.XElement entry in entries)
                {
                    w.WriteStartElement("Item");
                    foreach (System.Xml.Linq.XAttribute a in entry.Attributes())
                    {
                        w.WriteStartElement("Value");
                        w.WriteAttributeString("key", char.ToUpperInvariant(a.Name.LocalName[0]) + a.Name.LocalName.Substring(1));
                        w.WriteString(Clean(a.Value));
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            foreach (System.Xml.Linq.XElement note in crossTab.Elements("Note"))
            {
                w.WriteStartElement("Value");
                w.WriteAttributeString("key", "RecoveryNote");
                w.WriteString(Clean(note.Value));
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        /// <summary>A recovered chart template: the chart engine's graph type, the series colours in series order and the decoded settings.</summary>
        static void WriteChartTemplate(XmlWriter w, System.Xml.Linq.XElement chart)
        {
            w.WriteStartElement("Object");
            w.WriteAttributeString("key", "ChartTemplate");
            if (chart.Attribute("engineGraphType") != null)
            {
                w.WriteStartElement("Value");
                w.WriteAttributeString("key", "EngineGraphType");
                w.WriteString((string)chart.Attribute("engineGraphType"));
                w.WriteEndElement();
            }
            var colors = chart.Elements("SeriesColor").ToList();
            if (colors.Count > 0)
            {
                w.WriteStartElement("List");
                w.WriteAttributeString("key", "SeriesColors");
                foreach (System.Xml.Linq.XElement color in colors)
                {
                    w.WriteStartElement("Item");
                    w.WriteStartElement("Value");
                    w.WriteAttributeString("key", "Color");
                    w.WriteString(color.Value);
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            foreach (System.Xml.Linq.XElement setting in chart.Elements("Setting"))
            {
                w.WriteStartElement("Value");
                w.WriteAttributeString("key", (string)setting.Attribute("name"));
                w.WriteString(Clean(setting.Value));
                w.WriteEndElement();
            }
            foreach (System.Xml.Linq.XElement note in chart.Elements("Note"))
            {
                w.WriteStartElement("Value");
                w.WriteAttributeString("key", "RecoveryNote");
                w.WriteString(Clean(note.Value));
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        /// <summary>Pictures and other objects embedded in the .rpt, saved next to the XML.</summary>
        static void WriteEmbeddedObjects(XmlWriter w, JsonElement root)
        {
            if (!TryGet(root, out JsonElement entries, "container", "entries") || entries.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            List<JsonElement> embedded = entries.EnumerateArray().Where(e => TryGet(e, out _, "savedAs")).ToList();
            if (embedded.Count == 0)
            {
                return;
            }
            w.WriteStartElement("EmbeddedObjects");
            foreach (JsonElement entry in embedded)
            {
                w.WriteStartElement("EmbeddedObject");
                w.WriteAttributeString("location", Text(entry, "path"));
                w.WriteAttributeString("format", Text(entry, "format"));
                w.WriteAttributeString("size", Text(entry, "size"));
                w.WriteAttributeString("file", Text(entry, "savedAs"));
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        static void WriteSection(XmlWriter w, string element, JsonElement source, params string[] path)
        {
            if (TryGet(source, out JsonElement value, path) && HasContent(value))
            {
                w.WriteStartElement(element);
                WriteContent(w, value);
                w.WriteEndElement();
            }
        }

        /// <summary>The children of an object (its properties), written directly under the current element.</summary>
        static void WriteContent(XmlWriter w, JsonElement source, params string[] path)
        {
            if (TryGet(source, out JsonElement value, path) && value.ValueKind == JsonValueKind.Object)
            {
                WriteProperties(w, value);
            }
        }

        static void WriteList(XmlWriter w, string element, string itemElement, JsonElement source, params string[] path)
        {
            if (!HasContent(source, path))
            {
                return;
            }
            w.WriteStartElement(element);
            WriteItems(w, itemElement, source, path);
            w.WriteEndElement();
        }

        static void WriteItems(XmlWriter w, string itemElement, JsonElement source, params string[] path)
        {
            if (!TryGet(source, out JsonElement list, path) || list.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            foreach (JsonElement item in list.EnumerateArray().Where(HasContent))
            {
                w.WriteStartElement(itemElement);
                if (item.ValueKind == JsonValueKind.Object)
                {
                    Attribute(w, "name", Text(item, "Name"));
                    // Tables: whether it is a table, a stored procedure or a SQL command (RAS class name).
                    string className = Text(item, "ClassName");
                    if (itemElement == "Table" && className != null)
                    {
                        w.WriteStartElement("Value");
                        w.WriteAttributeString("key", "TableType");
                        w.WriteString(className.Replace("CrystalReports.", string.Empty));
                        w.WriteEndElement();
                    }
                    WriteProperties(w, item);
                }
                else
                {
                    w.WriteString(Clean(Scalar(item)));
                }
                w.WriteEndElement();
            }
        }

        static void WriteText(XmlWriter w, string element, JsonElement source, params string[] path)
        {
            if (TryGet(source, out JsonElement value, path) && value.ValueKind == JsonValueKind.String && value.GetString().Trim().Length > 0)
            {
                w.WriteElementString(element, Clean(value.GetString()));
            }
        }

        static void WriteNode(XmlWriter w, string element, string key, JsonElement value)
        {
            if (!HasContent(value))
            {
                return;
            }
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartElement(element ?? "Object");
                    Attribute(w, "key", key);
                    WriteProperties(w, value);
                    w.WriteEndElement();
                    break;

                case JsonValueKind.Array:
                    w.WriteStartElement(element ?? "List");
                    Attribute(w, "key", key);
                    foreach (JsonElement item in value.EnumerateArray().Where(HasContent))
                    {
                        WriteNode(w, item.ValueKind == JsonValueKind.Object ? "Item" : "Value", null, item);
                    }
                    w.WriteEndElement();
                    break;

                default:
                    w.WriteStartElement(element ?? "Value");
                    Attribute(w, "key", key);
                    w.WriteString(Clean(Scalar(value)));
                    w.WriteEndElement();
                    break;
            }
        }

        /// <summary>
        /// The object's properties. A RAS PropertyBag (connection attributes and logon properties) is written as its
        /// key/value entries only.
        /// </summary>
        static void WriteProperties(XmlWriter w, JsonElement value, params string[] excluded)
        {
            if (TryGet(value, out JsonElement entries, "$entries") && entries.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty entry in entries.EnumerateObject())
                {
                    WriteNode(w, null, entry.Name, entry.Value);
                }
                return;
            }
            var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty p in value.EnumerateObject())
            {
                if (IsSkipped(p) || excluded.Contains(p.Name))
                {
                    continue;
                }
                // RAS interop exposes some members twice under names differing only in case (Type / type).
                string raw = p.Value.GetRawText();
                if (written.TryGetValue(p.Name, out string earlier) && earlier == raw)
                {
                    continue;
                }
                written[p.Name] = raw;
                WriteNode(w, null, p.Name, p.Value);
            }
        }

        static bool IsSkipped(JsonProperty p) =>
            p.Name.StartsWith("$", StringComparison.Ordinal) || SkippedKeys.Contains(p.Name) || IsLocaleCopies(p.Value);

        /// <summary>Per-locale copies of a name (LongName[ceLocale...]): the name itself is already written.</summary>
        static bool IsLocaleCopies(JsonElement value) =>
            value.ValueKind == JsonValueKind.Object &&
            value.EnumerateObject().Where(p => p.Name != "$type").Select(p => p.Name).DefaultIfEmpty("").All(n => n.StartsWith("ceLocale", StringComparison.Ordinal)) &&
            value.EnumerateObject().Any(p => p.Name.StartsWith("ceLocale", StringComparison.Ordinal));

        /// <summary>
        /// Whether a value carries report content: not null or empty, not a placeholder ("&lt;redacted&gt;", "$..."
        /// markers), and for objects and lists, at least one such value inside.
        /// </summary>
        static bool HasContent(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return false;
                case JsonValueKind.String:
                    string text = value.GetString();
                    return text.Length > 0 && text != "<redacted>";
                case JsonValueKind.Array:
                    return value.EnumerateArray().Any(HasContent);
                case JsonValueKind.Object:
                    if (TryGet(value, out JsonElement entries, "$entries") && entries.ValueKind == JsonValueKind.Object)
                    {
                        return entries.EnumerateObject().Any(e => HasContent(e.Value));
                    }
                    return value.EnumerateObject().Any(p => !IsSkipped(p) && HasContent(p.Value));
                default:
                    return true;
            }
        }

        static bool HasContent(JsonElement source, params string[] path) =>
            TryGet(source, out JsonElement value, path) && HasContent(value);

        static void NameAndKind(XmlWriter w, JsonElement value)
        {
            Attribute(w, "name", Text(value, "Name"));
            Attribute(w, "kind", Text(value, "Kind"));
        }

        static bool TryGet(JsonElement source, out JsonElement value, params string[] path)
        {
            value = source;
            foreach (string segment in path)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(segment, out value))
                {
                    value = default;
                    return false;
                }
            }
            return value.ValueKind != JsonValueKind.Undefined;
        }

        static string Text(JsonElement source, params string[] path) =>
            TryGet(source, out JsonElement value, path) ? Scalar(value) : null;

        static string Scalar(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String: return value.GetString();
                case JsonValueKind.Null:
                case JsonValueKind.Undefined: return null;
                default: return value.GetRawText();
            }
        }

        static void Attribute(XmlWriter w, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                w.WriteAttributeString(XmlConvert.EncodeLocalName(name), Clean(value));
            }
        }

        /// <summary>Replaces characters XML 1.0 cannot carry (control characters in report text) with U+FFFD.</summary>
        static string Clean(string text)
        {
            if (text == null || text.All(XmlConvert.IsXmlChar))
            {
                return text;
            }
            var clean = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    clean.Append(c).Append(text[++i]);
                }
                else
                {
                    clean.Append(XmlConvert.IsXmlChar(c) ? c : '�');
                }
            }
            return clean.ToString();
        }
    }
}
