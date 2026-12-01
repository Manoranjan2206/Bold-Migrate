using System;
using System.Collections.Generic;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Tables of the report's data model: every field the report defines (database, formula, SQL expression,
    /// parameter, running total, summary, group name, group, sort, table link, selection formulas) and every
    /// data connection (tables, commands, datasets and their connection attributes).
    /// </summary>
    internal static class DataModelTables
    {
        public static readonly string[] FieldColumns =
        {
            "Report", "Category", "Table", "Name", "FormulaName", "ValueType", "Text", "Details",
        };

        public static readonly string[] ConnectionColumns =
        {
            "Report", "Source", "Table", "Alias", "TableType", "DriverDll", "ConnectionType", "Server", "Database",
            "User", "CommandText", "Details",
        };

        // Engine (ReportDocument) collections and the category each row is filed under.
        static readonly (string Category, string Path)[] FieldCollections =
        {
            ("Formula", "DataDefinition.FormulaFields"),
            ("SQLExpression", "DataDefinition.SQLExpressionFields"),
            ("Parameter", "DataDefinition.ParameterFields"),
            ("RunningTotal", "DataDefinition.RunningTotalFields"),
            ("Summary", "DataDefinition.SummaryFields"),
            ("GroupName", "DataDefinition.GroupNameFields"),
            ("Group", "DataDefinition.Groups"),
            ("Sort", "DataDefinition.SortFields"),
            ("TableLink", "Database.Links"),
        };

        static readonly string[] SelectionFormulas =
        {
            "RecordSelectionFormula", "GroupSelectionFormula", "SavedRecordSelectionFormula", "SavedGroupSelectionFormula",
        };

        // Crystal database drivers by QE_DatabaseDLL; the connection type is inferred from the driver name.
        static readonly Dictionary<string, string> DriverTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["crdb_adoplus.dll"] = "ADO.NET (DataSet / XML)",
            ["crdb_ado.dll"] = "OLE DB (ADO)",
            ["crdb_odbc.dll"] = "ODBC (RDO)",
            ["crdb_oracle.dll"] = "Oracle Server",
            ["crdb_xml.dll"] = "XML and Web Services",
            ["crdb_dao.dll"] = "Access / Excel (DAO)",
            ["crdb_fielddef.dll"] = "Field Definitions (TTX)",
            ["crdb_jdbc.dll"] = "JDBC (JNDI)",
            ["crdb_javabeans.dll"] = "Java Beans",
        };

        public static void WriteFields(CsvWriter csv, object document, string report, List<string> errors)
        {
            foreach (object table in Items(document, "Database.Tables", report, errors))
            {
                string tableName = First(table, "Name");
                foreach (object field in Items(table, "Fields", report, errors))
                {
                    csv.WriteRow(FieldRow(report, "DatabaseField", tableName, field));
                }
            }

            foreach ((string category, string path) in FieldCollections)
            {
                foreach (object item in Items(document, path, report, errors))
                {
                    csv.WriteRow(FieldRow(report, category, "", item));
                }
            }

            foreach (string formula in SelectionFormulas)
            {
                if (Reflect.TryGet(Get(document, "DataDefinition"), formula, out object text) && text is string value && value.Length > 0)
                {
                    csv.WriteRow(report, formula, "", formula, "", "", value, "");
                }
            }
        }

        static string[] FieldRow(string report, string category, string table, object item)
        {
            string details = Scalars.Join(Scalars.Flatten(item, 2, "Name", "ParameterFieldName", "FormulaName", "ValueType", "Text"));
            return new[]
            {
                report, category, table,
                First(item, "Name", "ParameterFieldName"),
                First(item, "FormulaName"),
                First(item, "ValueType", "ParameterValueKind"),
                First(item, "Text"),
                details,
            };
        }

        public static void WriteEngineConnections(CsvWriter csv, object document, string report, List<string> errors)
        {
            foreach (object connection in Items(document, "DataSourceConnections", report, errors))
            {
                csv.WriteRow(
                    report, "Engine.DataSourceConnections", "", "", "", "", First(connection, "Type"),
                    First(connection, "ServerName"), First(connection, "DatabaseName"), First(connection, "UserID"), "",
                    Scalars.Join(Scalars.Flatten(connection, 2, "ServerName", "DatabaseName", "UserID", "Type")));
            }

            foreach (object table in Items(document, "Database.Tables", report, errors))
            {
                object connection = Get(table, "LogOnInfo.ConnectionInfo");
                var details = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Location", First(table, "Location")) };
                details.AddRange(Scalars.Flatten(connection, 2, "ServerName", "DatabaseName", "UserID"));
                csv.WriteRow(
                    report, "Engine.Database.Tables", First(table, "Name"), "", table.GetType().Name, "", First(connection, "Type"),
                    First(connection, "ServerName"), First(connection, "DatabaseName"), First(connection, "UserID"), "",
                    Scalars.Join(details));
            }
        }

        /// <summary>RAS tables carry the full connection attributes, including QE_DatabaseDLL and QE_LogonProperties.</summary>
        public static void WriteReportAppServerConnections(CsvWriter csv, object client, string report, List<string> errors)
        {
            foreach (object table in Items(client, "DataDefController.Database.Tables", report, errors))
            {
                object connection = Get(table, "ConnectionInfo");
                List<KeyValuePair<string, string>> attributes = Scalars.Flatten(connection, 3);
                string driver = Attribute(attributes, "Database DLL", "QE_DatabaseDLL");
                csv.WriteRow(
                    report, "RAS.Database.Tables",
                    First(table, "Name"), First(table, "Alias"),
                    ShortTypeName(Reflect.TypeNameOf(table)),
                    driver,
                    DriverTypes.TryGetValue(driver, out string type) ? type : Attribute(attributes, "QE_DatabaseType"),
                    Attribute(attributes, "QE_ServerDescription", "Data Source", "Server", "Server Name", "File Path"),
                    Attribute(attributes, "Initial Catalog", "Database", "Database Name"),
                    First(connection, "UserName"),
                    First(table, "CommandText"),
                    Scalars.Join(attributes));
            }
        }

        /// <summary>
        /// The SQL Server each RAS table reads (null for a table of another kind of database), for
        /// <see cref="DatabaseProbe.NoneAnswers"/>; empty when the tables cannot be read.
        /// </summary>
        public static List<string> ReportAppServerSqlServers(object client)
        {
            var servers = new List<string>();
            foreach (object table in Items(client, "DataDefController.Database.Tables", MainReport, new List<string>()))
            {
                List<KeyValuePair<string, string>> attributes = Scalars.Flatten(Get(table, "ConnectionInfo"), 3);
                var logon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> pair in attributes)
                {
                    logon[pair.Key] = pair.Value;
                }
                servers.Add(DatabaseProbe.SqlServer(logon));
            }
            return servers;
        }

        const string MainReport = "(main)";

        /// <summary>First value whose flattened key ends with one of the names (the bags nest, e.g. QE_LogonProperties.Data Source).</summary>
        static string Attribute(List<KeyValuePair<string, string>> attributes, params string[] names)
        {
            foreach (string name in names)
            {
                foreach (KeyValuePair<string, string> pair in attributes)
                {
                    if ((pair.Key == name || pair.Key.EndsWith("." + name, StringComparison.Ordinal)) && pair.Value.Length > 0)
                    {
                        return pair.Value;
                    }
                }
            }
            return "";
        }

        static string ShortTypeName(string typeName)
        {
            string first = typeName.Split(new[] { " + " }, StringSplitOptions.None)[0];
            return first.Substring(first.LastIndexOf('.') + 1);
        }

        static IEnumerable<object> Items(object root, string path, string report, List<string> errors)
        {
            object collection;
            try
            {
                collection = Reflect.GetPath(root, path);
            }
            catch (Exception ex)
            {
                errors.Add($"{report}: {path}: {ObjectDumper.Describe(ex)}");
                return Enumerable.Empty<object>();
            }
            try
            {
                return Reflect.Items(collection).ToList();
            }
            catch (Exception ex)
            {
                errors.Add($"{report}: {path}: {ObjectDumper.Describe(ex)}");
                return Enumerable.Empty<object>();
            }
        }

        static object Get(object root, string path)
        {
            try
            {
                return root == null ? null : Reflect.GetPath(root, path);
            }
            catch
            {
                return null;
            }
        }

        static string First(object target, params string[] names)
        {
            foreach (string name in names)
            {
                if (target != null && Reflect.TryGet(target, name, out object value) && value != null)
                {
                    return Scalars.IsRedacted(name) ? "<redacted>" : Scalars.Format(Scalars.IsScalar(value) ? value : Reflect.TypeNameOf(value));
                }
            }
            return "";
        }
    }
}
