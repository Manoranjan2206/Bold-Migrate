using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;

namespace BoldReports.Convertor.CrystalReportToSSRS.Data
{
    internal sealed class PreviewTable
    {
        /// <summary>Empty for the main report, else the subreport name.</summary>
        public string Report = string.Empty;
        public string Alias, Name, Schema = "dbo";

        /// <summary>Table, Command or StoredProcedure (the extractor's TableType).</summary>
        public string Kind;
        public string Command;

        /// <summary>The CSV file (without .csv) and LocalDB table holding the rows.</summary>
        public string File;
        public List<PreviewColumn> Columns = new List<PreviewColumn>();
        public bool FromDataFolder;
    }

    internal sealed class PreviewColumn
    {
        public string Name, CrystalType;
        public int Length;
        public string SqlType => PreviewData.SqlType(CrystalType, Length);
    }

    /// <summary>
    /// Data for the two previews when the report's own database cannot be reached: one CSV file per table (and per SQL
    /// command or stored procedure), written to the report's 2-data folder with _schema.csv (column types) and
    /// _tables.csv (which file each table of the main report and of each subreport reads). A table's rows come from a
    /// CSV file of the same name in a data folder when one is given, else dummy rows are made from the field types:
    /// join fields get the same key values in every table, and fields compared with text, numbers or parameters in
    /// the selection formulas get those values in half of the rows, so the selection keeps records. The files are
    /// loaded into SQL Server LocalDB, where the Bold preview reads them; the Crystal preview reads the CSV files.
    /// </summary>
    internal static class PreviewData
    {
        public const string Server = @"(localdb)\MSSQLLocalDB";

        /// <summary>
        /// Prefix of the per-report LocalDB sandbox. Every report used to share one database called exactly
        /// this, which is a correctness bug once two reports convert at the same time: loading report B's data
        /// runs ALTER DATABASE ... SET SINGLE_USER WITH ROLLBACK IMMEDIATE, which evicts report A in the middle
        /// of its render. The failure was then excused as "the report's data is not available here", so it
        /// degraded the evidence silently instead of failing. The name is now derived per CSV folder.
        /// </summary>
        public const string DatabasePrefix = "RptToRdlPreview";

        /// <summary>The file written beside the CSV data naming the database it was loaded into (read by BoldRender).</summary>
        public const string DatabaseNameFile = "_database.txt";

        const int Rows = 15;

        /// <summary>
        /// The sandbox database for one report's CSV folder: the prefix plus a stable hash of the folder's full
        /// path, so two concurrent reports never touch each other's data and a re-run of the same report reuses
        /// (and recreates) its own database rather than accumulating new ones.
        /// </summary>
        public static string DatabaseFor(string csvFolder)
        {
            string key;
            try
            {
                key = Path.GetFullPath(csvFolder ?? string.Empty);
            }
            catch (Exception)
            {
                key = csvFolder ?? string.Empty;
            }

            // FNV-1a, 32-bit: short, stable across processes and runs, and not a security boundary.
            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in key.ToUpperInvariant())
                {
                    hash = (hash ^ c) * 16777619;
                }
                return DatabasePrefix + "_" + hash.ToString("x8", CultureInfo.InvariantCulture);
            }
        }

        public static List<PreviewTable> Read(string reportXml)
        {
            XElement root = SafeCrystalXml.LoadFile(reportXml).Root;
            var tables = new List<PreviewTable>();
            foreach (XElement report in new[] { root.Element("MainReport") }.Concat(root.Elements("Subreport")).Where(r => r != null))
            {
                string name = report.Name.LocalName == "Subreport" ? (string)report.Attribute("name") ?? string.Empty : string.Empty;
                foreach (XElement t in report.Element("DataConnections")?.Elements("Table") ?? Enumerable.Empty<XElement>())
                {
                    var table = new PreviewTable
                    {
                        Report = name, Alias = Value(t, "Alias") ?? (string)t.Attribute("name"), Name = Value(t, "Name") ?? (string)t.Attribute("name"),
                        Kind = Value(t, "TableType") ?? "Table", Command = Value(t, "CommandText"),
                    };
                    string[] parts = (Value(t, "QualifiedName") ?? table.Name).Split('.');
                    if (parts.Length >= 2)
                    {
                        table.Schema = parts[parts.Length - 2];
                        table.Name = parts[parts.Length - 1];
                    }
                    foreach (XElement item in t.Elements("List").Where(l => (string)l.Attribute("key") == "DataFields").Elements("Item"))
                    {
                        string field = Value(item, "Name");
                        if (field != null && table.Columns.All(c => !c.Name.Equals(field, StringComparison.OrdinalIgnoreCase)))
                        {
                            table.Columns.Add(new PreviewColumn { Name = field, CrystalType = Value(item, "Type") ?? string.Empty, Length = int.TryParse(Value(item, "Length"), out int n) ? n : 0 });
                        }
                    }
                    bool own = !table.Kind.Equals("Table", StringComparison.OrdinalIgnoreCase);
                    table.File = own ? Safe((name.Length > 0 ? name + "_" : string.Empty) + table.Alias) : Safe(table.Name);
                    tables.Add(table);
                }
            }
            return tables;
        }

        /// <summary>Writes the CSV files; returns how many tables came from a data folder and how many are dummy.</summary>
        public static (int fromFolder, int dummy) Write(string reportXml, List<PreviewTable> tables, IEnumerable<string> dataFolders, string folder)
        {
            Directory.CreateDirectory(folder);
            XElement root = SafeCrystalXml.LoadFile(reportXml).Root;
            Dictionary<string, List<string>> seeds = Seeds(root);
            HashSet<string> keys = KeyFields(root);
            var schema = new StringBuilder("Table,Column,Type\r\n");
            var map = new StringBuilder("Report,Alias,Kind,File,Schema,Name,Command\r\n");
            int fromFolder = 0, dummy = 0;

            // One XML data set supplies every table that needs it, chosen for the report as a whole. Picking per
            // table would mix rows from different exports that happen to share the ERP's table names.
            var dataFolderList = dataFolders as IList<string> ?? dataFolders?.ToList() ?? new List<string>();
            var wanted = tables.Where(t => t.Kind.Equals("Table", StringComparison.OrdinalIgnoreCase))
                               .Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string xmlDocument = wanted.Count == 0 ? null : XmlRows.ChooseDocument(dataFolderList, wanted);

            foreach (IGrouping<string, PreviewTable> group in tables.GroupBy(t => t.File, StringComparer.OrdinalIgnoreCase))
            {
                // Every alias of a table reads the same file: its columns are the union of what each one uses.
                var columns = new List<PreviewColumn>();
                foreach (PreviewColumn c in group.SelectMany(t => t.Columns))
                {
                    if (columns.All(x => !x.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        columns.Add(c);
                    }
                }
                PreviewTable first = group.First();
                string source = dataFolderList.Select(d => Path.Combine(d, first.Name + ".csv")).FirstOrDefault(System.IO.File.Exists);
                string target = Path.Combine(folder, group.Key + ".csv");
                bool isTable = first.Kind.Equals("Table", StringComparison.OrdinalIgnoreCase);

                // A customer's own data usually arrives as the XML data set their system exports, not as a CSV per
                // table. Read the rows out of it when there is no CSV for this table.
                bool useXml = source == null && isTable && xmlDocument != null;
                string fromXml = !useXml ? null
                    : XmlRows.TryWriteCsv(xmlDocument, first.Name, columns.Select(c => c.Name).ToList(), target);

                if (fromXml == null && useXml)
                {
                    // The report's data set has no rows for this table. That is the table being empty, not the data
                    // being absent: an export writes no element for a table that had nothing in it. Dummy rows here
                    // would put records on the page that Crystal leaves blank, and would make the two previews
                    // incomparable for no reason.
                    XmlRows.WriteEmpty(columns.Select(c => c.Name).ToList(), target);
                    fromXml = xmlDocument;
                }

                if (fromXml != null)
                {
                    foreach (PreviewColumn c in columns)
                    {
                        schema.Append(Csv.Field(group.Key) + "," + Csv.Field(c.Name) + "," + Csv.Field(c.SqlType) + "\r\n");
                    }
                    foreach (PreviewTable t in group)
                    {
                        t.FromDataFolder = true;
                    }
                    fromFolder++;
                }
                else if (source != null && isTable)
                {
                    System.IO.File.Copy(source, target, true);
                    // The data folder's own column types win (its _schema.csv), else the report's field types.
                    Dictionary<string, string> types = FolderTypes(Path.GetDirectoryName(source), first.Name);
                    foreach (PreviewColumn c in columns)
                    {
                        schema.Append(Csv.Field(group.Key) + "," + Csv.Field(c.Name) + "," + Csv.Field(types.TryGetValue(c.Name, out string t) ? t : c.SqlType) + "\r\n");
                    }
                    foreach (PreviewTable t in group)
                    {
                        t.FromDataFolder = true;
                    }
                    fromFolder++;
                }
                else
                {
                    WriteDummy(target, first, columns, seeds, keys);
                    foreach (PreviewColumn c in columns)
                    {
                        schema.Append(Csv.Field(group.Key) + "," + Csv.Field(c.Name) + "," + Csv.Field(c.SqlType) + "\r\n");
                    }
                    dummy++;
                }
                foreach (PreviewTable t in group)
                {
                    map.Append(string.Join(",", new[] { t.Report, t.Alias, t.Kind, t.File, t.Schema, t.Name, t.Command ?? string.Empty }.Select(Csv.Field)) + "\r\n");
                }
            }
            System.IO.File.WriteAllText(Path.Combine(folder, "_schema.csv"), schema.ToString(), new UTF8Encoding(false));
            System.IO.File.WriteAllText(Path.Combine(folder, "_tables.csv"), map.ToString(), new UTF8Encoding(false));
            return (fromFolder, dummy);
        }

        static Dictionary<string, string> FolderTypes(string folder, string table)
        {
            string file = Path.Combine(folder, "_schema.csv");
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (System.IO.File.Exists(file))
            {
                foreach (List<string> r in Csv.Parse(System.IO.File.ReadAllText(file)).Skip(1).Where(r => r.Count >= 3 && r[0].Equals(table, StringComparison.OrdinalIgnoreCase)))
                {
                    types[r[1]] = r[2];
                }
            }
            return types;
        }

        /// <summary>Loads every CSV file of the folder into a fresh LocalDB database (tables in their own schema).</summary>
        public static void Load(string folder, List<PreviewTable> tables)
        {
            List<List<string>> schemaRows = Csv.Parse(System.IO.File.ReadAllText(Path.Combine(folder, "_schema.csv"))).Skip(1).Where(r => r.Count >= 3).ToList();
            string database = DatabaseFor(folder);
            using (var master = new SqlConnection(ConnectionString("master")))
            {
                master.Open();
                DropStaleSandboxes(master, database);
                Execute(master, "IF DB_ID(N'" + database + "') IS NOT NULL BEGIN ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]; END");
                Execute(master, "CREATE DATABASE [" + database + "]");
            }

            // BoldRender renders from this database and must not guess its name: the producer writes it next to
            // the data it loaded, so the two can never disagree, and a manual BoldRender run against the same
            // folder finds the same rows.
            try
            {
                System.IO.File.WriteAllText(Path.Combine(folder, DatabaseNameFile), database);
            }
            catch (IOException)
            {
                // BoldRender falls back to deriving the name from the folder path.
            }

            using (var connection = new SqlConnection(ConnectionString(database)))
            {
                connection.Open();
                foreach (IGrouping<string, List<string>> group in schemaRows.GroupBy(r => r[0], StringComparer.OrdinalIgnoreCase))
                {
                    PreviewTable table = tables.First(t => t.File.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
                    bool own = !table.Kind.Equals("Table", StringComparison.OrdinalIgnoreCase);
                    // PostgreSQL's default schema "public" cannot be created in SQL Server (public is a database role):
                    // those tables go into dbo, where the Bold preview's queries are pointed (BoldRender).
                    string schema = own || table.Schema.Equals("public", StringComparison.OrdinalIgnoreCase) ? "dbo" : table.Schema;
                    string name = own ? table.File : table.Name;
                    Execute(connection, "IF SCHEMA_ID(N'" + schema.Replace("'", "''") + "') IS NULL EXEC(N'CREATE SCHEMA [" + schema.Replace("]", "]]").Replace("'", "''") + "]')");
                    Execute(connection, "IF OBJECT_ID(N'[" + schema + "].[" + name + "]') IS NULL CREATE TABLE [" + schema.Replace("]", "]]") + "].[" + name.Replace("]", "]]") + "] (" +
                        string.Join(", ", group.Select(r => "[" + r[1].Replace("]", "]]") + "] " + r[2] + " NULL")) + ")");
                    DataTable data = ReadTable(Path.Combine(folder, group.Key + ".csv"), group.Select(r => (r[1], r[2])).ToList());
                    using (var copy = new SqlBulkCopy(connection) { DestinationTableName = "[" + schema.Replace("]", "]]") + "].[" + name.Replace("]", "]]") + "]" })
                    {
                        foreach (DataColumn c in data.Columns)
                        {
                            copy.ColumnMappings.Add(c.ColumnName, c.ColumnName);
                        }
                        copy.WriteToServer(data);
                    }
                }
            }
        }

        public static string ConnectionString(string database) => "Data Source=" + Server + ";Initial Catalog=" + database + ";Integrated Security=True";

        /// <summary>
        /// Drops preview sandboxes left behind by earlier runs. Per-report databases would otherwise pile up on
        /// an operator's LocalDB instance for ever, one per report ever converted. A sandbox still in use by a
        /// concurrent conversion is younger than the cut-off, and the one about to be recreated is skipped here
        /// because the caller drops it explicitly.
        /// </summary>
        static void DropStaleSandboxes(SqlConnection master, string keep)
        {
            const int StaleHours = 6;
            try
            {
                var stale = new List<string>();
                using (var command = new SqlCommand(
                    "SELECT name FROM sys.databases WHERE name LIKE @prefix + N'/_%' ESCAPE N'/' AND name <> @keep AND create_date < DATEADD(hour, -@hours, GETDATE())",
                    master))
                {
                    command.CommandTimeout = 30;
                    command.Parameters.AddWithValue("@prefix", DatabasePrefix);
                    command.Parameters.AddWithValue("@keep", keep);
                    command.Parameters.AddWithValue("@hours", StaleHours);
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            stale.Add(reader.GetString(0));
                        }
                    }
                }

                foreach (string name in stale)
                {
                    try
                    {
                        Execute(master, "ALTER DATABASE [" + name.Replace("]", "]]") + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + name.Replace("]", "]]") + "];");
                    }
                    catch (SqlException)
                    {
                        // Another conversion may have taken it in the meantime; leave it for the next sweep.
                    }
                }
            }
            catch (SqlException)
            {
                // Housekeeping must never stop a conversion.
            }
        }

        static void Execute(SqlConnection connection, string sql)
        {
            using (var command = new SqlCommand(sql, connection) { CommandTimeout = 120 })
            {
                command.ExecuteNonQuery();
            }
        }

        /// <summary>A CSV file as a typed table (only the given columns; an empty field is NULL).</summary>
        public static DataTable ReadTable(string file, List<(string name, string sqlType)> columns)
        {
            var table = new DataTable(Path.GetFileNameWithoutExtension(file));
            foreach ((string name, string sqlType) in columns)
            {
                table.Columns.Add(name, ClrType(sqlType));
            }
            List<List<string>> rows = Csv.Parse(System.IO.File.ReadAllText(file, Encoding.UTF8));
            if (rows.Count == 0)
            {
                return table;
            }
            List<string> header = rows[0];
            int[] index = columns.Select(c => header.FindIndex(h => h.Equals(c.name, StringComparison.OrdinalIgnoreCase))).ToArray();
            foreach (List<string> row in rows.Skip(1).Where(r => r.Count > 1 || (r.Count == 1 && r[0].Length > 0)))
            {
                DataRow values = table.NewRow();
                for (int i = 0; i < columns.Count; i++)
                {
                    string text = index[i] >= 0 && index[i] < row.Count ? row[index[i]] : null;
                    values[i] = Typed(text, table.Columns[i].DataType);
                }
                table.Rows.Add(values);
            }
            return table;
        }

        static object Typed(string text, Type t)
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

        public static Type ClrType(string sqlType)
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

        public static string SqlType(string crystalType, int length)
        {
            switch ((crystalType ?? string.Empty).Replace("crFieldValueType", string.Empty))
            {
                case "Int8sField":
                case "Int8uField":
                case "Int16sField":
                case "Int16uField":
                case "Int32sField":
                case "Int32uField":
                    return "int";
                case "Int64sField":
                case "Int64uField":
                    return "bigint";
                case "NumberField":
                    return "float";
                case "CurrencyField":
                    return "decimal(19,4)";
                case "DecimalField":
                    return "decimal(28,8)";
                case "BooleanField":
                    return "bit";
                case "DateField":
                    return "date";
                case "DateTimeField":
                case "TimeField":
                    return "datetime";
                case "BlobField":
                case "BitmapField":
                case "PictureField":
                case "IconField":
                case "OleField":
                    return "varbinary(max)";
                case "PersistentMemoField":
                case "TransientMemoField":
                    return "nvarchar(max)";
                default:
                    return length > 0 && length <= 8000 ? "nvarchar(4000)" : "nvarchar(max)";
            }
        }

        // ---- dummy rows --------------------------------------------------------------------------------------------

        static void WriteDummy(string file, PreviewTable table, List<PreviewColumn> columns, Dictionary<string, List<string>> seeds, HashSet<string> keys)
        {
            var text = new StringBuilder(string.Join(",", columns.Select(c => Csv.Field(c.Name))) + "\r\n");
            for (int i = 0; i < Rows; i++)
            {
                text.Append(string.Join(",", columns.Select(c => Csv.Field(Dummy(table, c, i, seeds, keys)))) + "\r\n");
            }
            System.IO.File.WriteAllText(file, text.ToString(), new UTF8Encoding(false));
        }

        static readonly string[] StandInCountries = { "France", "Germany", "Canada", "Japan", "Brazil", "Australia", "India", "Italy" };

        static string Dummy(PreviewTable table, PreviewColumn column, int i, Dictionary<string, List<string>> seeds, HashSet<string> keys)
        {
            string type = column.SqlType;
            Type clr = ClrType(type);
            // A value the selection compares the field with, in every other row.
            if (i % 2 == 0 && (seeds.TryGetValue(table.Alias + "." + column.Name, out List<string> wanted) || seeds.TryGetValue(table.Name + "." + column.Name, out wanted)))
            {
                return wanted[(i / 2) % wanted.Count];
            }
            bool key = keys.Contains(table.Alias + "." + column.Name) || keys.Contains(table.Name + "." + column.Name) ||
                       Regex.IsMatch(column.Name, @"(ID|Id|_id|No|Number|Code|Key)$");
            int n = i + 1;
            if (clr == typeof(string))
            {
                // A country column holds real country names: a map matches them to its shapes (Bold Reports' engine fails
                // on a map none of whose values name a country).
                if (Regex.IsMatch(column.Name, @"(^|[^a-z])country$", RegexOptions.IgnoreCase))
                {
                    return StandInCountries[i % StandInCountries.Length];
                }
                string value = key ? n.ToString(CultureInfo.InvariantCulture) : column.Name + " " + n.ToString(CultureInfo.InvariantCulture);
                int max = column.Length > 0 && column.Length < 4000 ? Math.Max(1, column.Length / 2) : 4000;
                return value.Length > max ? value.Substring(0, max) : value;
            }
            if (clr == typeof(int) || clr == typeof(long)) return (key ? n : n * 10).ToString(CultureInfo.InvariantCulture);
            if (clr == typeof(decimal)) return (100m + n * 12.5m).ToString(CultureInfo.InvariantCulture);
            if (clr == typeof(double)) return key ? n.ToString(CultureInfo.InvariantCulture) : (n * 7.25).ToString(CultureInfo.InvariantCulture);
            if (clr == typeof(bool)) return n % 2 == 0 ? "true" : "false";
            if (clr == typeof(DateTime))
            {
                DateTime d = new DateTime(2026, 1, 1).AddDays(n * 9);
                if (column.CrystalType.EndsWith("DateTimeField", StringComparison.Ordinal)) d = d.AddHours(8 + n % 9).AddMinutes(n * 7 % 60);
                if (column.CrystalType.EndsWith("TimeField", StringComparison.Ordinal) && !column.CrystalType.EndsWith("DateTimeField", StringComparison.Ordinal))
                {
                    d = new DateTime(1900, 1, 1, 8, 0, 0).AddMinutes(n * 25);
                }
                return d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            return string.Empty;
        }

        /// <summary>The fields that join tables (in the main report or a subreport, or that link a subreport).</summary>
        static HashSet<string> KeyFields(XElement root)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement link in root.Descendants("TableLink"))
            {
                string source = (string)link.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == "SourceTableAlias");
                string target = (string)link.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == "TargetTableAlias");
                foreach (string f in link.Elements("List").Where(l => (string)l.Attribute("key") == "SourceFieldNames").Elements("Value").Select(v => v.Value))
                {
                    keys.Add(source + "." + f);
                }
                foreach (string f in link.Elements("List").Where(l => (string)l.Attribute("key") == "TargetFieldNames").Elements("Value").Select(v => v.Value))
                {
                    keys.Add(target + "." + f);
                }
            }
            foreach (Match m in Regex.Matches(root.ToString(), @"\{([^{}.?@#]+)\.([^{}]+)\}"))
            {
                // Subreport links name the main-report and subreport fields ({Table.Field}) in their link values.
                if (Regex.IsMatch(m.Groups[2].Value, @"(ID|Id|No|Number|Code|Key)$"))
                {
                    keys.Add(m.Groups[1].Value + "." + m.Groups[2].Value);
                }
            }
            return keys;
        }

        /// <summary>
        /// Values the selection formulas compare fields with: text literals, lists of them, numbers (a value that
        /// passes the comparison) and parameters (their initial value).
        /// </summary>
        static Dictionary<string, List<string>> Seeds(XElement root)
        {
            var seeds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement p in root.Descendants("Parameter"))
            {
                string value = p.Elements("List").Where(l => (string)l.Attribute("key") == "InitialValues" || (string)l.Attribute("key") == "CurrentValues")
                    .Elements("Item").Select(i => (string)i.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == "Value")).FirstOrDefault(v => v != null);
                if (value != null && p.Attribute("name") != null)
                {
                    parameters[((string)p.Attribute("name")).TrimStart('?')] = value;
                }
            }
            void Add(string field, string value)
            {
                if (!seeds.TryGetValue(field, out List<string> list))
                {
                    seeds[field] = list = new List<string>();
                }
                if (!list.Contains(value))
                {
                    list.Add(value);
                }
            }
            string formulas = string.Join("\n", root.Descendants().Where(e => e.Name.LocalName == "RecordSelectionFormula" || e.Name.LocalName == "GroupSelectionFormula" ||
                                                                              (string)e.Attribute("key") == "RecordSelectionFormula").Select(e => e.Value));
            foreach (Match m in Regex.Matches(formulas, @"\{([^{}.?@#]+\.[^{}]+)\}\s*(=|startswith|like)\s*""([^""]*)"""))
            {
                Add(m.Groups[1].Value, m.Groups[3].Value.TrimEnd('*'));
            }
            foreach (Match m in Regex.Matches(formulas, @"\{([^{}.?@#]+\.[^{}]+)\}\s*in\s*\[([^\]]*)\]"))
            {
                foreach (Match s in Regex.Matches(m.Groups[2].Value, @"""([^""]*)"""))
                {
                    Add(m.Groups[1].Value, s.Groups[1].Value);
                }
            }
            foreach (Match m in Regex.Matches(formulas, @"\{([^{}.?@#]+\.[^{}]+)\}\s*(>=|<=|>|<|=)\s*(-?\d+(\.\d+)?)\b"))
            {
                double n = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                double v = m.Groups[2].Value.StartsWith(">", StringComparison.Ordinal) ? n * 1.5 + 1 : m.Groups[2].Value.StartsWith("<", StringComparison.Ordinal) ? n / 2 : n;
                Add(m.Groups[1].Value, v.ToString(CultureInfo.InvariantCulture));
            }
            foreach (Match m in Regex.Matches(formulas, @"\{([^{}.?@#]+\.[^{}]+)\}\s*(=|in|>=|<=|startswith)\s*\{\?([^{}]+)\}"))
            {
                if (parameters.TryGetValue(m.Groups[3].Value, out string value))
                {
                    Add(m.Groups[1].Value, value);
                }
            }
            return seeds;
        }

        static string Value(XElement e, string key) => e.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == key)?.Value;

        static string Safe(string name) => Regex.Replace(name ?? "table", @"[^\w\-]", "_");
    }
}
