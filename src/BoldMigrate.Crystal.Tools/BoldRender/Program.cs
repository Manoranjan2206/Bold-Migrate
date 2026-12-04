using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;

namespace BoldReports.Convertor.CrystalReportToSSRS.BoldRender
{
    /// <summary>
    /// Renders an RDL report with Bold Reports' report writer (engine 5.3) to PDF or HTML and writes the processing
    /// errors to a JSON file. Data:
    ///   sample  three sample rows for every dataset (text "Sample n"); subreports read the same rows from a constant
    ///           SELECT on SQL Server LocalDB, as the writer cannot be handed a subreport's data
    ///   digits  the same with digit text ("1234567890123456"), for formulas that read numbers out of text
    ///   live    the report's own data sources (SQL sources without credentials use Windows authentication)
    ///   saved   the records saved in the .rpt (CrystalPreview --saved-data) for the main report, sample rows for
    ///           subreports
    ///   csv     the CSV data the Studio prepared (--csv folder), loaded into a per-report LocalDB sandbox named in _database.txt:
    ///           the main report and its subreports read their tables from there
    /// Parameters without a default value get a sample value of their type. The Bold license comes from a license file
    /// (.env with BOLD_LICENSE_KEY, or the old JSON file with LicenseKey, IsOfflineKey) or the BOLD_LICENSE_KEY environment variable; the key is never printed.
    /// </summary>
    internal static class Program
    {
        const string Usage = "Usage: BoldRender <report.rdl> <out.pdf|out.html> [--json <result.json>] [--data sample|digits|live|saved|csv] [--saved <rows.xml>] [--csv <folder>] [--param <name>=<value>]... [--license <file>] [--work <folder>]\n" +
                             "The license key comes from --license (a Bold license file) or the BOLD_LICENSE_KEY environment variable.";

        // Bold Reports' WPF engine: the Report Designer's install folder (BOLD_REPORTS_DESIGNER_DIR overrides it).
        static readonly string Designer = Environment.GetEnvironmentVariable("BOLD_REPORTS_DESIGNER_DIR") is string dir && dir.Length > 0 ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Bold Reports", "Report Designer");
        static readonly XNamespace Rd = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";
        static string _data = "sample";
        static string _saved;
        static string _csv;
        static string _stage;
        static readonly Dictionary<string, string> Given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine(Usage);
                return 1;
            }
            // BoldRender runs only when its host starts it: the host hands it the Bold Reports license key after probing
            // it. A license is recommended but not required, so the host also sets BOLDMIGRATE_ALLOW_UNLICENSED when it
            // has chosen to run on without one. (An environment variable rather than a switch because --raster is
            // matched on an exact argument count, which an extra switch would break.) Run on its own with neither set,
            // it stops and says what is missing.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY"))
                && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLDMIGRATE_ALLOW_UNLICENSED"))
                && !args.Contains("--license"))
            {
                Console.Error.WriteLine("BoldRender is run by its host, which needs a Bold Reports license key (BOLD_LICENSE_KEY) or BOLDMIGRATE_ALLOW_UNLICENSED=1 to render unlicensed.");
                return 3;
            }
            // --raster <file.pdf> <prefix> <pages>: the first pages of a PDF as <prefix>-p1.png ... (the snapshots the
            // console compares). Here, not in the console: Windows.Data.Pdf needs a package an old-style project cannot use.
            if (args[0] == "--raster" && args.Length == 4)
            {
                PdfRaster.Render(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture), out int pages);
                Console.WriteLine("pages " + pages.ToString(CultureInfo.InvariantCulture));
                Console.Out.Flush();
                // shortcut: after Windows.Data.Pdf has run, a normal exit never finishes (measured: the process stays with one
                // thread, WaitForExit times out), so the raster mode ends at once; the PNGs are closed by now. Revisit when
                // the hang's cause in the WinRT teardown is known.
                TerminateProcess(GetCurrentProcess(), 0);
                return 0;
            }
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string file = Path.Combine(Designer, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            string rdl = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
            string json = null, license = null, work = null;
            for (int i = 2; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--json": json = args[++i]; break;
                    case "--data": _data = args[++i].ToLowerInvariant(); break;
                    case "--license": license = args[++i]; break;
                    case "--work": work = args[++i]; break;
                    case "--saved": _saved = args[++i]; break;
                    case "--csv": _csv = args[++i]; break;
                    case "--stage": _stage = Path.GetFullPath(args[++i]); break;
                    case "--param":
                        string pair = args[++i];
                        int equals = pair.IndexOf('=');
                        if (equals > 0)
                        {
                            Given[pair.Substring(0, equals)] = pair.Substring(equals + 1);
                        }
                        break;
                }
            }
            work = Path.GetFullPath(work ?? Path.Combine(Path.GetDirectoryName(output), "render-work"));
            var result = new Result { Report = rdl, File = output, Data = _data };
            var clock = Stopwatch.StartNew();
            try
            {
                result.License = RegisterLicense(license);
                Render(rdl, output, work, result);
            }
            catch (Exception ex)
            {
                result.Errors.Add(new RenderError { Message = Flatten(ex), Detail = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() });
            }
            // The WPF writer fails to colour map shapes by a colour rule (Bold's own Sales Analysis map does too) but still
            // draws the map: a limitation of this engine, not an error of the report. Kept as a note.
            List<RenderError> mapColours = result.Errors.Where(e => (e.Detail ?? string.Empty).Contains("ReportingMap.GetShapeColorMapping")).ToList();
            if (mapColours.Count > 0)
            {
                result.Errors.RemoveAll(e => mapColours.Contains(e));
                result.Notes.Add("Bold Reports' WPF writer cannot colour a map's shapes by a colour rule (" + mapColours.Count + " messages); the map is drawn without its colours. The Bold Reports viewer and designer are not affected.");
            }
            result.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
            result.Bytes = File.Exists(output) ? new FileInfo(output).Length : 0;
            result.Ok = result.Errors.Count == 0 && (_stage != null || result.Bytes > 0);
            if (json != null)
            {
                File.WriteAllText(json, JsonConvert.SerializeObject(result, Formatting.Indented));
            }
            Console.WriteLine((result.Ok ? "ok" : "errors " + result.Errors.Count) + ": " + output + " (" + result.Bytes + " bytes, " + result.Seconds + "s)");
            foreach (RenderError error in result.Errors.Take(5))
            {
                Console.WriteLine("   " + Shorten(error.Message, 400));
            }
            return result.Ok ? 0 : 2;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);

        sealed class Result
        {
            public bool Ok;
            public string Report;
            public string File;
            public string Data;
            public string License;
            public long Bytes;
            public double Seconds;
            public List<RenderError> Errors = new List<RenderError>();
            public List<string> Notes = new List<string>();
        }

        sealed class RenderError
        {
            public string Message;
            public string Detail;
            public string Code;
        }

        // The key from the license file, else from BOLD_LICENSE_KEY (BOLD_LICENSE_OFFLINE=0 for online validation).
        static string RegisterLicense(string file)
        {
            string key;
            bool offline;
            if (!string.IsNullOrEmpty(file))
            {
                if (!File.Exists(file))
                {
                    return "license file not found";
                }
                string text = File.ReadAllText(file);
                // A .env file (BOLD_LICENSE_KEY=..., BOLD_LICENSE_OFFLINE=true) or the old JSON license file (LicenseKey, IsOfflineKey).
                Match env = Regex.Match(text, @"^[ \t]*(?:export[ \t]+)?BOLD_LICENSE_KEY[ \t]*=[ \t]*[""']?([^""'\r\n#]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                Match match = env.Success ? env : Regex.Match(text, "\"LicenseKey\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
                key = match.Success ? match.Groups[1].Value.Trim() : null;
                // An absent BOLD_LICENSE_OFFLINE means offline, exactly as the environment variable is
                // read below. Online validation is a network round-trip on every launch of this
                // program, and one report's expression bisection launches it many times over.
                offline = env.Success
                    ? !Regex.IsMatch(text, @"^[ \t]*(?:export[ \t]+)?BOLD_LICENSE_OFFLINE[ \t]*=[ \t]*[""']?(false|no|0)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)
                    : !Regex.IsMatch(text, "\"IsOfflineKey\"\\s*:\\s*false", RegexOptions.IgnoreCase);
            }
            else
            {
                key = Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY")?.Trim();
                offline = Environment.GetEnvironmentVariable("BOLD_LICENSE_OFFLINE") != "0";
            }
            if (string.IsNullOrEmpty(key))
            {
                return "no license key";
            }
            MethodInfo register = typeof(Bold.Licensing.BoldLicenseProvider).GetMethods()
                .First(m => m.Name == "RegisterLicense" && m.GetParameters().Length >= 2 && m.GetParameters()[0].ParameterType == typeof(string));
            var arguments = new List<object> { key, offline };
            while (arguments.Count < register.GetParameters().Length)
            {
                arguments.Add(null);
            }
            register.Invoke(null, arguments.ToArray());
            return "registered";
        }

        static readonly System.Xml.XmlReaderSettings SafeXmlSettings = new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null
        };

        static XDocument LoadRdlSafe(string path, LoadOptions options = LoadOptions.None)
        {
            using (var fs = File.OpenRead(path))
            using (var reader = System.Xml.XmlReader.Create(fs, SafeXmlSettings))
            {
                return XDocument.Load(reader, options);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Render(string rdlPath, string output, string work, Result result)
        {
            var format = output.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? BoldReports.Writer.WriterFormat.HTML : BoldReports.Writer.WriterFormat.PDF;
            XDocument doc = LoadRdlSafe(rdlPath, LoadOptions.PreserveWhitespace);
            XNamespace ns = doc.Root.Name.Namespace;
            bool hasSubreports = doc.Root.Descendants(ns + "ReportName").Any(e => ResolveSubreport(e.Value, Path.GetDirectoryName(rdlPath)) != null);

            if (_stage != null)
            {
                // --stage <folder>: writes the report and its subreports with the data sources of the chosen mode
                // (each referring to the others by full path) for the Report Viewer to open; nothing is rendered.
                Directory.CreateDirectory(_stage);
                StageSubreports(doc, Path.GetDirectoryName(rdlPath), _stage, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                if (_data == "live")
                {
                    WindowsAuthentication(doc);
                }
                else if (_data == "csv")
                {
                    PreviewDatabase(doc);
                }
                else
                {
                    SampleDataSources(doc);
                }
                doc.Save(Path.Combine(_stage, Path.GetFileName(rdlPath)));
                return;
            }

            // A subreport is named by the full path of its RDL file (or a name next to the parent). The report renders
            // from a folder of copies when the copies must differ (sample rows for subreports, Windows authentication
            // for live data); each copy is referenced by its own full path.
            if (hasSubreports || _data == "live" || _data == "csv")
            {
                // A short folder name: the copies keep their long report names, and the full paths must stay within
                // Windows' 260-character limit.
                string folder = Path.Combine(work, "s");
                Directory.CreateDirectory(folder);
                StageSubreports(doc, Path.GetDirectoryName(rdlPath), folder, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                if (_data == "live")
                {
                    WindowsAuthentication(doc);
                }
                else if (_data == "csv")
                {
                    PreviewDatabase(doc);
                }
                rdlPath = Path.Combine(folder, Path.GetFileName(rdlPath));
                doc.Save(rdlPath);
            }

            using var writer = new BoldReports.Writer.ReportWriter(rdlPath);
            writer.ReportProcessingMode = BoldReports.Writer.ProcessingMode.Local;
            writer.ReportError += (s, e) => result.Errors.Add(ErrorOf(e));
            writer.ReportErrorOccurred += (s, e) => result.Errors.Add(ErrorOf(e));
            // The writer finds the subreports next to the report. Loading them with LoadSubreport as well makes it lose
            // the main report's data: a data region of the main report then prints no rows at all.
            if (_data == "saved")
            {
                foreach (DataTable table in SavedData(doc, _saved))
                {
                    writer.DataSources.Add(new BoldReports.Windows.ReportDataSource(table.TableName, table));
                }
            }
            else if (_data != "live" && _data != "csv")
            {
                foreach (DataTable table in SampleData(doc))
                {
                    writer.DataSources.Add(new BoldReports.Windows.ReportDataSource(table.TableName, table));
                }
            }
            if (_data == "live")
            {
                List<BoldReports.Windows.DataSourceCredentials> credentials = Credentials(doc);
                if (credentials.Count > 0)
                {
                    writer.SetDataSourceCredentials(credentials);
                }
            }
            var parameters = SampleParameters(doc).ToList();
            if (parameters.Count > 0)
            {
                writer.SetParameters(parameters);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            // The engine writes timings ("Grouping Time : ...") to the console.
            TextWriter console = Console.Out;
            Console.SetOut(TextWriter.Null);
            try
            {
                using (FileStream stream = File.Create(output))
                {
                    writer.Save(stream, format);
                }
            }
            finally
            {
                Console.SetOut(console);
            }
        }

        /// <summary>The RDL file a ReportName refers to: its full path, or a name next to the parent; null when there is none.</summary>
        static string ResolveSubreport(string reportName, string parentFolder)
        {
            string name = (reportName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                return null;
            }
            string path = Path.IsPathRooted(name) ? name : Path.Combine(parentFolder, name);
            foreach (string candidate in new[] { path, path + ".rdl" })
            {
                if (candidate.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            return null;
        }

        /// <summary>
        /// Copies every subreport of <paramref name="doc"/> (and theirs) into <paramref name="folder"/> with the data
        /// of the chosen mode, and points the ReportName of each at its copy.
        /// </summary>
        static void StageSubreports(XDocument doc, string sourceFolder, string folder, Dictionary<string, string> copies)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            foreach (XElement reference in doc.Root.Descendants(ns + "ReportName").ToList())
            {
                string source = ResolveSubreport(reference.Value, sourceFolder);
                if (source == null)
                {
                    continue;
                }
                if (!copies.TryGetValue(source, out string copy))
                {
                    copy = Path.Combine(folder, Path.GetFileName(source));
                    copies[source] = copy;
                    XDocument sub = LoadRdlSafe(source, LoadOptions.PreserveWhitespace);
                    if (_data == "live")
                    {
                        WindowsAuthentication(sub);
                    }
                    else if (_data == "csv")
                    {
                        PreviewDatabase(sub);
                    }
                    else
                    {
                        SampleDataSources(sub);
                    }
                    StageSubreports(sub, Path.GetDirectoryName(source), folder, copies);
                    sub.Save(copy);
                }
                reference.Value = copy;
            }
        }

        static RenderError ErrorOf(object args)
        {
            string Read(string property)
            {
                try
                {
                    return Convert.ToString(args.GetType().GetProperty(property)?.GetValue(args), CultureInfo.InvariantCulture);
                }
                catch
                {
                    return null;
                }
            }
            string message = Read("Message");
            string exception = Read("Exception");
            if (string.IsNullOrWhiteSpace(message))
            {
                message = exception;
            }
            if (string.IsNullOrWhiteSpace(message))
            {
                // The engine's two error events carry different arguments: when neither of the usual properties holds the
                // error, every readable property does (an error is never reported blank).
                message = string.Join("; ", args.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0)
                    .Select(p => (p.Name, Value: Read(p.Name))).Where(p => !string.IsNullOrWhiteSpace(p.Value) && p.Value != args.GetType().FullName)
                    .Select(p => p.Name + ": " + p.Value));
                if (message.Length == 0)
                {
                    message = "an error without a message (" + args.GetType().Name + ")";
                }
            }
            return new RenderError { Message = message?.Trim(), Detail = Read("ErrorDetail")?.Trim(), Code = Read("ErrorCode") };
        }

        static string Flatten(Exception ex)
        {
            var messages = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                messages.Add(e.GetType().Name + ": " + e.Message);
            }
            return string.Join(" <- ", messages);
        }

        static string Shorten(string text, int length) => text == null || text.Length <= length ? text : text.Substring(0, length) + "...";

        /// <summary>
        /// CSV data (--csv: the Studio's 2-data folder, loaded into the per-report LocalDB sandbox named in _database.txt): every data
        /// source reads that database. Tables keep their schema and name (a database name in front is dropped), and
        /// a SQL command or stored procedure reads the table holding its rows (_tables.csv names it).
        /// </summary>
        static bool IsCommand(string kind) => kind.IndexOf("Command", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// The LocalDB sandbox holding this report's CSV data. Each report now gets its own, so the name cannot
        /// be a constant here: PreviewData.Load writes it beside the data it loaded (_database.txt) and this
        /// reads it back. Falling back to the old shared name keeps a hand-made 2-data folder working.
        /// </summary>
        static string PreviewDatabaseName()
        {
            try
            {
                string marker = Path.Combine(_csv, "_database.txt");
                if (File.Exists(marker))
                {
                    string name = File.ReadAllText(marker).Trim();
                    // Only a plain identifier: this value is concatenated into a connection string.
                    if (name.Length > 0 && name.Length <= 128 && name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                    {
                        return name;
                    }
                }
            }
            catch (IOException)
            {
                // Fall through to the legacy name.
            }
            return "RptToRdlPreview";
        }

        static void PreviewDatabase(XDocument doc)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            string database = PreviewDatabaseName();
            foreach (XElement source in doc.Root.Element(ns + "DataSources")?.Elements(ns + "DataSource") ?? Enumerable.Empty<XElement>())
            {
                source.Elements().Where(e => e.Name.LocalName != "DataSourceID").Remove();
                source.Add(new XElement(ns + "ConnectionProperties", new XElement(ns + "DataProvider", "SQL"),
                    new XElement(ns + "ConnectString", @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=" + database + ";Integrated Security=True"),
                    new XElement(ns + "IntegratedSecurity", "true")));
            }
            List<List<string>> map = CsvRows(Path.Combine(_csv, "_tables.csv")).Skip(1).Where(r => r.Count >= 7).ToList();
            foreach (XElement query in doc.Root.Descendants(ns + "Query"))
            {
                XElement text = query.Element(ns + "CommandText");
                if (text == null)
                {
                    continue;
                }
                string sql = text.Value;
                if (query.Element(ns + "CommandType")?.Value == "StoredProcedure")
                {
                    string procedure = sql.Split('.').Last().Trim('[', ']', '"', ' ');
                    List<string> row = map.FirstOrDefault(r => r[2].IndexOf("Procedure", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                               (r[5].Equals(procedure, StringComparison.OrdinalIgnoreCase) || r[1].Equals(procedure, StringComparison.OrdinalIgnoreCase)));
                    if (row != null)
                    {
                        query.Element(ns + "CommandType").Remove();
                        text.Value = "SELECT * FROM [dbo].[" + row[3] + "]";
                    }
                    continue;
                }
                // The extractor names a SQL command's table type Command or CommandTable (by the runtime object it read).
                foreach (List<string> row in map.Where(r => IsCommand(r[2])))
                {
                    // A command joined with other tables is a derived table "(...) "Alias"".
                    string marker = ") \"" + row[1] + "\"";
                    int end = sql.IndexOf(marker, StringComparison.Ordinal);
                    if (end > 0)
                    {
                        int depth = 0, start = -1;
                        for (int i = end; i >= 0; i--)
                        {
                            if (sql[i] == ')') depth++;
                            else if (sql[i] == '(' && --depth == 0)
                            {
                                start = i;
                                break;
                            }
                        }
                        if (start >= 0)
                        {
                            sql = sql.Substring(0, start) + "(SELECT * FROM [dbo].[" + row[3] + "])" + sql.Substring(end + 1);
                        }
                    }
                    else if (Normalize(sql) == Normalize(row[6]) || map.Count(r => IsCommand(r[2])) == 1 && !sql.TrimStart().StartsWith("SELECT \"", StringComparison.Ordinal))
                    {
                        sql = "SELECT * FROM [dbo].[" + row[3] + "]";
                        break;
                    }
                }
                // "Database"."Schema"."Table" -> "Schema"."Table" (the tables are loaded into their own schemas).
                sql = Regex.Replace(sql, "\"[^\"]+\"\\.(\"[^\"]+\"\\.\"[^\"]+\")", "$1");
                sql = Regex.Replace(sql, @"\[[^\]]+\]\.(\[[^\]]+\]\.\[[^\]]+\])", "$1");
                // A "public" schema (PostgreSQL's default) cannot be created in SQL Server, where public is a role: its
                // tables are loaded into dbo (PreviewData.Load).
                sql = Regex.Replace(sql, "\"public\"\\.(?=\")", "\"dbo\".", RegexOptions.IgnoreCase);
                sql = Regex.Replace(sql, @"\[public\]\.(?=\[)", "[dbo].", RegexOptions.IgnoreCase);
                text.Value = sql;
            }
        }

        static string Normalize(string sql) => Regex.Replace(Regex.Replace(sql ?? string.Empty, @"\{\?[^{}]+\}|@\w+", "@p"), @"\s+", " ").Trim();

        static List<List<string>> CsvRows(string file)
        {
            string text = File.ReadAllText(file);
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

        /// <summary>
        /// The database logons (RPTTORDL_DB_LOGONS, from the studio's key file: [{"server", "database", "user", "password"}])
        /// for the report's data sources: a logon applies to a data source whose connection string names its server (and
        /// its database, when given); "*" applies to every one. They are handed to the writer, never written to a file.
        /// </summary>
        static List<BoldReports.Windows.DataSourceCredentials> Credentials(XDocument doc)
        {
            var credentials = new List<BoldReports.Windows.DataSourceCredentials>();
            string json = Environment.GetEnvironmentVariable("RPTTORDL_DB_LOGONS");
            List<Dictionary<string, string>> logons = null;
            try
            {
                logons = string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<List<Dictionary<string, string>>>(json)?
                    .Select(l => new Dictionary<string, string>(l, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            catch (JsonException)
            {
                // Not a list of logons: none.
            }
            if (logons == null)
            {
                return credentials;
            }
            string Get(Dictionary<string, string> logon, string key) => logon.TryGetValue(key, out string v) ? v ?? string.Empty : string.Empty;
            XNamespace ns = doc.Root.Name.Namespace;
            foreach (XElement source in doc.Root.Element(ns + "DataSources")?.Elements(ns + "DataSource") ?? Enumerable.Empty<XElement>())
            {
                string connect = source.Descendants(ns + "ConnectString").FirstOrDefault()?.Value ?? string.Empty;
                Dictionary<string, string> logon = logons.FirstOrDefault(l =>
                    (Get(l, "server").Length == 0 || Get(l, "server") == "*" || connect.IndexOf(Get(l, "server"), StringComparison.OrdinalIgnoreCase) >= 0) &&
                    (Get(l, "database").Length == 0 || connect.IndexOf(Get(l, "database"), StringComparison.OrdinalIgnoreCase) >= 0));
                if (logon != null)
                {
                    credentials.Add(new BoldReports.Windows.DataSourceCredentials((string)source.Attribute("Name"), Get(logon, "user"), Get(logon, "password")));
                }
            }
            return credentials;
        }

        /// <summary>SQL data sources without credentials connect with Windows authentication.</summary>
        static void WindowsAuthentication(XDocument doc)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            var logon = new HashSet<string>(Credentials(doc).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            foreach (XElement properties in doc.Root.Descendants(ns + "ConnectionProperties"))
            {
                string provider = properties.Element(ns + "DataProvider")?.Value ?? string.Empty;
                string connect = properties.Element(ns + "ConnectString")?.Value ?? string.Empty;
                // A data source with a database logon keeps it (SQL Server authentication); the others use Windows'.
                if (provider.Equals("SQL", StringComparison.OrdinalIgnoreCase) && connect.IndexOf("User ID", StringComparison.OrdinalIgnoreCase) < 0 &&
                    !logon.Contains((string)properties.Parent.Attribute("Name") ?? string.Empty))
                {
                    properties.Element(ns + "IntegratedSecurity")?.Remove();
                    properties.Element(ns + "Prompt")?.Remove();
                    properties.Add(new XElement(ns + "IntegratedSecurity", "true"));
                }
            }
        }

        /// <summary>Three sample rows for every dataset, with values of each field's type.</summary>
        static IEnumerable<DataTable> SampleData(XDocument doc)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            foreach (XElement dataSet in doc.Root.Descendants(ns + "DataSet"))
            {
#pragma warning disable CA2000 // yielded to the report writer, which reads it until the report is saved
                var table = new DataTable((string)dataSet.Attribute("Name"));
#pragma warning restore CA2000
                foreach (XElement field in dataSet.Element(ns + "Fields")?.Elements(ns + "Field").Where(f => f.Element(ns + "DataField") != null) ?? Enumerable.Empty<XElement>())
                {
                    string column = field.Element(ns + "DataField").Value;
                    if (!table.Columns.Contains(column))
                    {
                        table.Columns.Add(column, ClrType(field.Element(Rd + "TypeName")?.Value));
                    }
                }
                for (int i = 1; i <= 3; i++)
                {
                    DataRow row = table.NewRow();
                    foreach (DataColumn c in table.Columns)
                    {
                        row[c] = c.DataType == typeof(string) && Regex.IsMatch(c.ColumnName, @"(^|[^a-z])country$", RegexOptions.IgnoreCase)
                            ? StandInCountries[(i - 1) % StandInCountries.Length] : Sample(c.DataType, i);
                    }
                    table.Rows.Add(row);
                }
                yield return table;
            }
        }

        /// <summary>
        /// Points a subreport's datasets at the same sample rows as <see cref="SampleData"/>, typed, from a constant
        /// SELECT run on SQL Server LocalDB (nothing is created there).
        /// </summary>
        static void SampleDataSources(XDocument doc)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            XElement sources = doc.Root.Element(ns + "DataSources");
            if (sources == null)
            {
                return;
            }
            sources.ReplaceNodes(new XElement(ns + "DataSource", new XAttribute("Name", "PreviewSample"),
                new XElement(ns + "ConnectionProperties", new XElement(ns + "DataProvider", "SQL"),
                    new XElement(ns + "ConnectString", @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=master;Integrated Security=True"),
                    new XElement(ns + "IntegratedSecurity", "true"))));
            foreach (XElement dataSet in doc.Root.Descendants(ns + "DataSet"))
            {
                var fields = dataSet.Element(ns + "Fields")?.Elements(ns + "Field").Where(f => f.Element(ns + "DataField") != null)
                    .Select(f => new { Column = f.Element(ns + "DataField").Value, Type = ClrType(f.Element(Rd + "TypeName")?.Value) })
                    .GroupBy(f => f.Column, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
                string select = fields == null || fields.Count == 0 ? "SELECT 1 AS [PreviewSample]"
                    : string.Join("\r\nUNION ALL ", Enumerable.Range(1, 3).Select(i => "SELECT " + string.Join(", ", fields.Select(f => (f.Type == typeof(string) && Regex.IsMatch(f.Column, @"(^|[^a-z])country$", RegexOptions.IgnoreCase)
                        ? "CAST(N'" + StandInCountries[(i - 1) % StandInCountries.Length] + "' AS nvarchar(4000))" : SqlValue(f.Type, i)) + " AS [" + f.Column.Replace("]", "]]") + "]"))));
                dataSet.Element(ns + "Query").ReplaceNodes(new XElement(ns + "DataSourceName", "PreviewSample"), new XElement(ns + "CommandText", select));
            }
        }

        static string SqlValue(Type t, int i)
        {
            object v = Sample(t, i);
            if (v == DBNull.Value) return t == typeof(byte[]) ? "CAST(NULL AS varbinary(max))" : "NULL";
            if (t == typeof(string)) return "CAST(N'" + ((string)v).Replace("'", "''") + "' AS nvarchar(4000))";
            if (t == typeof(DateTime)) return "CAST('" + ((DateTime)v).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "' AS datetime2)";
            if (t == typeof(bool)) return "CAST(" + ((bool)v ? 1 : 0) + " AS bit)";
            if (t == typeof(TimeSpan)) return "CAST('" + ((TimeSpan)v).ToString("c", CultureInfo.InvariantCulture) + "' AS time)";
            if (t == typeof(Guid)) return "CAST('" + v + "' AS uniqueidentifier)";
            string n = Convert.ToString(v, CultureInfo.InvariantCulture);
            if (t == typeof(int)) return "CAST(" + n + " AS int)";
            if (t == typeof(short)) return "CAST(" + n + " AS smallint)";
            if (t == typeof(long)) return "CAST(" + n + " AS bigint)";
            if (t == typeof(byte)) return "CAST(" + n + " AS tinyint)";
            if (t == typeof(double)) return "CAST(" + n + " AS float)";
            if (t == typeof(float)) return "CAST(" + n + " AS real)";
            return "CAST(" + n + " AS decimal(19, 4))";
        }

        static Type ClrType(string name)
        {
            Type t = name == null ? null : Type.GetType(name);
            return t ?? typeof(string);
        }

        // Real country names for a country column's stand-in rows: a map matches them to its shapes (the writer fails on a
        // map none of whose values name a country).
        static readonly string[] StandInCountries = { "France", "Germany", "Canada", "Japan", "Brazil", "Australia", "India", "Italy" };

        static object Sample(Type t, int i)
        {
            if (t == typeof(string)) return _data == "digits" ? i + "234567890123456" : "Sample " + i;
            if (t == typeof(DateTime)) return new DateTime(2026, 1, i, 9, 30, 0);
            if (t == typeof(bool)) return i % 2 == 1;
            if (t == typeof(byte[])) return DBNull.Value;
            if (t == typeof(TimeSpan)) return TimeSpan.FromHours(i);
            if (t == typeof(Guid)) return Guid.NewGuid();
            try
            {
                return Convert.ChangeType(i * 10, t, CultureInfo.InvariantCulture);
            }
            catch
            {
                return DBNull.Value;
            }
        }

        /// <summary>
        /// The records saved in the .rpt for every dataset of the main report. An RDL field reads the saved column of
        /// the same name, or of the converter's name for it (table_field when two tables share a field name).
        /// </summary>
        static IEnumerable<DataTable> SavedData(XDocument doc, string path)
        {
            XElement saved = LoadRdlSafe(path).Root;
            var columns = saved.Elements("Column").Select((c, i) => new SavedColumn { Index = i.ToString(CultureInfo.InvariantCulture), Name = (string)c.Attribute("name"), Table = (string)c.Attribute("table") }).ToList();
            List<Dictionary<string, string>> rows = saved.Elements("Row").Select(r => r.Elements("V").ToDictionary(v => (string)v.Attribute("i"), v => v.Value)).ToList();
            XNamespace ns = doc.Root.Name.Namespace;
            foreach (XElement dataSet in doc.Root.Descendants(ns + "DataSet"))
            {
#pragma warning disable CA2000 // yielded to the report writer, which reads it until the report is saved
                var table = new DataTable((string)dataSet.Attribute("Name"));
#pragma warning restore CA2000
                var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                // The table each field is selected from ("Table"."Column" AS "Field", any quoting): two tables saved with a
                // column of the same name (rowguid) are told apart by it; else the dataset's own name is the table's.
                var fromTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string command = dataSet.Element(ns + "Query")?.Element(ns + "CommandText")?.Value ?? string.Empty;
                foreach (Match m in Regex.Matches(command, @"[""\[`]?(?<t>[^""\[\]`.\s,()]+)[""\]`]?\s*\.\s*[""\[`]?(?<c>[^""\[\]`.\s,()]+)[""\]`]?\s+AS\s+[""\[`]?(?<a>[^""\[\]`\s,()]+)[""\]`]?", RegexOptions.IgnoreCase))
                {
                    fromTable[m.Groups["a"].Value] = m.Groups["t"].Value;
                }
                foreach (XElement field in dataSet.Element(ns + "Fields")?.Elements(ns + "Field").Where(f => f.Element(ns + "DataField") != null) ?? Enumerable.Empty<XElement>())
                {
                    string column = field.Element(ns + "DataField").Value;
                    if (table.Columns.Contains(column))
                    {
                        continue;
                    }
                    table.Columns.Add(column, ClrType(field.Element(Rd + "TypeName")?.Value));
                    string owner = fromTable.TryGetValue(column, out string selectedFrom) ? selectedFrom : table.TableName;
                    SavedColumn match = columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase) && string.Equals(c.Table, owner, StringComparison.OrdinalIgnoreCase))
                        ?? columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase))
                        ?? columns.FirstOrDefault(c => string.Equals(Identifier(c.Table + "_" + c.Name), column, StringComparison.OrdinalIgnoreCase) ||
                                                       string.Equals(Identifier(c.Name), column, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        sources[column] = match.Index;
                    }
                }
                foreach (Dictionary<string, string> values in rows)
                {
                    DataRow row = table.NewRow();
                    foreach (DataColumn c in table.Columns)
                    {
                        row[c] = sources.TryGetValue(c.ColumnName, out string index) && values.TryGetValue(index, out string text) ? Typed(text, c.DataType) : DBNull.Value;
                    }
                    table.Rows.Add(row);
                }
                yield return table;
            }
        }

        sealed class SavedColumn
        {
            public string Index, Name, Table;
        }

        static readonly string[] CrystalDateTimes = { "yyyy-M-d'T'H:m:s.FFFFFFF", "yyyy-M-d'T'H:m:s", "yyyy-M-d" };

        static object Typed(string text, Type t)
        {
            try
            {
                if (t == typeof(string)) return text;
                // Crystal's rowset writes dates without leading zeros (2013-11-16T0:0:0.0), which the ISO parser refuses.
                if (t == typeof(DateTime)) return DateTime.TryParseExact(text.Trim(), CrystalDateTimes, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime crystal)
                    ? crystal : DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces);
                if (t == typeof(bool)) return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
                if (t == typeof(TimeSpan)) return TimeSpan.Parse(text, CultureInfo.InvariantCulture);
                if (t == typeof(byte[])) return DBNull.Value;
                return Convert.ChangeType(text, t, CultureInfo.InvariantCulture);
            }
            catch
            {
                return DBNull.Value;
            }
        }

        /// <summary>The converter's name for a field or parameter: letters, digits and _, starting with a letter.</summary>
        static string Identifier(string name)
        {
            string result = new string((name ?? string.Empty).Trim().Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
            return result.Length == 0 || !char.IsLetter(result[0]) ? "F_" + result : result;
        }

        /// <summary>A sample value for every parameter without a default value (the same rule as CrystalPreview).</summary>
        static IEnumerable<BoldReports.Windows.ReportParameter> SampleParameters(XDocument doc)
        {
            XNamespace ns = doc.Root.Name.Namespace;
            foreach (XElement p in doc.Root.Descendants(ns + "ReportParameter"))
            {
                if (Given.TryGetValue((string)p.Attribute("Name"), out string given))
                {
                    yield return new BoldReports.Windows.ReportParameter { Name = (string)p.Attribute("Name"), Values = new List<string> { given } };
                    continue;
                }
                if (p.Element(ns + "DefaultValue") != null)
                {
                    continue;
                }
                string type = p.Element(ns + "DataType")?.Value ?? "String";
                string name = (string)p.Attribute("Name") ?? string.Empty;
                bool from = name.EndsWith("_From", StringComparison.Ordinal), to = name.EndsWith("_To", StringComparison.Ordinal);
                // A Crystal range without a saved value (the converter's Name_From / Name_To pair) gets the wide range
                // CrystalPreview gives it, so both previews select the same rows.
                string value = from || to
                    ? type == "DateTime" ? (from ? "2000-01-01" : "2030-12-31") : type == "Integer" || type == "Float" ? (from ? "-1000000000" : "1000000000") : type == "String" ? (from ? string.Empty : "￿") : "true"
                    : type == "DateTime" ? "2026-01-01" : type == "Boolean" ? "true" : type == "Integer" || type == "Float" ? "1" : "Sample 1";
                yield return new BoldReports.Windows.ReportParameter { Name = (string)p.Attribute("Name"), Values = new List<string> { value } };
            }
        }
    }
}
