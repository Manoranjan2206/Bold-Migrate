using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    internal sealed class ExtractorOptions
    {
        public string OutputDirectory { get; set; }
        public int MaxDepth { get; set; } = 16;
        public int MaxItems { get; set; } = 10000;
        public bool IncludeEngine { get; set; } = true;
        public bool IncludeReportAppServer { get; set; } = true;
    }

    /// <summary>
    /// Extracts one .rpt into &lt;name&gt;.report.json (full property tree) plus flat tables:
    /// items, properties, expressions, fields and connections.
    /// </summary>
    internal sealed class ReportExtractor
    {
        const string MainReport = "(main)";

        // RAS (ReportClientDocument) roots. Paths that a runtime release lacks are recorded as errors.
        // Design information the RAS model returns from methods rather than properties is listed as "Path.Method()".
        static readonly string[] ReportAppServerRoots =
        {
            "DataDefController.Database",
            "DataDefController.DataDefinition",
            "DataDefController.RecordFilterController.GetFormulaText()",
            "DataDefController.GroupFilterController.GetFormulaText()",
            "DataDefController.SavedDataFilterController.GetFormulaText()",
            "ReportDefController.ReportDefinition",
            "CustomFunctionController.GetCustomFunctions()",
            "PrintOutputController.GetPrintOptions()",
            "PrintOutputController.GetSavedXMLExportFormats()",
            "SummaryInfo",
            "ReportOptions",
            "HistoryInfos",
            "DisplayName",
            "MajorVersion",
            "MinorVersion",
            "LocaleID",
            "ProductLocaleID",
            "PreferredViewingLocaleID",
        };

        static readonly string[] SubreportRoots =
        {
            "DataDefController.Database",
            "DataDefController.DataDefinition",
            "DataDefController.RecordFilterController.GetFormulaText()",
            "DataDefController.GroupFilterController.GetFormulaText()",
            "ReportDefController.ReportDefinition",
        };

        static readonly string[] ExpressionColumns = { "Report", "Model", "Location", "OwnerType", "Property", "Expression" };

        readonly CrystalRuntime _runtime;
        readonly ExtractorOptions _options;

        public ReportExtractor(CrystalRuntime runtime, ExtractorOptions options)
        {
            _runtime = runtime;
            _options = options;
        }

        /// <summary>CrystalDecisions properties read in any report of this run, for the API coverage table.</summary>
        public HashSet<string> ReachedProperties { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>CrystalDecisions properties deliberately not walked in place, with the reason.</summary>
        public Dictionary<string, string> OmittedProperties { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <param name="rptPath">The .rpt file to extract.</param>
        /// <param name="runtimeError">Why the Crystal runtime could not be loaded, or null when it was.</param>
        /// <param name="relativeDirectory">
        /// The report's folder relative to the input folder, mirrored under the output folder so reports with the
        /// same file name in different folders do not overwrite each other.
        /// </param>
        public void Extract(string rptPath, string runtimeError, string relativeDirectory = "")
        {
            // A report open in Crystal Reports' designer is locked against ordinary reads (the designer keeps it open
            // for writing); it is then read from a copy taken with shared access. Names come from the original.
            string copy = SharedCopy(rptPath);
            try
            {
                Extract(rptPath, copy ?? rptPath, runtimeError, relativeDirectory);
            }
            finally
            {
                if (copy != null)
                {
                    try
                    {
                        File.Delete(copy);
                    }
                    catch (IOException)
                    {
                        // The runtime may still hold its temporary copy open; the temp folder is cleaned later.
                    }
                }
            }
        }

        /// <summary>A shared-access copy of the report when it cannot be opened for an ordinary read; otherwise null.</summary>
        static string SharedCopy(string rptPath)
        {
            try
            {
                using (new FileStream(rptPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return null;
                }
            }
            catch (IOException)
            {
                string folder = Path.Combine(Path.GetTempPath(), "CrystalReportExtractor", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, Path.GetFileName(rptPath));
                using (var input = new FileStream(rptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream output = File.Create(copy))
                {
                    input.CopyTo(output);
                }
                return copy;
            }
        }

        void Extract(string rptPath, string source, string runtimeError, string relativeDirectory)
        {
            string outputDirectory = Path.Combine(_options.OutputDirectory, relativeDirectory);
            Directory.CreateDirectory(outputDirectory);
            string baseName = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(rptPath));
            var errors = new List<string>();
            var counts = new List<string>();

            using (var stream = File.Create(baseName + ".report.json"))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }))
            {
                writer.WriteStartObject();
                WriteFileInfo(writer, rptPath, source);

                var limitations = new LimitationScanner();
                writer.WritePropertyName("container");
                CompoundFileInspector.Write(writer, source, baseName + ".assets", limitations);

                object document = _runtime == null ? null : Load(source, errors);
                if (_runtime == null)
                {
                    errors.Add(runtimeError);
                }
                else
                {
                    writer.WritePropertyName("runtime");
                    writer.WriteStartObject();
                    writer.WriteString("version", _runtime.Version.ToString());
                    writer.WriteString("location", _runtime.Location);
                    writer.WriteEndObject();
                }

                if (document != null)
                {
                    try
                    {
                        ExtractLoaded(document, baseName, writer, limitations, errors, counts);
                    }
                    finally
                    {
                        Close(document);
                    }
                }

                WriteConversionReview(writer, limitations, baseName + ".conversion-review.csv");
                counts.Add($"conversion review items: {limitations.HitCount}");

                writer.WritePropertyName("errors");
                writer.WriteStartArray();
                foreach (string error in errors)
                {
                    writer.WriteStringValue(error);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            // Cross-tab definitions are not exposed by the object models; recover them when the report has cross tabs.
            if (_runtime != null && File.ReadAllText(baseName + ".report.json").Contains("crReportObjectKindCrosstab"))
            {
                string recovered = CrossTabRecovery.Run(source, baseName, errors);
                if (recovered != null)
                {
                    counts.Add("cross tabs recovered: " + System.Xml.Linq.XDocument.Load(recovered).Root.Elements("CrossTab").Count());
                }
            }

            // Chart templates (series colours) are stored encrypted and not exposed; recover them when the report has charts.
            if (_runtime != null && File.ReadAllText(baseName + ".report.json").Contains("crReportObjectKindChart"))
            {
                string recovered = ChartTemplateRecovery.Run(source, baseName, XmlExport.SubreportNames(baseName), errors);
                if (recovered != null)
                {
                    counts.Add("chart templates recovered: " + System.Xml.Linq.XDocument.Load(recovered).Root.Elements("ChartTemplate").Count());
                }
            }

            try
            {
                XmlExport.Write(baseName, rptPath);
            }
            catch (Exception ex)
            {
                errors.Add("XML export: " + ObjectDumper.Describe(ex));
            }

            // RAS gives the wrong text for group name formulas; the print engine's is written into the XML export.
            if (_runtime != null && File.Exists(baseName + ".report.xml") && File.ReadAllText(baseName + ".report.xml").Contains("\"crGroupName\""))
            {
                int corrected = GroupNameRecovery.Run(source, baseName, XmlExport.SubreportNames(baseName), errors);
                if (corrected > 0)
                {
                    counts.Add("group name formulas recovered: " + corrected);
                }
            }

            // Map definitions are exposed by the print engine only; they are written into the map items of the XML export.
            if (_runtime != null && File.Exists(baseName + ".report.xml") && File.ReadAllText(baseName + ".report.xml").Contains("crReportObjectKindMap"))
            {
                int maps = MapRecovery.Run(source, baseName, errors);
                if (maps > 0)
                {
                    counts.Add("maps recovered: " + maps);
                }
            }

            Console.WriteLine("  " + string.Join(", ", counts.Concat(new[] { $"extraction errors: {errors.Count}" })));
            foreach (string error in errors)
            {
                Console.WriteLine("  ! " + error);
            }
        }

        void ExtractLoaded(object document, string baseName, Utf8JsonWriter writer, LimitationScanner limitations,
                           List<string> errors, List<string> counts)
        {
            List<KeyValuePair<string, object>> engineSubreports = EngineSubreports(document, errors);
            object client = null;
            List<KeyValuePair<string, object>> rasSubreports = new List<KeyValuePair<string, object>>();
            if (_options.IncludeReportAppServer)
            {
                client = ReportClientDocument(document, errors);
                if (client != null)
                {
                    rasSubreports = ReportAppServerSubreports(client, errors);
                }
            }

            ObjectDumper dumper;
            using (var properties = new CsvWriter(baseName + ".properties.csv", "Report", "Model", "Location", "Property", "Value"))
            {
                dumper = new ObjectDumper(writer, properties, limitations, baseName + ".assets", ReachedProperties,
                                          _options.MaxDepth, _options.MaxItems);

                if (_options.IncludeEngine)
                {
                    dumper.Model = "Engine";
                    writer.WritePropertyName("engine");
                    writer.WriteStartObject();
                    WriteReport(writer, dumper, MainReport, () => dumper.Write("ReportDocument", document));
                    foreach (KeyValuePair<string, object> subreport in engineSubreports)
                    {
                        WriteReport(writer, dumper, subreport.Key, () => dumper.Write("ReportDocument", subreport.Value));
                    }
                    writer.WriteEndObject();
                }

                if (client != null)
                {
                    dumper.Model = "RAS";
                    writer.WritePropertyName("reportAppServer");
                    writer.WriteStartObject();
                    WriteReport(writer, dumper, MainReport, () => WriteRoots(writer, dumper, client, ReportAppServerRoots, errors));
                    foreach (KeyValuePair<string, object> subreport in rasSubreports)
                    {
                        string name = subreport.Key;
                        WriteReport(writer, dumper, name, () => WriteRoots(writer, dumper, subreport.Value, SubreportRoots, errors,
                            ("SubreportController.GetSubreportLinks()", () => Reflect.Invoke(Reflect.Get(client, "SubreportController"), "GetSubreportLinks", name))));
                    }
                    writer.WriteEndObject();

                    // Last, because it sets placeholder parameter values on the loaded report.
                    WriteGeneratedSql(writer, document, client, rasSubreports);
                }

                foreach (KeyValuePair<string, string> omitted in dumper.OmittedProperties)
                {
                    OmittedProperties[omitted.Key] = omitted.Value;
                }
                counts.Add($"objects: {dumper.ObjectCount}");
                counts.Add($"properties: {properties.Rows}");
                counts.Add($"property errors: {dumper.ErrorCount}");
                counts.Add($"not supported by API: {dumper.NotSupportedCount}");
                counts.Add($"embedded files: {dumper.AssetCount}");
            }

            WriteExpressions(writer, dumper.Expressions, baseName + ".expressions.csv");
            counts.Add($"expressions: {dumper.Expressions.Count}");

            var engineReports = new List<KeyValuePair<string, object>> { new KeyValuePair<string, object>(MainReport, document) };
            engineReports.AddRange(engineSubreports);

            using (var items = new CsvWriter(baseName + ".items.csv", ReportItemsTable.Columns))
            using (var fields = new CsvWriter(baseName + ".fields.csv", DataModelTables.FieldColumns))
            using (var connections = new CsvWriter(baseName + ".connections.csv", DataModelTables.ConnectionColumns))
            {
                foreach (KeyValuePair<string, object> report in engineReports)
                {
                    ReportItemsTable.Write(items, report.Value, report.Key, errors);
                    DataModelTables.WriteFields(fields, report.Value, report.Key, errors);
                    DataModelTables.WriteEngineConnections(connections, report.Value, report.Key, errors);
                }
                if (client != null)
                {
                    DataModelTables.WriteReportAppServerConnections(connections, client, MainReport, errors);
                    foreach (KeyValuePair<string, object> subreport in rasSubreports)
                    {
                        DataModelTables.WriteReportAppServerConnections(connections, subreport.Value, subreport.Key, errors);
                    }
                }
                counts.Add($"report items: {items.Rows}");
                counts.Add($"fields: {fields.Rows}");
                counts.Add($"connections: {connections.Rows}");
            }
        }

        void WriteReport(Utf8JsonWriter writer, ObjectDumper dumper, string report, Action write)
        {
            dumper.Report = report;
            writer.WritePropertyName(report);
            write();
        }

        static void WriteRoots(Utf8JsonWriter writer, ObjectDumper dumper, object client, string[] roots, List<string> errors,
                               params (string Name, Func<object> Read)[] computed)
        {
            writer.WriteStartObject();
            IEnumerable<(string Name, Func<object> Read)> all =
                roots.Select(root => (root, (Func<object>)(() => Reflect.GetPath(client, root)))).Concat(computed);
            foreach ((string name, Func<object> read) in all)
            {
                object value;
                try
                {
                    value = read();
                }
                catch (Exception ex)
                {
                    errors.Add($"{dumper.Report}: RAS {name}: {ObjectDumper.Describe(ex)}");
                    continue;
                }
                writer.WritePropertyName(name);
                dumper.Write(name, value);
            }
            writer.WriteEndObject();
        }

        /// <summary>
        /// The SQL Crystal generates for each report's data. Crystal builds it only once every parameter has a
        /// value, so each parameter without one gets a placeholder (its first default value, else a neutral value
        /// of its type); the placeholders used are written next to the SQL. This runs after all design data is
        /// written, so the placeholders never appear in the extracted parameter values.
        /// </summary>
        static void WriteGeneratedSql(Utf8JsonWriter writer, object document, object client, List<KeyValuePair<string, object>> rasSubreports)
        {
            writer.WritePropertyName("generatedSql");
            writer.WriteStartObject();

            writer.WritePropertyName("parameterPlaceholders");
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> placeholder in SetParameterPlaceholders(document))
            {
                writer.WriteString(placeholder.Key, placeholder.Value);
            }
            writer.WriteEndObject();

            writer.WriteString(MainReport, SqlStatement(client));
            foreach (KeyValuePair<string, object> subreport in rasSubreports)
            {
                writer.WriteString(subreport.Key, SqlStatement(subreport.Value));
            }
            writer.WriteEndObject();
        }

        static List<KeyValuePair<string, string>> SetParameterPlaceholders(object document)
        {
            var used = new List<KeyValuePair<string, string>>();
            foreach (object parameter in Reflect.Items(SafeGet(document, "DataDefinition.ParameterFields")))
            {
                string name = Scalars.Format(SafeGet(parameter, "ParameterFieldName"));
                string subreport = Scalars.Format(SafeGet(parameter, "ReportName"));
                string label = subreport.Length > 0 ? subreport + ": " + name : name;
                // Linked subreport parameters (Pm-<field>) are filled from the main report through the subreport links.
                if (subreport.Length > 0 && name.StartsWith("Pm-", StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    object current = Reflect.Items(SafeGet(parameter, "CurrentValues")).FirstOrDefault();
                    if (current != null)
                    {
                        continue;
                    }
                    object value = Reflect.Items(SafeGet(parameter, "DefaultValues")).Select(v => SafeGet(v, "Value")).FirstOrDefault(v => v != null)
                                   ?? NeutralValue(Scalars.Format(SafeGet(parameter, "ValueType")));
                    if (subreport.Length > 0)
                    {
                        Reflect.Invoke(document, "SetParameterValue", name, value, subreport);
                    }
                    else
                    {
                        Reflect.Invoke(document, "SetParameterValue", name, value);
                    }
                    used.Add(new KeyValuePair<string, string>(label, Scalars.Format(value)));
                }
                catch (Exception ex)
                {
                    used.Add(new KeyValuePair<string, string>(label, "$notSet: " + ObjectDumper.Describe(ex)));
                }
            }
            return used;
        }

        static object NeutralValue(string valueType)
        {
            switch (valueType)
            {
                case "NumberField":
                case "CurrencyField":
                case "Int8sField":
                case "Int8uField":
                case "Int16sField":
                case "Int16uField":
                case "Int32sField":
                case "Int32uField":
                    return 0;
                case "BooleanField":
                    return false;
                case "DateField":
                case "DateTimeField":
                    return DateTime.Today;
                case "TimeField":
                    return DateTime.Today.AddHours(12);
                default:
                    return "";
            }
        }

        static object SafeGet(object target, string path)
        {
            try
            {
                return target == null ? null : Reflect.GetPath(target, path);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>RowsetController.GetSQLStatement on the root group path, or the reason it is unavailable.</summary>
        static string SqlStatement(object client)
        {
            // Crystal builds the SQL by connecting to the report's database, waiting out the connection's timeout on each
            // table when the database is not there (a minute or more): it is not asked when the database does not answer.
            string missing = DatabaseProbe.NoneAnswers(DataModelTables.ReportAppServerSqlServers(client));
            if (missing != null)
            {
                return "$unavailable: the report's database server (" + missing + ") did not answer within " + DatabaseProbe.Seconds +
                       " s; Crystal connects to it to build the SQL, which is generated when that server is available on this machine";
            }
            try
            {
                object controller = Reflect.Get(client, "RowsetController");
                Type groupPathType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("CrystalDecisions.ReportAppServer.DataDefModel.GroupPathClass", false))
                    .FirstOrDefault(t => t != null);
                object rootGroupPath = Activator.CreateInstance(groupPathType);
                var args = new object[] { rootGroupPath, null };
                return Scalars.Format(Reflect.Invoke(controller, "GetSQLStatement", args) ?? args[1]);
            }
            catch (Exception ex)
            {
                string reason = ObjectDumper.Describe(ex);
                if (reason.IndexOf("connection", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    reason += " (Crystal connects to the report's data source to build the SQL; it is generated when " +
                              "that data source, e.g. the ODBC DSN in connections.csv, is available on this machine)";
                }
                return "$unavailable: " + reason;
            }
        }

        static void WriteExpressions(Utf8JsonWriter writer, List<ExpressionRecord> expressions, string csvPath)
        {
            writer.WritePropertyName("expressions");
            writer.WriteStartArray();
            using (var csv = new CsvWriter(csvPath, ExpressionColumns))
            {
                foreach (ExpressionRecord expression in expressions)
                {
                    writer.WriteStartObject();
                    writer.WriteString("report", expression.Report);
                    writer.WriteString("model", expression.Model);
                    writer.WriteString("location", expression.Location);
                    writer.WriteString("ownerType", expression.OwnerType);
                    writer.WriteString("property", expression.Property);
                    writer.WriteString("expression", expression.Text);
                    writer.WriteEndObject();
                    csv.WriteRow(expression.Report, expression.Model, expression.Location, expression.OwnerType, expression.Property, expression.Text);
                }
            }
            writer.WriteEndArray();
        }

        static void WriteConversionReview(Utf8JsonWriter writer, LimitationScanner limitations, string csvPath)
        {
            using (var csv = new CsvWriter(csvPath, LimitationScanner.Columns))
            {
                limitations.Write(csv);
            }

            writer.WritePropertyName("conversionReview");
            writer.WriteStartObject();
            foreach (KeyValuePair<string, int> feature in limitations.Summary())
            {
                writer.WriteNumber(feature.Key, feature.Value);
            }
            writer.WriteEndObject();
        }

        object Load(string rptPath, List<string> errors)
        {
            object document = null;
            try
            {
                document = _runtime.CreateReportDocument();
                Reflect.Invoke(document, "Load", Path.GetFullPath(rptPath));
                return document;
            }
            catch (Exception ex)
            {
                errors.Add("Load: " + ObjectDumper.Describe(ex));
                Close(document);
                return null;
            }
        }

        static List<KeyValuePair<string, object>> EngineSubreports(object document, List<string> errors)
        {
            var result = new List<KeyValuePair<string, object>>();
            try
            {
                foreach (object subreport in Reflect.Items(Reflect.Get(document, "Subreports")))
                {
                    result.Add(new KeyValuePair<string, object>(Scalars.Format(Reflect.Get(subreport, "Name")), subreport));
                }
            }
            catch (Exception ex)
            {
                errors.Add("Engine Subreports: " + ObjectDumper.Describe(ex));
            }
            return result;
        }

        static object ReportClientDocument(object document, List<string> errors)
        {
            try
            {
                return Reflect.Get(document, "ReportClientDocument");
            }
            catch (Exception ex)
            {
                errors.Add("ReportClientDocument: " + ObjectDumper.Describe(ex));
                return null;
            }
        }

        static List<KeyValuePair<string, object>> ReportAppServerSubreports(object client, List<string> errors)
        {
            var result = new List<KeyValuePair<string, object>>();
            try
            {
                object controller = Reflect.Get(client, "SubreportController");
                foreach (object name in Reflect.Items(Reflect.Invoke(controller, "GetSubreportNames")))
                {
                    string subreportName = Convert.ToString(name, CultureInfo.InvariantCulture);
                    try
                    {
                        result.Add(new KeyValuePair<string, object>(subreportName, Reflect.Invoke(controller, "GetSubreport", subreportName)));
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"RAS subreport {subreportName}: {ObjectDumper.Describe(ex)}");
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add("RAS SubreportController: " + ObjectDumper.Describe(ex));
            }
            return result;
        }

        static void WriteFileInfo(Utf8JsonWriter writer, string path, string source)
        {
            var info = new FileInfo(path);
            writer.WritePropertyName("file");
            writer.WriteStartObject();
            writer.WriteString("path", info.FullName);
            writer.WriteNumber("size", info.Length);
            writer.WriteString("lastWriteTimeUtc", info.LastWriteTimeUtc.ToString("o"));
            writer.WriteString("sha256", CompoundFileInspector.Sha256(File.ReadAllBytes(source)));
            writer.WriteEndObject();
        }

        static void Close(object document)
        {
            if (document == null)
            {
                return;
            }
            try
            {
                Reflect.Invoke(document, "Close");
                (document as IDisposable)?.Dispose();
            }
            catch
            {
                // Closing is best effort; the process exits after extraction anyway.
            }
        }
    }
}
