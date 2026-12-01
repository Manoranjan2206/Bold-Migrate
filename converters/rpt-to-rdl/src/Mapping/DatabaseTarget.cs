using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using Microsoft.Win32;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>The SQL dialect of the database a data source reads: identifier quoting, query parameters and date periods.</summary>
    internal enum SqlDialect
    {
        /// <summary>ANSI SQL through a driver the converter cannot identify: "quoted" names, ? parameters.</summary>
        Ansi,
        SqlServer,
        PostgreSql,
        MySql,
        Oracle,
        /// <summary>Access, Excel, text and dBASE files through the Access database engine's ODBC drivers.</summary>
        Access,
        /// <summary>IBM DB2 through IBM's ODBC driver: "quoted" names, ? parameters, FETCH FIRST n ROWS ONLY.</summary>
        Db2,
    }

    /// <summary>
    /// The RDL data source for a Crystal connection: the Bold Reports data provider that reads the same database (SQL,
    /// PostgreSQL, MySQL, Oracle, ODBC, OLEDB, XML), its connection string and the SQL dialect of the queries written for
    /// it. Crystal names its database driver (Database DLL) and keeps the logon properties; an ODBC data source name is
    /// looked up on this machine, where Crystal ran the report, to find the database behind it.
    /// </summary>
    internal sealed class DatabaseTarget
    {
        public const string AccessDriver = "Microsoft Access Driver (*.mdb, *.accdb)";
        public const string ExcelDriver = "Microsoft Excel Driver (*.xls, *.xlsx, *.xlsm, *.xlsb)";
        public const string TextDriver = "Microsoft Access Text Driver (*.txt, *.csv)";
        public const string DBaseDriver = "Microsoft Access dBASE Driver (*.dbf, *.ndx, *.mdx)";

        public string Provider;
        public string ConnectString;
        public string Name;
        public bool Integrated;
        public SqlDialect Dialect = SqlDialect.Ansi;

        /// <summary>The Crystal connection, in words (for the ledger).</summary>
        public string Source;

        /// <summary>What the RDL data source does differently from Crystal's connection; null when it reads the same data.</summary>
        public string Approximation;

        /// <summary>Why no RDL data provider can read this connection; null when one can.</summary>
        public string NoEquivalent;

        /// <summary>The application supplies the rows at run time (ADO.NET data sets, field definition files).</summary>
        public bool Application;

        /// <summary>
        /// The data is a file (Access, Excel, text, dBASE, XML) read without a logon: Crystal's stored user name there is
        /// the Access engine's default (Admin), not a database login, so no credentials are asked for.
        /// </summary>
        public bool FileData;

        /// <summary>The one file the data source reads (an Excel workbook, an Access database, an XML document), or null.</summary>
        public string DataFile;

        /// <summary>Where the RDL reads <see cref="DataFile"/> instead of Crystal's stored path, and why; null when it reads that path.</summary>
        public string Relocation;

        /// <summary>The folder of text (CSV) or dBASE files the data source reads, one file per table, or null.</summary>
        public string DataFolder;

        /// <summary>Crystal's ADO.NET (XML) driver on an XML document: read by Bold's XML data source only when it holds data.</summary>
        public bool AdoNetXml;

        /// <summary>
        /// Data the application pushes at run time (an ADO.NET data set or a field definition file): a SQL data source
        /// with an empty connection, its dataset joining the tables as Crystal does, for the application to fill.
        /// </summary>
        public static DatabaseTarget ApplicationData(bool ado, string filePath, string why = null) => new DatabaseTarget
        {
            // Both keys present (empty): the designer's SQL data source panel reads them unconditionally.
            Provider = "SQL", ConnectString = "Data Source=;Initial Catalog=", Name = "ApplicationData", Dialect = SqlDialect.SqlServer, Application = true,
            Source = ado ? "ADO.NET data set" : "field definition file",
            Approximation = "data is pushed by the application at run time (" + (ado ? "ADO.NET dataset" + (filePath != null ? ", designed against " + Path.GetFileName(filePath) : string.Empty) : "field definition file") +
                            (why != null ? "; " + why : string.Empty) + "); the dataset query joins its tables as Crystal does, and the rows must be supplied the same way",
        };

        /// <summary>
        /// The OData service (its root URL) Crystal's OData driver reads, or null. Bold Reports' OData data source reads one
        /// entity set, named in its URL: <see cref="ForEntitySet"/> gives the target of one table.
        /// </summary>
        public string ODataService;

        /// <summary>
        /// The OData target of one entity set: Bold Reports' OData data extension (BoldReports.Data.WebData) with the
        /// connection the Report Designer writes - the entity set's URL, read with GET, as JSON, without authentication.
        /// </summary>
        public DatabaseTarget ForEntitySet(string entitySet)
        {
            string url = ODataService.TrimEnd('/') + "/" + entitySet;
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            // Checked with Northwind's Invoices (2,155 rows, 500 per response): Bold Reports' viewer reads the first response.
            const string Paging = "Bold Reports' OData data source reads the service's first response: a service that pages its results " +
                                  "(@odata.nextLink) gives Crystal every row and Bold Reports only the first page";
            return new DatabaseTarget
            {
                Provider = "OData", ODataService = ODataService, Name = RdlNames.Identifier(entitySet + "_OData", "OData"), Source = Source,
                Approximation = Approximation == null ? Paging : Approximation + "; " + Paging,
                ConnectString = "{\"MethodType\":\"Get\",\"SecurityType\":\"None\",\"URL\":" + serializer.Serialize(url) +
                                ",\"IsCSVFirstRowHeader\":false,\"DataFormat\":\"JSON\",\"Separator\":\"Comma\",\"Delimiter\":\"\"}",
            };
        }

        /// <summary>
        /// Crystal stores the full path of a data file or folder as it was where the report was designed
        /// (C:\Users\someone\...). The ODBC driver of the RDL opens exactly that path, and fails when it is not there ("is
        /// not a valid path"). When it is not at that path on this machine, the RDL reads, from the first of
        /// <paramref name="folders"/> (the .rpt's own folder first) that has it: the file of the same name, or - for a
        /// folder of text or dBASE files - the folder that holds any of <paramref name="tableFiles"/>, the files of the
        /// report's tables (the same folder for every table of the connection).
        /// </summary>
        public void Locate(IEnumerable<string> folders, IEnumerable<string> tableFiles = null)
        {
            List<string> files = tableFiles?.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            if (folders == null)
            {
                return;
            }
            try
            {
                if (!string.IsNullOrEmpty(DataFile) && !Regex.IsMatch(DataFile, @"^[a-z][a-z0-9+.-]+://", RegexOptions.IgnoreCase) && !File.Exists(DataFile))
                {
                    string name = Path.GetFileName(DataFile);
                    string found = folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(Path.Combine(f, name))).FirstOrDefault(File.Exists);
                    if (found != null)
                    {
                        ConnectString = ConnectString.Replace(DataFile, found);
                        Relocation = name + " is not at " + DataFile + " (where the report was designed) on this machine; the RDL reads the file of that name in " +
                                     Path.GetDirectoryName(found) + ", which must be where the report runs";
                        DataFile = found;
                    }
                }
                else if (!string.IsNullOrEmpty(DataFolder) && files.Count > 0 && !Directory.Exists(DataFolder))
                {
                    // A table named without its extension (Customer) is any file of that name (Customer.csv, Customer.txt).
                    string Held(string folder) => files.FirstOrDefault(t => File.Exists(Path.Combine(folder, t)) ||
                                                                            (!Path.HasExtension(t) && Directory.Exists(folder) && Directory.EnumerateFiles(folder, t + ".*").Any()));
                    string found = folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f).TrimEnd('\\')).FirstOrDefault(f => Held(f) != null);
                    if (found != null)
                    {
                        ConnectString = ConnectString.Replace(DataFolder, found);
                        Relocation = "the folder " + DataFolder + " (where the report was designed) is not on this machine; the RDL reads the folder that holds " +
                                     Held(found) + ", " + found + ", which must be where the report runs";
                        DataFolder = found;
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)
            {
                // A path this machine cannot read stays as Crystal stored it.
            }
        }

        /// <summary>Looks up an ODBC data source name (DSN) on this machine; replaceable for tests.</summary>
        public static Func<string, OdbcDataSource> FindDsn = OdbcDataSource.Find;

        /// <summary>
        /// The target for a table's ConnectionInfo (a SQL Server data source with no server when the table has none);
        /// <paramref name="tables"/> is the number of tables the report reads.
        /// </summary>
        public static DatabaseTarget Resolve(XElement connectionInfo, int tables = 1)
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var logon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var all = new List<string>();
            foreach (XElement leaf in connectionInfo?.Descendants().Where(e => !e.HasElements) ?? Enumerable.Empty<XElement>())
            {
                string key = ((string)leaf.Attribute("key") ?? leaf.Name.LocalName).Trim();
                string value = leaf.Value.Trim();
                bool inLogon = leaf.Ancestors().Any(a => (string)a.Attribute("key") == "QE_LogonProperties");
                Dictionary<string, string> into = inLogon ? logon : attributes;
                if (!into.ContainsKey(key))
                {
                    into[key] = value;
                }
                all.Add(value);
            }
            return Resolve(attributes, logon, all, tables);
        }

        static DatabaseTarget Resolve(Dictionary<string, string> attributes, Dictionary<string, string> logon, List<string> all, int tables)
        {
            string A(string key) => attributes.TryGetValue(key, out string v) && v.Length > 0 ? v : null;
            string L(params string[] keys) => keys.Select(k => logon.TryGetValue(k, out string v) && v.Length > 0 ? v : null).FirstOrDefault(v => v != null);
            string dll = (A("Database DLL") ?? L("Database DLL") ?? string.Empty).ToLowerInvariant();
            string type = A("QE_DatabaseType") ?? string.Empty;
            string server = A("QE_ServerDescription");
            string database = A("QE_DatabaseName");
            bool integrated = IsTrue(L("Integrated Security")) || IsTrue(L("Trusted_Connection"));
            string filePath = logon.Where(p => p.Key.IndexOf("Path", StringComparison.OrdinalIgnoreCase) >= 0 || p.Key.IndexOf("URL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               p.Key.IndexOf("File", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(p => p.Value).FirstOrDefault(v => v.Length > 0);

            // Data the application pushes at run time: ADO.NET data sets and field definition (.ttx) files.
            if (dll.Contains("adoplus") || dll.Contains("fielddef") || dll.Contains("p2smon") || dll.Contains("p2sfdef"))
            {
                bool ado = dll.Contains("adoplus") || dll.Contains("p2smon");
                if (ado && filePath != null && (filePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase)))
                {
                    // ADO.NET (XML) on an XML document: a data set written with its schema (often saved as .xsd) holds the
                    // rows, which Bold Reports' XML data source reads; a schema alone does not (ApplicationData, decided
                    // once the document is found: see DataMapper).
                    return new DatabaseTarget
                    {
                        Provider = "XML", ConnectString = filePath, Name = Path.GetFileNameWithoutExtension(filePath), Source = "ADO.NET (XML) file", FileData = true, DataFile = filePath,
                        AdoNetXml = true,
                    };
                }
                return ApplicationData(ado, filePath);
            }

            // OLAP cubes (Crystal's OLAP grid data): no relational query reads them.
            string preServerType = L("PreQEServerType") ?? string.Empty;
            string oleProvider = L("Provider") ?? string.Empty;
            if (dll.Contains("olap") || dll.Contains("bwmdx") || preServerType.IndexOf("OLAP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                oleProvider.StartsWith("MSOLAP", StringComparison.OrdinalIgnoreCase))
            {
                return new DatabaseTarget
                {
                    Provider = "OLEDB-MD", ConnectString = "Data Source=" + (L("PreQEServerName") ?? server ?? string.Empty) + (database != null ? ";Initial Catalog=" + database : string.Empty),
                    Name = database ?? server, Source = "OLAP cube",
                    NoEquivalent = "an OLAP cube (" + (preServerType.Length > 0 ? preServerType : "OLAP data source") + ") is read with MDX, not SQL; the data set must be rebuilt with Bold Reports' SSAS data source",
                };
            }

            // OData (crdb_odata.dll): the service's URL. Bold Reports reads each entity set with its OData data source.
            if (dll.Contains("odata") || type.IndexOf("OData", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string service = L("URL", "Server") ?? server ?? string.Empty;
                return new DatabaseTarget
                {
                    Provider = "OData", ODataService = service, ConnectString = service, Name = "OData", Source = "OData service",
                    Approximation = string.IsNullOrEmpty(A("UserName") ?? L("User ID", "UserName"))
                        ? null
                        : "the OData service is read without authentication: set Basic HTTP authentication (or a header) on the data source in Bold Reports",
                };
            }

            if (dll.Contains("xml") || type.IndexOf("XML", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // The XML document, not its schema (Local Schema File).
                string document = logon.Where(p => p.Key.IndexOf("Schema", StringComparison.OrdinalIgnoreCase) < 0 &&
                                                   (p.Key.IndexOf("XML", StringComparison.OrdinalIgnoreCase) >= 0 || p.Key.IndexOf("URL", StringComparison.OrdinalIgnoreCase) >= 0))
                    .Select(p => p.Value).FirstOrDefault(v => v.Length > 0);
                string connect = document ?? filePath ?? server ?? string.Empty;
                return new DatabaseTarget { Provider = "XML", ConnectString = connect, Name = Path.GetFileNameWithoutExtension(connect), Source = "XML file", FileData = true, DataFile = connect };
            }

            // JDBC: the URL names the database (jdbc:postgresql://host:port/db, jdbc:mysql://..., jdbc:oracle:thin:@...).
            string jdbc = all.Select(v => Regex.Match(v, @"jdbc:[^!\s]+", RegexOptions.IgnoreCase)).Where(m => m.Success).Select(m => m.Value).FirstOrDefault();
            if (jdbc != null || dll.Contains("jdbc"))
            {
                DatabaseTarget target = jdbc == null ? null : FromJdbc(jdbc, L("Database") ?? database);
                if (target != null)
                {
                    target.Source = "JDBC (" + jdbc + ")";
                    return target;
                }
                return new DatabaseTarget
                {
                    Provider = "ODBC", ConnectString = "Dsn=" + (database ?? server ?? string.Empty), Name = database ?? server, Source = "JDBC (" + (jdbc ?? server) + ")",
                    Approximation = "the JDBC driver (" + (jdbc ?? server) + ") has no Bold Reports data provider: the RDL reads an ODBC data source of the same name, which must be set up for that database",
                };
            }

            if (dll.Contains("odbc"))
            {
                // A DSN-less connection keeps its connection string (DRIVER={...};SERVER=...) among the logon properties.
                string connection = L("Connection String", "ConnectionString") ?? logon.Values.FirstOrDefault(v => Regex.IsMatch(v, @"(?i)(^|;)\s*driver\s*="));
                return FromOdbc(connection, L("DSN") ?? server, L("Database") ?? database, integrated);
            }

            if (dll.Contains("oracle") || dll.Contains("p2sora"))
            {
                DatabaseTarget oracle = Oracle(L("Server", "Service") ?? server);
                oracle.Source = "Oracle server";
                return oracle;
            }

            // DAO: Access databases and the files the Access engine reads (Excel, text, dBASE); the RDL reads them
            // through the Access database engine's ODBC drivers, without a DSN.
            if (dll.Contains("dao") || dll.Contains("p2bact") || dll.Contains("p2bdao") || dll.Contains("xbse"))
            {
                string file = L("Database Name", "Database") ?? database ?? server ?? string.Empty;
                string kind = L("Database Type") ?? (dll.Contains("xbse") ? "dBASE" : string.Empty);
                DatabaseTarget target = AccessFile(kind, file);
                target.Source = (kind.Length > 0 ? kind : "Access") + " file (DAO)";
                return target;
            }

            if (dll.Contains("db2"))
            {
                return Db2(L("Server") ?? server, L("Database") ?? database, "DB2 server");
            }

            string none = NoEquivalentDriver(dll);
            if (none != null)
            {
                return new DatabaseTarget
                {
                    Provider = "SQL", ConnectString = "Data Source=;Initial Catalog=", Name = server ?? "DataSource1", Source = none,
                    NoEquivalent = "the Crystal data source (" + none + ", " + dll + ") has no RDL data provider; the data set must be pointed at the same data in Bold Reports",
                };
            }

            // OLE DB (ADO), and anything else: the provider names the database.
            return FromOleDb(oleProvider, L("Data Source", "Server", "Location") ?? server, L("Initial Catalog", "Database") ?? database, L("Port"),
                             L("Extended Properties") ?? string.Empty, integrated);
        }

        static bool IsTrue(string value) =>
            value != null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                              value.Equals("sspi", StringComparison.OrdinalIgnoreCase));

        /// <summary>The database family a driver or provider name stands for, or null.</summary>
        public static string Family(string driver)
        {
            string d = driver ?? string.Empty;
            if (Regex.IsMatch(d, @"(?i)postgre|psqlodbc|pgnp|redshift")) return "postgresql";
            if (Regex.IsMatch(d, @"(?i)maria")) return "mariadb";
            if (Regex.IsMatch(d, @"(?i)mysql")) return "mysql";
            if (Regex.IsMatch(d, @"(?i)\btext\b|\*\.txt|\*\.csv")) return "text";
            if (Regex.IsMatch(d, @"(?i)dbase|\*\.dbf")) return "dbase";
            if (Regex.IsMatch(d, @"(?i)excel|\*\.xls")) return "excel";
            if (Regex.IsMatch(d, @"(?i)access|\*\.mdb|jet\.oledb|ace\.oledb")) return "access";
            if (Regex.IsMatch(d, @"(?i)oracle|oraoledb|msdaora|\bora\w*client")) return "oracle";
            if (Regex.IsMatch(d, @"(?i)sql ?server|sqlncli|sqloledb|msoledbsql|sqlsrv|\bmssql")) return "sqlserver";
            if (Regex.IsMatch(d, @"(?i)db2|ibmda")) return "db2";
            return null;
        }

        static DatabaseTarget FromOdbc(string connectionString, string dsn, string database, bool integrated)
        {
            // A connection string (DSN-less, or the DSN with its settings) names the driver itself; otherwise the DSN
            // defined on this machine does.
            Dictionary<string, string> values = Pairs(connectionString);
            string driver = Get(values, "Driver");
            dsn = Get(values, "DSN") ?? dsn;
            OdbcDataSource found = driver == null && !string.IsNullOrEmpty(dsn) ? FindDsn(dsn) : null;
            if (found != null)
            {
                driver = found.Driver;
                foreach (KeyValuePair<string, string> v in found.Values.Where(v => !values.ContainsKey(v.Key)))
                {
                    values[v.Key] = v.Value;
                }
            }
            string family = Family(driver);
            string server = Get(values, "Server", "Servername", "Host", "Address", "HostName");
            string port = Get(values, "Port");
            database = database ?? Get(values, "Database", "Initial Catalog");
            integrated = integrated || IsTrue(Get(values, "Trusted_Connection")) || IsTrue(Get(values, "Integrated Security"));
            string described = "ODBC " + (string.IsNullOrEmpty(dsn) ? "connection" : "data source " + dsn) + (driver != null ? " (" + driver + ")" : string.Empty);

            DatabaseTarget target = null;
            switch (family)
            {
                case "sqlserver" when server != null: target = SqlServer(server + (port != null && server.IndexOf(',') < 0 ? "," + port : string.Empty), database, integrated); break;
                case "postgresql" when server != null: target = PostgreSql(server, port, database); break;
                case "mysql" when server != null:
                case "mariadb" when server != null: target = MySql(server, port, database, family == "mariadb"); break;
                case "oracle" when (server ?? Get(values, "Dbq", "ServerName")) != null: target = Oracle(Get(values, "Dbq", "ServerName") ?? server); break;
                case "access":
                case "excel":
                case "text":
                case "dbase":
                    string file = Get(values, "Dbq", "DefaultDir");
                    if (file != null)
                    {
                        target = AccessFile(family, file);
                    }
                    break;
                case "db2": target = Db2(server, database, described); break;
            }
            if (target != null)
            {
                target.Source = described;
                return target;
            }

            // An ODBC data source of the same name, as Crystal reads it; its SQL is the database's when the driver says which.
            var odbc = new DatabaseTarget
            {
                Provider = "ODBC", ConnectString = string.IsNullOrEmpty(dsn) && connectionString != null ? Strip(connectionString) : "Dsn=" + dsn + (string.IsNullOrEmpty(database) ? string.Empty : ";Database=" + database),
                Name = string.IsNullOrEmpty(dsn) ? database ?? "DataSource1" : dsn, Integrated = integrated, Source = described,
                Dialect = family == "mysql" || family == "mariadb" ? SqlDialect.MySql : family == "postgresql" ? SqlDialect.PostgreSql : family == "oracle" ? SqlDialect.Oracle
                    : family == "sqlserver" ? SqlDialect.SqlServer : family == "access" || family == "excel" || family == "text" || family == "dbase" ? SqlDialect.Access
                    : family == "db2" ? SqlDialect.Db2 : SqlDialect.Ansi,
            };
            if (found == null && driver == null)
            {
                odbc.Approximation = "ODBC data source " + dsn + " is not defined on this machine, so its database could not be identified: the RDL reads the DSN of the same name " +
                                     "(it must exist on the Bold Reports server), with ANSI SQL (\"quoted\" names)";
            }
            return odbc;
        }

        static DatabaseTarget FromOleDb(string provider, string server, string database, string port, string extended, bool integrated)
        {
            string family = Family(provider);
            if (provider.Length == 0 || family == "sqlserver")
            {
                DatabaseTarget sql = SqlServer(server, database, integrated);
                sql.Source = "OLE DB (" + (provider.Length > 0 ? provider : "SQL Server") + ")";
                return sql;
            }
            DatabaseTarget target;
            if (provider.StartsWith("MSDASQL", StringComparison.OrdinalIgnoreCase))
            {
                // The OLE DB provider for ODBC: Data Source is the DSN.
                return FromOdbc(null, server, database, integrated);
            }
            // The Access engine's provider (Jet, ACE) reads Excel workbooks, text (CSV) folders and dBASE folders too: the
            // extended properties say which ("Excel 12.0", "text;HDR=Yes;FMT=Delimited", "dBASE IV").
            if (family == "access")
            {
                family = Regex.IsMatch(extended, @"(?i)\bexcel\b") ? "excel" : Regex.IsMatch(extended, @"(?i)^\s*text\b") ? "text"
                    : Regex.IsMatch(extended, @"(?i)\bdbase\b") ? "dbase" : family;
            }
            switch (family)
            {
                case "oracle": target = Oracle(server); break;
                case "postgresql": target = PostgreSql(server, port, database); break;
                case "mysql":
                case "mariadb": target = MySql(server, port, database, family == "mariadb"); break;
                case "access":
                case "excel":
                case "text":
                case "dbase": target = AccessFile(family, server); break;
                case "db2": target = Db2(server, database, "OLE DB (" + provider + ")"); break;
                default:
                    target = new DatabaseTarget
                    {
                        Provider = "OLEDB", ConnectString = "Provider=" + provider + ";Data Source=" + server + (string.IsNullOrEmpty(database) ? string.Empty : ";Initial Catalog=" + database),
                        Name = server, Integrated = integrated,
                    };
                    break;
            }
            target.Source = target.Source ?? "OLE DB (" + provider + ")";
            return target;
        }

        static DatabaseTarget FromJdbc(string url, string database)
        {
            Match m = Regex.Match(url, @"^jdbc:(?<sub>[a-z0-9]+):(?<rest>.*)$", RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                return null;
            }
            string sub = m.Groups["sub"].Value.ToLowerInvariant();
            string rest = m.Groups["rest"].Value;
            // //host[:port][,host2...]/database[?options]
            Match hostDb = Regex.Match(rest, @"^//(?<host>[^/:?;,]+)(:(?<port>\d+))?[^/]*?(/(?<db>[^?;/]*))?");
            string host = hostDb.Success ? hostDb.Groups["host"].Value : null;
            string port = hostDb.Success && hostDb.Groups["port"].Success ? hostDb.Groups["port"].Value : null;
            string db = hostDb.Success && hostDb.Groups["db"].Success && hostDb.Groups["db"].Value.Length > 0 ? hostDb.Groups["db"].Value : database;
            switch (sub)
            {
                case "postgresql":
                case "pgsql":
                case "redshift":
                    if (host == null && rest.Length > 0 && !rest.StartsWith("/", StringComparison.Ordinal))
                    {
                        // jdbc:postgresql:database means localhost.
                        return PostgreSql("localhost", null, rest.Split('?')[0]);
                    }
                    return host == null ? null : PostgreSql(host, port, db);
                case "mysql":
                case "mariadb":
                    return host == null ? null : MySql(host, port, db, sub == "mariadb");
                case "sqlserver":
                {
                    // jdbc:sqlserver://host[\instance][:port];databaseName=db;integratedSecurity=true
                    Match s = Regex.Match(rest, @"^//(?<host>[^;:]*)(:(?<port>\d+))?(?<props>.*)$");
                    Dictionary<string, string> props = Pairs(s.Groups["props"].Value);
                    string name = s.Groups["host"].Value + (s.Groups["port"].Success ? "," + s.Groups["port"].Value : string.Empty);
                    return SqlServer(name, Get(props, "databaseName", "database") ?? database, IsTrue(Get(props, "integratedSecurity")));
                }
                case "jtds":
                {
                    Match s = Regex.Match(rest, @"^sqlserver://(?<host>[^/:;]+)(:(?<port>\d+))?(/(?<db>[^;]*))?", RegexOptions.IgnoreCase);
                    return s.Success ? SqlServer(s.Groups["host"].Value + (s.Groups["port"].Success ? "," + s.Groups["port"].Value : string.Empty),
                        s.Groups["db"].Success ? s.Groups["db"].Value : database, false) : null;
                }
                case "oracle":
                {
                    // jdbc:oracle:thin:@//host:port/service, @host:port/service, @host:port:SID, @(DESCRIPTION=...), @tns_alias
                    int at = rest.IndexOf('@');
                    if (at < 0)
                    {
                        return null;
                    }
                    string target = rest.Substring(at + 1).TrimStart('/');
                    Match sid = Regex.Match(target, @"^(?<host>[^:/]+):(?<port>\d+):(?<sid>[^:/?]+)$");
                    return Oracle(sid.Success
                        ? "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=" + sid.Groups["host"].Value + ")(PORT=" + sid.Groups["port"].Value + "))(CONNECT_DATA=(SID=" + sid.Groups["sid"].Value + ")))"
                        : target);
                }
                case "db2":
                    return host == null ? null : Db2(host + (port != null ? ":" + port : string.Empty), db, "JDBC (" + url + ")");
                default:
                    return null;
            }
        }

        static DatabaseTarget SqlServer(string server, string database, bool integrated) => new DatabaseTarget
        {
            Provider = "SQL", ConnectString = "Data Source=" + server + ";Initial Catalog=" + (database ?? string.Empty), Name = server, Integrated = integrated, Dialect = SqlDialect.SqlServer,
        };

        // Bold Reports' PostgreSQL and MySQL data extensions read Npgsql and MySqlConnector connection strings.
        static DatabaseTarget PostgreSql(string host, string port, string database) => new DatabaseTarget
        {
            Provider = "PostgreSQL", ConnectString = "Server=" + host + (port != null ? ";Port=" + port : string.Empty) + (string.IsNullOrEmpty(database) ? string.Empty : ";Database=" + database),
            Name = host, Dialect = SqlDialect.PostgreSql,
        };

        static DatabaseTarget MySql(string host, string port, string database, bool maria) => new DatabaseTarget
        {
            Provider = maria ? "MariaDB" : "MySQL",
            ConnectString = "Server=" + host + (port != null ? ";Port=" + port : string.Empty) + (string.IsNullOrEmpty(database) ? string.Empty : ";Database=" + database),
            Name = host, Dialect = SqlDialect.MySql,
        };

        // Bold Reports' Oracle data extension (ODP.NET): a TNS name, host:port/service or a connect descriptor.
        static DatabaseTarget Oracle(string dataSource) => new DatabaseTarget
        {
            Provider = "Oracle", ConnectString = "Data Source=" + dataSource, Name = dataSource, Dialect = SqlDialect.Oracle,
        };

        /// <summary>An Access database, Excel workbook, text or dBASE folder, read by the Access database engine's ODBC drivers.</summary>
        static DatabaseTarget AccessFile(string kind, string file)
        {
            string family = Family(kind) ?? Family(Path.GetExtension(file ?? string.Empty) is string e && e.Length > 0 ? "*" + e : null) ?? "access";
            string driver = family == "excel" ? ExcelDriver : family == "text" ? TextDriver : family == "dbase" ? DBaseDriver : AccessDriver;
            // A folder of text or dBASE files is the database; one file of them names its folder.
            bool folder = family == "text" || family == "dbase";
            string location = folder && Path.HasExtension(file ?? string.Empty) ? Path.GetDirectoryName(file) : file;
            var target = new DatabaseTarget
            {
                Provider = "ODBC", ConnectString = "Driver={" + driver + "};" + (folder ? "DefaultDir=" : "Dbq=") + location, Name = Path.GetFileNameWithoutExtension(file ?? string.Empty), FileData = true,
                Dialect = SqlDialect.Access, DataFile = folder || string.IsNullOrEmpty(location) ? null : location,
                DataFolder = folder && !string.IsNullOrEmpty(location) ? location : null,
            };
            if (kind.IndexOf("Paradox", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                target.Approximation = "Paradox tables have no 64-bit ODBC driver; the RDL names the Access driver, which cannot read them";
            }
            return target;
        }

        static DatabaseTarget Db2(string server, string database, string source)
        {
            // host:port is two keys for IBM's driver.
            Match hostPort = Regex.Match(server ?? string.Empty, @"^(?<host>[^:]+):(?<port>\d+)$");
            return new DatabaseTarget
            {
                Provider = "ODBC",
                ConnectString = "Driver={IBM DB2 ODBC DRIVER};Database=" + database + ";Hostname=" + (hostPort.Success ? hostPort.Groups["host"].Value + ";Port=" + hostPort.Groups["port"].Value : server),
                Name = database ?? server, Source = source, Dialect = SqlDialect.Db2,
                Approximation = "Bold Reports has no DB2 data provider: the RDL reads DB2 through IBM's ODBC driver, which must be installed on the Bold Reports server",
            };
        }

        /// <summary>Crystal data sources that no RDL data provider reads (described for the ledger), or null.</summary>
        static string NoEquivalentDriver(string dll)
        {
            if (dll.Contains("odata")) return "OData service";
            if (dll.Contains("javabeans")) return "Java beans";
            if (dll.Contains("crdb_com")) return "COM data provider";
            if (dll.Contains("p2soutlk")) return "Outlook folders";
            if (dll.Contains("p2smsiis") || dll.Contains("p2swblg")) return "web server log";
            if (dll.Contains("filesystem")) return "file system";
            if (dll.Contains("psenterprise")) return "PeopleSoft";
            if (dll.Contains("opensql") || dll.Contains("infoset") || dll.Contains("dsl_bw")) return "SAP";
            if (dll.Contains("dsl_relational") || dll.Contains("crdb_query")) return "BusinessObjects universe";
            if (dll.Contains("crdb_ods")) return "SAP operational data store";
            if (dll.Contains("crdb_pc")) return "SAP pool and cluster tables";
            return null;
        }

        /// <summary>key=value; pairs of a connection string (values in {braces} kept whole).</summary>
        static Dictionary<string, string> Pairs(string text)
        {
            var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(text ?? string.Empty, @"(?<key>[^;=]+?)\s*=\s*(?<value>\{[^}]*\}|[^;]*)"))
            {
                string key = m.Groups["key"].Value.Trim();
                string value = m.Groups["value"].Value.Trim().Trim('{', '}');
                if (key.Length > 0 && !pairs.ContainsKey(key))
                {
                    pairs[key] = value;
                }
            }
            return pairs;
        }

        static string Get(Dictionary<string, string> values, params string[] keys) =>
            keys.Select(k => values.TryGetValue(k, out string v) && v.Length > 0 ? v : null).FirstOrDefault(v => v != null);

        /// <summary>A connection string without its credentials (Crystal never stores the password; the user is prompted).</summary>
        static string Strip(string connectionString) =>
            Regex.Replace(connectionString, @"(?i)(^|;)\s*(pwd|password|uid|user id|user)\s*=[^;]*", string.Empty).Trim(';');
    }

    /// <summary>An ODBC data source name defined on this machine: its driver and settings (server, port, database...).</summary>
    internal sealed class OdbcDataSource
    {
        public string Driver;
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The user or system DSN of that name (64-bit, then 32-bit), or null.</summary>
        public static OdbcDataSource Find(string dsn)
        {
            if (string.IsNullOrEmpty(dsn))
            {
                return null;
            }
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                        using (RegistryKey names = root.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\ODBC Data Sources"))
                        using (RegistryKey settings = root.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\" + dsn))
                        {
                            string driver = names?.GetValue(dsn) as string;
                            if (driver == null && settings == null)
                            {
                                continue;
                            }
                            var found = new OdbcDataSource { Driver = driver };
                            foreach (string name in settings?.GetValueNames() ?? new string[0])
                            {
                                // Passwords are never read.
                                if (!Regex.IsMatch(name, "(?i)^(pwd|password)$") && settings.GetValue(name) is string value)
                                {
                                    found.Values[name] = value;
                                }
                            }
                            found.Driver = found.Driver ?? (found.Values.TryGetValue("Driver", out string path) ? path : null);
                            return found;
                        }
                    }
                    catch (Exception)
                    {
                        // An unreadable registry view: try the next.
                    }
                }
            }
            return null;
        }
    }
}
