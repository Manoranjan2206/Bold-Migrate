using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using CrystalDecisions.CrystalReports.Engine;
using CrystalDecisions.Shared;

namespace BoldReports.Convertor.CrystalReportToSSRS.CrystalPreview
{
    /// <summary>
    /// Exports a Crystal report to PDF with the SAP Crystal Reports runtime (the engine behind Crystal's preview) and
    /// writes what data it used to a JSON file:
    ///   static  the report reads no database
    ///   live    every table's database answered, so the report was refreshed from it
    ///   saved   the database did not answer; the data saved in the .rpt was used
    ///   failed  no preview: the database did not answer and the .rpt holds no saved data, or the export failed
    /// Parameters get the value given with --param (the RDL's default value), or a sample value of their type: the
    /// same values the Bold Reports preview uses.
    /// </summary>
    internal static class Program
    {
        const string Usage = "Usage: CrystalPreview <report.rpt> <out.pdf> [--json <result.json>] [--param <name>=<value>]... [--saved-data <rows.xml>] [--pages <n>]";

        /// <summary>
        /// This program is compiled against the Crystal runtime it was built with (13.0.4000.0, SP40). A machine with another
        /// service pack of the 13.0 runtime has the same assemblies under another version number: when the exact one is not
        /// found, the newest installed CrystalDecisions assembly of that name in the GAC is used instead.
        /// </summary>
        static Assembly ResolveCrystal(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (!name.StartsWith("CrystalDecisions.", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
            string best = null;
            Version bestVersion = null;
            foreach (string root in new[] { @"Microsoft.NET\assembly\GAC_MSIL", @"Microsoft.NET\assembly\GAC_64", @"Microsoft.NET\assembly\GAC_32", @"assembly\GAC_MSIL", @"assembly\GAC_64", @"assembly\GAC_32" })
            {
                string folder = Path.Combine(windir, root, name);
                if (!Directory.Exists(folder))
                {
                    continue;
                }
                foreach (string dir in Directory.GetDirectories(folder))
                {
                    string[] parts = Path.GetFileName(dir).Split(new[] { "__" }, StringSplitOptions.None);
                    string text = parts[0].StartsWith("v4.0_", StringComparison.Ordinal) ? parts[0].Substring(5) : parts[0];
                    string file = Path.Combine(dir, name + ".dll");
                    if (parts.Length > 1 && File.Exists(file) && Version.TryParse(text, out Version version) && (bestVersion == null || version > bestVersion))
                    {
                        best = file;
                        bestVersion = version;
                    }
                }
            }
            return best == null ? null : Assembly.LoadFrom(best);
        }

        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveCrystal;
            if (args.Length < 2)
            {
                Console.Error.WriteLine(Usage);
                return 1;
            }
            // CrystalPreview runs only when its host starts it: the host hands it the Bold Reports license key after
            // probing it. A license is recommended but not required, so the host also sets BOLDMIGRATE_ALLOW_UNLICENSED
            // when it has chosen to run on without one. Run on its own, from a shared program folder, with neither set,
            // it stops and says what is missing.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY"))
                && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLDMIGRATE_ALLOW_UNLICENSED")))
            {
                Console.Error.WriteLine("CrystalPreview is run by its host, which needs a Bold Reports license key (BOLD_LICENSE_KEY) or BOLDMIGRATE_ALLOW_UNLICENSED=1 to render unlicensed.");
                return 3;
            }
            string rpt = Path.GetFullPath(args[0]), pdf = Path.GetFullPath(args[1]);
            string json = null, savedData = null, csv = null;
            int pages = 0;
            var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--json")
                {
                    json = args[++i];
                }
                else if (args[i] == "--pages")
                {
                    pages = int.Parse(args[++i], CultureInfo.InvariantCulture);
                }
                else if (args[i] == "--csv")
                {
                    csv = args[++i];
                }
                else if (args[i] == "--saved-data")
                {
                    savedData = args[++i];
                }
                else if (args[i] == "--param" && args[i + 1].Contains("="))
                {
                    string pair = args[++i];
                    given[pair.Substring(0, pair.IndexOf('='))] = pair.Substring(pair.IndexOf('=') + 1);
                }
            }

            var result = new Dictionary<string, object> { ["report"] = rpt, ["pdf"] = pdf };
            ReportDocument doc = null;
            try
            {
                doc = new ReportDocument();
                doc.Load(rpt, OpenReportMethod.OpenReportByTempCopy);
                List<Table> tables = AllTables(doc).ToList();
                ApplyLogons(tables);
                result["tables"] = tables.Count;
                result["hasSavedData"] = doc.HasSavedData;
                result["connection"] = tables.Select(Describe).FirstOrDefault(c => c.Length > 0) ?? string.Empty;

                string mode;
                if (tables.Count == 0)
                {
                    mode = "static";
                    SetParameters(doc, result, given);
                }
                else if (csv != null)
                {
                    mode = "csv";
                    result["csvTables"] = SetCsvData(doc, csv);
                    SetParameters(doc, result, given);
                }
                // A database that does not answer a quick probe is not tested by Crystal, which waits out the connection's
                // own timeout (often 15 s) before it says so.
                else if ((result["unreachable"] = DatabaseProbe.NoneAnswers(tables.Select(t => DatabaseProbe.SqlServer(Logon(t))))) == null && tables.All(Reachable))
                {
                    mode = "live";
                    doc.Refresh();
                    SetParameters(doc, result, given);
                }
                else if (doc.HasSavedData)
                {
                    mode = "saved";
                    if (savedData != null)
                    {
                        result["savedRows"] = WriteSavedData(doc, savedData);
                    }
                }
                else
                {
                    result["mode"] = "failed";
                    result["error"] = "the database (" + result["connection"] + ") did not answer and the report holds no saved data";
                    Write(json, result);
                    Console.WriteLine("failed: " + result["error"]);
                    return 3;
                }
                result["mode"] = mode;
                Directory.CreateDirectory(Path.GetDirectoryName(pdf));
                if (pages > 0)
                {
                    // Only the first pages: a long report is compared on those, not exported in full.
                    var options = new ExportOptions
                    {
                        ExportFormatType = ExportFormatType.PortableDocFormat, ExportDestinationType = ExportDestinationType.DiskFile,
                        DestinationOptions = new DiskFileDestinationOptions { DiskFileName = pdf },
                        FormatOptions = new PdfFormatOptions { UsePageRange = true, FirstPageNumber = 1, LastPageNumber = pages },
                    };
                    doc.Export(options);
                    result["pages"] = pages;
                }
                else
                {
                    doc.ExportToDisk(ExportFormatType.PortableDocFormat, pdf);
                }
                result["bytes"] = new FileInfo(pdf).Length;
                Write(json, result);
                Console.WriteLine(mode + ": " + pdf);
                return 0;
            }
            catch (Exception ex)
            {
                result["mode"] = "failed";
                result["error"] = Flatten(ex);
                Write(json, result);
                Console.WriteLine("failed: " + result["error"]);
                return 2;
            }
            finally
            {
                try
                {
                    doc?.Close();
                    doc?.Dispose();
                }
                catch
                {
                    // The runtime can fail to clean up its temporary copy; the export is already written.
                }
            }
        }

        /// <summary>
        /// Writes the records saved in the .rpt (every database field of the main report) and the parameter values
        /// saved with them, so the Bold preview can show the same records:
        /// &lt;SavedData&gt;&lt;Parameter name value/&gt;&lt;Column name table type/&gt;&lt;Row&gt;&lt;V i=".."&gt;value&lt;/V&gt;&lt;/Row&gt;&lt;/SavedData&gt;
        /// </summary>
        static int WriteSavedData(ReportDocument doc, string path)
        {
            var client = doc.ReportClientDocument;
            var fields = new CrystalDecisions.ReportAppServer.DataDefModel.Fields();
            var columns = new List<XElement>();
            foreach (CrystalDecisions.ReportAppServer.DataDefModel.Table table in client.DatabaseController.Database.Tables)
            {
                foreach (CrystalDecisions.ReportAppServer.DataDefModel.Field field in table.DataFields)
                {
                    string form = (field.FormulaForm ?? string.Empty).Trim('{', '}');
                    int dot = form.LastIndexOf('.');
                    columns.Add(new XElement("Column", new XAttribute("name", dot < 0 ? form : form.Substring(dot + 1)), new XAttribute("table", dot < 0 ? string.Empty : form.Substring(0, dot)),
                        new XAttribute("type", field.Type.ToString())));
                    fields.Add(field);
                }
            }
            var meta = new CrystalDecisions.ReportAppServer.DataDefModel.RowsetMetaData { DataFields = fields };
            var root = new CrystalDecisions.ReportAppServer.DataDefModel.GroupPath();
            root.FromString(string.Empty);
            var controller = client.RowsetController;
            var rows = new List<XElement>();
            // In a grouped report the rowset of the root reads only the first innermost group's records (MultiGroup.rpt:
            // 1 of 100), so the group tree is walked to its leaves, in Crystal's group order, and each leaf's records read.
            int total = controller.GetTotallerNode(root).RecordCount;
            ReadGroup(controller, meta, root, rows, Math.Min(total, MaxSavedRows));
            var saved = new XElement("SavedData", new XAttribute("total", total));
            foreach (ParameterFieldDefinition definition in doc.DataDefinition.ParameterFields)
            {
                if (definition.ParameterType == ParameterType.ReportParameter && string.IsNullOrEmpty(definition.ReportName) &&
                    definition.CurrentValues.Count > 0 && definition.CurrentValues[0] is ParameterDiscreteValue current)
                {
                    saved.Add(new XElement("Parameter", new XAttribute("name", definition.Name), new XAttribute("value", Convert.ToString(current.Value, CultureInfo.InvariantCulture))));
                }
            }
            saved.Add(columns, rows);
            new XDocument(saved).Save(path);
            return rows.Count;
        }

        const int MaxSavedRows = 20000;

        /// <summary>
        /// Adds the records of a group (its subgroups' in order, or its own rowset at a leaf) to <paramref name="rows"/>,
        /// up to <paramref name="limit"/>: &lt;Row&gt;&lt;V i="field index"&gt;value&lt;/V&gt;&lt;/Row&gt;.
        /// </summary>
        static void ReadGroup(CrystalDecisions.ReportAppServer.Controllers.ISCRRowsetController controller, CrystalDecisions.ReportAppServer.DataDefModel.RowsetMetaData meta,
                              CrystalDecisions.ReportAppServer.DataDefModel.ISCRGroupPath path, List<XElement> rows, int limit)
        {
            var children = controller.GetSubTotallerNodes(path);
            if (children != null && children.Count > 0)
            {
                foreach (CrystalDecisions.ReportAppServer.DataDefModel.TotallerNode child in children)
                {
                    if (rows.Count >= limit)
                    {
                        return;
                    }
                    ReadGroup(controller, meta, child.GroupPath, rows, limit);
                }
                return;
            }
            var rowset = controller.GetRowset(path, meta);
            XNamespace z = "#RowsetSchema";
            int read = 0;
            for (int guard = 0; guard < 1000 && rows.Count < limit; guard++)
            {
                List<XElement> batch;
                using (var sr = new StringReader(rowset.XMLData ?? "<xml/>"))
                using (var xr = System.Xml.XmlReader.Create(sr, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    batch = XDocument.Load(xr).Descendants(z + "row").ToList();
                }
                // XMLData holds the batches fetched so far, or only the last one.
                List<XElement> fresh = batch.Count > read ? batch.Skip(read).ToList() : guard == 0 ? batch : new List<XElement>();
                int before = read;
                read += fresh.Count;
                // C<n> is field n's value; the other attributes are the rowset's own (record number).
                rows.AddRange(fresh.Take(limit - rows.Count).Select(row => new XElement("Row", row.Attributes()
                    .Where(a => a.Name.LocalName.Length > 1 && a.Name.LocalName[0] == 'C' && char.IsDigit(a.Name.LocalName[1]) && int.Parse(a.Name.LocalName.Substring(1), CultureInfo.InvariantCulture) < meta.DataFields.Count)
                    .Select(a => new XElement("V", new XAttribute("i", a.Name.LocalName.Substring(1)), a.Value)))));
                if (read >= rowset.TotalRecordCount || read == before)
                {
                    break;
                }
                controller.FetchRowsetBatchByRowN(path, rowset, read);
            }
        }

        /// <summary>
        /// Every table of the report and of its subreports reads the rows of its CSV file (the Studio's 2-data folder:
        /// _tables.csv names the file of each table alias, _schema.csv the column types).
        /// </summary>
        static int SetCsvData(ReportDocument doc, string folder)
        {
            List<List<string>> schema = Parse(File.ReadAllText(Path.Combine(folder, "_schema.csv"))).Skip(1).Where(r => r.Count >= 3).ToList();
            List<List<string>> map = Parse(File.ReadAllText(Path.Combine(folder, "_tables.csv"))).Skip(1).Where(r => r.Count >= 4).ToList();
            int count = 0;
            void Apply(string report, Tables tables)
            {
                foreach (Table table in tables)
                {
                    List<string> row = map.FirstOrDefault(r => r[0].Equals(report, StringComparison.OrdinalIgnoreCase) && r[1].Equals(table.Name, StringComparison.OrdinalIgnoreCase));
                    if (row == null)
                    {
                        continue;
                    }
                    var columns = schema.Where(s => s[0].Equals(row[3], StringComparison.OrdinalIgnoreCase)).Select(s => (s[1], s[2])).ToList();
                    table.SetDataSource(ReadTable(Path.Combine(folder, row[3] + ".csv"), columns));
                    count++;
                }
            }
            Apply(string.Empty, doc.Database.Tables);
            foreach (ReportDocument sub in doc.Subreports)
            {
                Apply(sub.Name, sub.Database.Tables);
            }
            return count;
        }

        static System.Data.DataTable ReadTable(string file, List<(string name, string sqlType)> columns)
        {
            var table = new System.Data.DataTable(Path.GetFileNameWithoutExtension(file));
            foreach ((string name, string sqlType) in columns)
            {
                table.Columns.Add(name, ClrType(sqlType));
            }
            List<List<string>> rows = Parse(File.ReadAllText(file, System.Text.Encoding.UTF8));
            if (rows.Count == 0)
            {
                return table;
            }
            List<string> header = rows[0];
            int[] index = columns.Select(c => header.FindIndex(h => h.Equals(c.name, StringComparison.OrdinalIgnoreCase))).ToArray();
            foreach (List<string> row in rows.Skip(1).Where(r => r.Count > 1 || (r.Count == 1 && r[0].Length > 0)))
            {
                System.Data.DataRow values = table.NewRow();
                for (int i = 0; i < columns.Count; i++)
                {
                    string text = index[i] >= 0 && index[i] < row.Count ? row[index[i]] : null;
                    values[i] = TypedCsv(text, table.Columns[i].DataType);
                }
                table.Rows.Add(values);
            }
            return table;
        }

        static Type ClrType(string sqlType)
        {
            string t = (sqlType ?? string.Empty).ToLowerInvariant();
            if (t == "int" || t == "smallint" || t == "tinyint") return typeof(int);
            if (t == "bigint") return typeof(long);
            if (t.StartsWith("decimal", StringComparison.Ordinal) || t == "money") return typeof(decimal);
            if (t == "float" || t == "real") return typeof(double);
            if (t == "bit") return typeof(bool);
            if (t.StartsWith("date", StringComparison.Ordinal) || t == "time") return typeof(DateTime);
            if (t.StartsWith("varbinary", StringComparison.Ordinal)) return typeof(byte[]);
            return typeof(string);
        }

        static object TypedCsv(string text, Type t)
        {
            if (string.IsNullOrEmpty(text))
            {
                return DBNull.Value;
            }
            try
            {
                if (t == typeof(string)) return text;
                if (t == typeof(int)) return (int)Math.Round(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
                if (t == typeof(long)) return (long)Math.Round(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
                if (t == typeof(decimal)) return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (t == typeof(double)) return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (t == typeof(bool)) return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
                if (t == typeof(DateTime)) return DateTime.Parse(text, CultureInfo.InvariantCulture);
                if (t == typeof(byte[])) return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                return DBNull.Value;
            }
            return text;
        }

        static List<List<string>> Parse(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        quoted = false;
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
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(c);
                }
            }
            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows;
        }

        static IEnumerable<Table> AllTables(ReportDocument doc)
        {
            foreach (Table table in doc.Database.Tables)
            {
                yield return table;
            }
            foreach (ReportDocument sub in doc.Subreports)
            {
                foreach (Table table in sub.Database.Tables)
                {
                    yield return table;
                }
            }
        }

        static string Describe(Table table)
        {
            try
            {
                ConnectionInfo info = table.LogOnInfo.ConnectionInfo;
                return string.Join("/", new[] { info.ServerName, info.DatabaseName }.Where(s => !string.IsNullOrEmpty(s)));
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Gives each table the database logon the studio's key file holds for its server (RPTTORDL_DB_LOGONS:
        /// [{"server", "database", "user", "password"}]), as Crystal asks for one: a logon applies to a table whose server
        /// (the server name, DSN or JDBC URL) contains its "server" and, when given, whose database is its "database";
        /// "*" applies to every table. The password is only handed to the Crystal runtime.
        /// </summary>
        static void ApplyLogons(List<Table> tables)
        {
            string json = Environment.GetEnvironmentVariable("RPTTORDL_DB_LOGONS");
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }
            List<Dictionary<string, string>> logons;
            try
            {
                logons = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(json)
                    .Select(l => l.ToDictionary(p => p.Key, p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? string.Empty, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            catch (Exception)
            {
                return;
            }
            string Get(Dictionary<string, string> logon, string key) => logon.TryGetValue(key, out string v) ? v : string.Empty;
            foreach (Table table in tables)
            {
                try
                {
                    TableLogOnInfo logOn = table.LogOnInfo;
                    ConnectionInfo info = logOn.ConnectionInfo;
                    string server = info.ServerName ?? string.Empty, database = info.DatabaseName ?? string.Empty;
                    Dictionary<string, string> logon = logons.FirstOrDefault(l =>
                        (Get(l, "server").Length == 0 || Get(l, "server") == "*" || server.IndexOf(Get(l, "server"), StringComparison.OrdinalIgnoreCase) >= 0) &&
                        (Get(l, "database").Length == 0 || database.Equals(Get(l, "database"), StringComparison.OrdinalIgnoreCase) ||
                         server.IndexOf(Get(l, "database"), StringComparison.OrdinalIgnoreCase) >= 0));
                    if (logon != null)
                    {
                        info.UserID = Get(logon, "user");
                        info.Password = Get(logon, "password");
                        table.ApplyLogOnInfo(logOn);
                    }
                }
                catch (Exception)
                {
                    // A table whose logon cannot be set keeps the stored one.
                }
            }
        }

        /// <summary>A table's connection attributes, nested bags flattened (QE_LogonProperties.Provider, ...).</summary>
        static Dictionary<string, string> Logon(Table table)
        {
            var logon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string prefix, DbConnectionAttributes attributes)
            {
                foreach (NameValuePair2 pair in attributes.Collection)
                {
                    string name = prefix + Convert.ToString(pair.Name, CultureInfo.InvariantCulture);
                    if (pair.Value is DbConnectionAttributes nested)
                    {
                        Add(name + ".", nested);
                    }
                    else
                    {
                        logon[name] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                    }
                }
            }
            try
            {
                Add(string.Empty, table.LogOnInfo.ConnectionInfo.Attributes);
            }
            catch (Exception)
            {
                // No readable attributes: the table is not probed (DatabaseProbe treats it as unknown).
            }
            return logon;
        }

        static bool Reachable(Table table)
        {
            try
            {
                return table.TestConnectivity();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Each main-report parameter gets its given value, or a sample value of its type.</summary>
        static void SetParameters(ReportDocument doc, Dictionary<string, object> result, Dictionary<string, string> given)
        {
            var used = new Dictionary<string, string>();
            foreach (ParameterFieldDefinition definition in doc.DataDefinition.ParameterFields)
            {
                if (definition.ParameterType != ParameterType.ReportParameter || !string.IsNullOrEmpty(definition.ReportName))
                {
                    continue;
                }
                object value = given.TryGetValue(definition.Name, out string text) ? Typed(text, definition.ValueType) : null;
                value = value ?? FromReport(definition);
                if (value == null && definition.DiscreteOrRangeKind == DiscreteOrRangeKind.RangeValue)
                {
                    // A range without a saved value: a wide one, as the RDL viewer check gets, so both previews have rows.
                    value = WideRange(definition.ValueType);
                }
                value = Shaped(definition, value ?? Sample(definition.ValueType));
                try
                {
                    doc.SetParameterValue(definition.Name, value);
                    used[definition.Name] = Convert.ToString(value, CultureInfo.InvariantCulture);
                }
                catch (Exception ex)
                {
                    used[definition.Name] = "not set: " + ex.Message;
                }
            }
            result["parameters"] = used;
        }

        /// <summary>The values saved in the report for a parameter (current, else default): a range, an array or one value.</summary>
        static object FromReport(ParameterFieldDefinition definition)
        {
            var found = new List<object>();
            foreach (ParameterValues values in new[] { definition.CurrentValues, definition.DefaultValues })
            {
                foreach (ParameterValue v in values ?? new ParameterValues())
                {
                    if (v is ParameterRangeValue range)
                    {
                        found.Add(range);
                    }
                    else if (v is ParameterDiscreteValue discrete && discrete.Value != null)
                    {
                        found.Add(discrete.Value);
                    }
                }
                if (found.Count > 0)
                {
                    break;
                }
            }
            if (found.Count == 0)
            {
                return null;
            }
            return definition.EnableAllowMultipleValue ? found.ToArray() : found[0];
        }

        static object WideRange(FieldValueType type)
        {
            object start, end;
            switch (type)
            {
                case FieldValueType.DateField:
                case FieldValueType.DateTimeField:
                    start = new DateTime(2000, 1, 1);
                    end = new DateTime(2030, 12, 31);
                    break;
                case FieldValueType.StringField:
                    start = string.Empty;
                    end = "￿";
                    break;
                case FieldValueType.BooleanField:
                case FieldValueType.TimeField:
                    return null;
                default:
                    start = -1e9;
                    end = 1e9;
                    break;
            }
            return new ParameterRangeValue { StartValue = start, EndValue = end, LowerBoundType = RangeBoundType.BoundInclusive, UpperBoundType = RangeBoundType.BoundInclusive };
        }

        /// <summary>A value in the form the parameter takes: a range for a range parameter, an array for a multi-value one.</summary>
        static object Shaped(ParameterFieldDefinition definition, object value)
        {
            bool range = definition.DiscreteOrRangeKind == DiscreteOrRangeKind.RangeValue;
            if (range && !(value is ParameterRangeValue) && !(value is object[] items && items.Length > 0 && items[0] is ParameterRangeValue))
            {
                object start = value is object[] array && array.Length > 0 ? array[0] : value;
                object end = value is object[] list && list.Length > 1 ? list[list.Length - 1] : start;
                value = new ParameterRangeValue
                {
                    StartValue = start, EndValue = end,
                    LowerBoundType = RangeBoundType.BoundInclusive, UpperBoundType = RangeBoundType.BoundInclusive,
                };
            }
            if (definition.EnableAllowMultipleValue && !(value is object[]))
            {
                value = new[] { value };
            }
            return value;
        }

        static object Typed(string text, FieldValueType type)
        {
            switch (type)
            {
                case FieldValueType.StringField:
                    return text;
                case FieldValueType.BooleanField:
                    return bool.TryParse(text, out bool b) ? (object)b : null;
                case FieldValueType.DateField:
                case FieldValueType.DateTimeField:
                case FieldValueType.TimeField:
                    return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) || DateTime.TryParse(text, out d) ? (object)d : null;
                default:
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? (object)n : text;
            }
        }

        static object Sample(FieldValueType type)
        {
            switch (type)
            {
                case FieldValueType.NumberField:
                case FieldValueType.CurrencyField:
                case FieldValueType.Int8sField:
                case FieldValueType.Int8uField:
                case FieldValueType.Int16sField:
                case FieldValueType.Int16uField:
                case FieldValueType.Int32sField:
                case FieldValueType.Int32uField:
                    return 1;
                case FieldValueType.BooleanField:
                    return true;
                case FieldValueType.DateField:
                case FieldValueType.DateTimeField:
                    return new DateTime(2026, 1, 1);
                case FieldValueType.TimeField:
                    return new DateTime(2026, 1, 1, 9, 30, 0);
                default:
                    return "Sample 1";
            }
        }

        static string Flatten(Exception ex)
        {
            var messages = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                messages.Add(e.GetType().Name + ": " + e.Message.Trim());
            }
            return string.Join(" <- ", messages);
        }

        static void Write(string path, Dictionary<string, object> result)
        {
            if (path == null)
            {
                return;
            }
            File.WriteAllText(path, Json(result));
        }

        static string Json(object value)
        {
            switch (value)
            {
                case null: return "null";
                case bool b: return b ? "true" : "false";
                case int _:
                case long _:
                case double _:
                    return Convert.ToString(value, CultureInfo.InvariantCulture);
                case string s: return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
                case IDictionary<string, object> d: return "{" + string.Join(",", d.Select(kv => Json(kv.Key) + ":" + Json(kv.Value))) + "}";
                case IDictionary<string, string> d: return "{" + string.Join(",", d.Select(kv => Json(kv.Key) + ":" + Json(kv.Value))) + "}";
                default: return Json(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }
    }
}
