using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Data limitations of T-074 B, without the Crystal runtime, on edited copies of the Multidataset fixture (an OLE DB
    /// connection to SQL Server, tables SalesPerson and Person linked on rowguid and BusinessEntityID) and of CrossTab 3
    /// (a report on one SQL command): the report's record limit (ReportOptions.MaxNumOfRecords), SQL expression fields of
    /// a report on a command, and cascading prompts (a dynamic pick list whose values depend on a parent parameter).
    /// Every RDL written must pass the checks before writing (expressions and report code compile, names are unique)
    /// and be read back by Bold Reports' RDL object model without an unknown element or attribute.
    /// </summary>
    public class DataLimitTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        // ----- Fixture edits --------------------------------------------------------------------------------------------

        private static XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);

        private static XElement Own(XElement owner, string key) => owner.Elements("Value").Single(v => (string)v.Attribute("key") == key);

        private static void SetRecordLimit(XElement report, int records) => Own(report.Element("ReportOptions"), "MaxNumOfRecords").Value = records.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private const string PostgreSql = "DRIVER={PostgreSQL Unicode};SERVER=pghost;PORT=5432;DATABASE=sales";

        /// <summary>Puts every table on a database read through ODBC: a DSN-less connection naming its driver.</summary>
        private static void OnOdbc(XElement report, string connectionString)
        {
            foreach (XElement info in report.Descendants("Object").Where(o => (string)o.Attribute("key") == "ConnectionInfo").ToList())
            {
                info.ReplaceWith(new XElement("Object", new XAttribute("key", "ConnectionInfo"),
                    new XElement("Object", new XAttribute("key", "Attributes"),
                        V("Database DLL", "crdb_odbc.dll"),
                        new XElement("Object", new XAttribute("key", "QE_LogonProperties"), V("Connection String", connectionString)),
                        V("QE_ServerDescription", "dbhost"), V("QE_SQLDB", "true")),
                    V("Kind", "crConnectionInfoKindCRQE")));
            }
        }

        /// <summary>Multidataset's SalesPerson table made the stored procedure uspSalesPerson (as MultiDataSetTests does).</summary>
        private static void SalesPersonAsProcedure(XElement report)
        {
            foreach (XElement value in report.Descendants("Value"))
            {
                value.Value = value.Value == "SalesPerson" ? "uspSalesPerson;1" : value.Value.Replace("{SalesPerson.", "{uspSalesPerson;1.");
            }
            XElement procedure = report.Element("DataConnections").Elements("Table").Single(t => Own(t, "Alias").Value == "uspSalesPerson;1");
            Own(procedure, "TableType").Value = "StoredProcedure";
            Own(procedure, "QualifiedName").Value = "AdventureWorks2019.dbo.uspSalesPerson;1";
        }

        private static XElement CommandTable(XElement report) =>
            report.Element("DataConnections").Elements("Table").Single(t => Own(t, "TableType").Value == "CommandTable");

        private const string PlainCommand =
            "SELECT PC.Name AS ProdCat, PS.Name AS SubCat, 2024 AS OrderYear, 'Q1' AS OrderQtr, SOD.LineTotal AS Sales " +
            "FROM Production.ProductCategory PC JOIN Production.ProductSubcategory PS ON PS.ProductCategoryID = PC.ProductCategoryID " +
            "JOIN Sales.SalesOrderDetail SOD ON SOD.ProductID = PS.ProductSubcategoryID";

        private static void AddParameter(XElement report, string name, string browseField, bool multi = false, params string[] prerequisites)
        {
            XElement parameters = report.Element("Parameters");
            if (parameters == null)
            {
                parameters = new XElement("Parameters");
                report.Add(parameters);
            }
            var parameter = new XElement("Parameter", new XAttribute("name", name),
                V("Name", name), V("Type", "crFieldValueTypeStringField"), V("Description", name), V("FormulaForm", "{?" + name + "}"),
                V("Kind", "crFieldKindParameterField"), V("UseCount", "1"), V("AllowMultiValue", multi ? "true" : "false"),
                V("ParameterType", "crParameterFieldTypeReportParameter"), V("AllowNullValue", "false"),
                V("ValueRangeKind", "crParameterValueRangeKindDiscrete"), V("PromptToUser", "true"),
                new XElement("Object", new XAttribute("key", "BrowseField"), V("FormulaForm", browseField)));
            if (prerequisites.Length > 0)
            {
                parameter.Add(new XElement("List", new XAttribute("key", "DirectPrerequisiteParameterNames"), prerequisites.Select(p => new XElement("Value", p))));
            }
            parameters.Add(parameter);
        }

        /// <summary>A SQL expression field Margin on CrossTab 3's command, and a selection that reads it.</summary>
        private static void SqlExpressionOnCommand(XElement report, string commandText)
        {
            if (commandText != null)
            {
                Own(CommandTable(report), "CommandText").Value = commandText;
            }
            XElement formulas = report.Element("Formulas");
            if (formulas == null)
            {
                formulas = new XElement("Formulas");
                report.Add(formulas);
            }
            // Crystal writes the command's columns as "Command"."Col"; an unquoted Command.Col is read the same way.
            formulas.Add(new XElement("SQLExpressionField", new XAttribute("name", "Margin"),
                V("Name", "Margin"), V("FormulaName", "{%Margin}"), V("Kind", "crFieldKindSQLExpressionField"),
                V("ValueType", "crFieldValueTypeNumberField"), V("UseCount", "1"), V("Text", "CASE WHEN Command.SubCat <> 'Command.SubCat' THEN \"Command\".\"Sales\" * 0.25 ELSE 0 END")));
            // A selection that reads the SQL expression: Crystal evaluates {%Margin} per record.
            report.Add(new XElement("RecordSelectionFormula", "{%Margin} > 0"));
        }

        // ----- Mapping and its evidence ---------------------------------------------------------------------------------

        private sealed class Mapped
        {
            public Pipeline Pipeline;
            public XDocument Rdl;
            public List<string[]> Ledger;
        }

        private static Mapped Map(Fixture fixture, Action<XElement> edit)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            edit(xml.Root.Element("MainReport"));
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null);
            pipeline.ConvertXml(copy, fixture.Output, fixture.Name);
            return new Mapped
            {
                Pipeline = pipeline,
                Rdl = XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl")),
                Ledger = File.ReadAllLines(Path.Combine(fixture.Output, fixture.Name + ".mapping.csv"), Encoding.UTF8).Skip(1).Select(CsvRow).ToList(),
            };
        }

        /// <summary>One row of the mapping CSV: report, element, name, property, Crystal value, status, RDL target, note.</summary>
        private static string[] CsvRow(string line)
        {
            var cells = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        quoted = false;
                    }
                    else
                    {
                        cell.Append(c);
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c == ',')
                {
                    cells.Add(cell.ToString());
                    cell.Clear();
                }
                else
                {
                    cell.Append(c);
                }
            }
            cells.Add(cell.ToString());
            return cells.ToArray();
        }

        /// <summary>The ledger row of a property of the main report's element (its name, or empty).</summary>
        private static string[] Row(Mapped mapped, string element, string name, string property) =>
            mapped.Ledger.Single(r => r[0] == "(main)" && r[1] == element && r[2] == name && r[3] == property);

        private static XElement DataSet(Mapped mapped, string name) =>
            mapped.Rdl.Root.Element(Ns + "DataSets").Elements(Ns + "DataSet").Single(d => (string)d.Attribute("Name") == name);

        private static string Command(XElement dataSet) => Regex.Replace(dataSet.Element(Ns + "Query").Element(Ns + "CommandText").Value, @"\s+", " ").Trim();

        private static (string name, string value)[] QueryParameters(XElement dataSet) =>
            dataSet.Element(Ns + "Query").Element(Ns + "QueryParameters")?.Elements(Ns + "QueryParameter")
                .Select(q => ((string)q.Attribute("Name"), q.Element(Ns + "Value").Value)).ToArray() ?? new (string, string)[0];

        private static string[] Fields(XElement dataSet) =>
            dataSet.Element(Ns + "Fields").Elements(Ns + "Field").Select(f => (string)f.Attribute("Name") + "=" + f.Element(Ns + "DataField").Value).ToArray();

        /// <summary>
        /// The checks before writing passed for every RDL (no expression repaired, the report code compiles, names are
        /// unique), and Bold Reports' RDL object model reads each RDL without an unknown element or attribute.
        /// </summary>
        private static void AssertChecksPass(Mapped mapped)
        {
            Assert.NotEmpty(mapped.Pipeline.Results);
            foreach (RdlResult result in mapped.Pipeline.Results)
            {
                Assert.Empty(result.Checks.ExpressionFailures.Select(f => f.Expression + ": " + f.Error));
                Assert.Null(result.Checks.CodeError);
                Assert.Empty(result.Checks.DuplicateNames);
                Assert.Equal(new string[0], BoldDom.Unknown(result.RdlPath));
            }
        }

        /// <summary>
        /// Bold Reports' RDL object model (BoldReports.RDL.DOM.ReportDefinition, the same 15.1.17 assembly the engine validates with), loaded
        /// here, apart from RdlChecks: its load check keeps the first outcome for the process, and other tests pin the
        /// outcome without the assembly.
        /// </summary>
        private static class BoldDom
        {
            private static readonly object Gate = new object();
            private static XmlSerializer _serializer;

            private static XmlSerializer Serializer()
            {
                lock (Gate)
                {
                    if (_serializer == null)
                    {
                        string directory = Path.Combine(RepoPath.ConverterRoot(), "src", "BoldMigrate.Crystal.Assemblies");
                        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                        {
                            string candidate = Path.Combine(directory, new AssemblyName(e.Name).Name + ".dll");
                            return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
                        };
                        Type type = Assembly.LoadFrom(Path.Combine(directory, "BoldReports-15.1.17", "BoldReports.Web.dll")).GetType("BoldReports.RDL.DOM.ReportDefinition", throwOnError: true);
                        _serializer = new XmlSerializer(type, Ns.NamespaceName);
                    }
                    return _serializer;
                }
            }

            /// <summary>The elements and attributes (outside rd: and xmlns) the object model does not know, and any load error.</summary>
            public static string[] Unknown(string rdlPath)
            {
                XmlSerializer serializer = Serializer();
                var unknown = new List<string>();
                XmlElementEventHandler onElement = (s, e) => unknown.Add("element " + e.Element.Name + " (line " + e.LineNumber + ")");
                XmlAttributeEventHandler onAttribute = (s, e) =>
                {
                    if (e.Attr.NamespaceURI != "http://www.w3.org/2000/xmlns/" && e.Attr.NamespaceURI != "http://www.w3.org/2001/XMLSchema-instance")
                    {
                        unknown.Add("attribute " + e.Attr.Name + " (line " + e.LineNumber + ")");
                    }
                };
                lock (Gate)
                {
                    serializer.UnknownElement += onElement;
                    serializer.UnknownAttribute += onAttribute;
                    try
                    {
                        using (XmlReader reader = XmlReader.Create(rdlPath))
                        {
                            serializer.Deserialize(reader);
                        }
                    }
                    catch (InvalidOperationException ex)
                    {
                        unknown.Add("load error: " + (ex.InnerException ?? ex).Message);
                    }
                    finally
                    {
                        serializer.UnknownElement -= onElement;
                        serializer.UnknownAttribute -= onAttribute;
                    }
                }
                return unknown.Where(u => !u.Contains("rd:")).Distinct().ToArray();
            }
        }

        [Fact]
        public void TheBoldObjectModelCheckReportsAnElementItDoesNotKnow()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report => { });
                Assert.Equal(new string[0], BoldDom.Unknown(mapped.Pipeline.Results[0].RdlPath));

                // The check is not vacuous: an element RDL does not have is reported.
                mapped.Rdl.Root.Element(Ns + "DataSets").Element(Ns + "DataSet").Element(Ns + "Query").Add(new XElement(Ns + "RowLimit", "5"));
                string edited = Path.Combine(fixture.Output, "edited", "unknown.rdl");
                mapped.Rdl.Save(edited);
                Assert.Contains(BoldDom.Unknown(edited), u => u.StartsWith("element RowLimit", StringComparison.Ordinal));
            }
        }

        // ----- Record limit ----------------------------------------------------------------------------------------------

        private const string SalesPersonColumns = "\"SalesPerson\".\"TerritoryID\" AS \"TerritoryID\", \"SalesPerson\".\"SalesQuota\" AS \"SalesQuota\", " +
                                                  "\"SalesPerson\".\"SalesLastYear\" AS \"SalesLastYear\"";

        private const string SalesPersonTable = "\"AdventureWorks2019\".\"Sales\".\"SalesPerson\" \"SalesPerson\"";

        [Fact]
        public void ARecordLimitIsATopClauseOnSqlServer()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report => SetRecordLimit(report, 5));

                Assert.Equal("SELECT TOP 5 " + SalesPersonColumns + " FROM " + SalesPersonTable, Command(DataSet(mapped, "SalesPerson")));
                // The other table's dataset is not the report's records.
                Assert.DoesNotContain("TOP", Command(DataSet(mapped, "Person")), StringComparison.Ordinal);
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("5", "Approximated", "DataSet/Query/CommandText (TOP 5)"), (limit[4], limit[5], limit[6]));
                Assert.Equal("the query reads the first 5 rows the database returns; Crystal stops reading after 5 records, in the order the database returns them", limit[7]);
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ARecordLimitIsALimitClauseOnPostgreSql()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    OnOdbc(report, PostgreSql);
                    SetRecordLimit(report, 25);
                });

                Assert.Equal("PostgreSQL", mapped.Rdl.Descendants(Ns + "DataProvider").First().Value);
                Assert.Equal("SELECT " + SalesPersonColumns + " FROM " + SalesPersonTable + " LIMIT 25", Command(DataSet(mapped, "SalesPerson")));
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("Approximated", "DataSet/Query/CommandText (LIMIT 25)"), (limit[5], limit[6]));
                AssertChecksPass(mapped);
            }
        }

        /// <summary>The row limit clause of each SQL dialect the converter knows, and none where the dialect is not known.</summary>
        [Theory]
        [InlineData("DRIVER={MySQL ODBC 8.0 Unicode Driver};SERVER=myhost;DATABASE=sales", "MySQL", "LIMIT 7")]
        [InlineData("DRIVER={MariaDB ODBC 3.1 Driver};SERVER=mariahost;DATABASE=sales", "MariaDB", "LIMIT 7")]
        [InlineData("DRIVER={Oracle in OraClient19Home1};DBQ=orahost/ORCL", "Oracle", "FETCH FIRST 7 ROWS ONLY")]
        [InlineData("DRIVER={IBM DB2 ODBC DRIVER};HOSTNAME=db2host;DATABASE=sales", "ODBC", "FETCH FIRST 7 ROWS ONLY")]
        [InlineData("DRIVER={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=C:\\Data\\sales.accdb", "ODBC", "TOP 7")]
        [InlineData("DRIVER={Acme Relational Driver};SERVER=acmehost;DATABASE=sales", "ODBC", null)]
        public void TheRecordLimitIsWrittenInTheSqlOfTheDatabase(string connection, string provider, string clause)
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    OnOdbc(report, connection);
                    SetRecordLimit(report, 7);
                });

                Assert.Equal(provider, mapped.Rdl.Descendants(Ns + "DataProvider").First().Value);
                string command = Command(DataSet(mapped, "SalesPerson"));
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                if (clause == null)
                {
                    Assert.StartsWith("SELECT " + SalesPersonColumns + " FROM ", command, StringComparison.Ordinal);
                    Assert.DoesNotMatch("TOP|LIMIT|FETCH", command);
                    Assert.Equal(("NoEquivalent", "the database's SQL dialect is not known (ODBC data source), so no row limit clause can be chosen for it"), (limit[5], limit[7]));
                }
                else
                {
                    if (clause.StartsWith("TOP", StringComparison.Ordinal))
                    {
                        Assert.StartsWith("SELECT " + clause + " " + SalesPersonColumns + " FROM ", command, StringComparison.Ordinal);
                    }
                    else
                    {
                        Assert.EndsWith(" " + clause, command, StringComparison.Ordinal);
                    }
                    Assert.Equal(("Approximated", "DataSet/Query/CommandText (" + clause + ")"), (limit[5], limit[6]));
                }
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ARecordLimitStaysNoEquivalentWhenTheSelectionFormulaIsADatasetFilter()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    SetRecordLimit(report, 5);
                    report.Add(new XElement("RecordSelectionFormula", "{SalesPerson.SalesQuota} > 100000"));
                });

                XElement dataSet = DataSet(mapped, "SalesPerson");
                Assert.Equal("=Fields!SalesQuota.Value > 100000", dataSet.Element(Ns + "Filters").Descendants(Ns + "FilterExpression").Single().Value);
                Assert.Equal("SELECT " + SalesPersonColumns + " FROM " + SalesPersonTable, Command(dataSet));
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("NoEquivalent", "the record selection formula is written as a filter of the dataset, applied to the rows the query returns: " +
                                              "a row limit in the query would cut the rows before the selection"), (limit[5], limit[7]));
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ARecordLimitStaysNoEquivalentForAStoredProcedure()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    SalesPersonAsProcedure(report);
                    SetRecordLimit(report, 5);
                });

                Assert.Equal("dbo.uspSalesPerson", Command(DataSet(mapped, "uspSalesPerson")));
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("NoEquivalent", "the report reads a stored procedure, which RDL calls by name: the rows it returns cannot be limited in the query"), (limit[5], limit[7]));
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ARecordLimitOnACommandReadsTheCommandAsADerivedTable()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    Own(CommandTable(report), "CommandText").Value = PlainCommand + ";";
                    SetRecordLimit(report, 10);
                });

                Assert.Equal("SELECT TOP 10 \"Command\".* FROM (" + PlainCommand + ") \"Command\"", Command(DataSet(mapped, "Command")));
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("Approximated", "DataSet/Query/CommandText (TOP 10)"), (limit[5], limit[6]));
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ARecordLimitOnACommandOfSeveralStatementsStaysNoEquivalent()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                // CrossTab 3's own command starts with SET DATEFORMAT mdy: it cannot be read as a derived table.
                Mapped mapped = Map(fixture, report => SetRecordLimit(report, 10));

                Assert.StartsWith("SET DATEFORMAT mdy SELECT", Command(DataSet(mapped, "Command")), StringComparison.Ordinal);
                string[] limit = Row(mapped, "ReportOptions", string.Empty, "MaxNumOfRecords");
                Assert.Equal(("NoEquivalent", "the command cannot be read as a derived table (it does not start with SELECT but with SET), so its rows cannot be limited"), (limit[5], limit[7]));
                AssertChecksPass(mapped);
            }
        }

        // ----- SQL expression on a command -------------------------------------------------------------------------------

        [Fact]
        public void ASqlExpressionOnACommandIsAComputedColumnOfTheCommandAsADerivedTable()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                Mapped mapped = Map(fixture, report => SqlExpressionOnCommand(report, PlainCommand));

                XElement dataSet = DataSet(mapped, "Command");
                // The command's references are pointed at the derived table (quoted); the literal is left as it is.
                Assert.Equal("SELECT \"Command\".*, (CASE WHEN \"Command\".\"SubCat\" <> 'Command.SubCat' THEN \"Command\".\"Sales\" * 0.25 ELSE 0 END) AS \"SQL_Margin\" " +
                             "FROM (" + PlainCommand + ") \"Command\"", Command(dataSet));
                // The command's fields read its columns by name; the SQL expression reads its computed column.
                Assert.Equal(new[] { "ProdCat=ProdCat", "SubCat=SubCat", "OrderYear=OrderYear", "OrderQtr=OrderQtr", "Sales=Sales", "SQL_Margin=SQL_Margin" }, Fields(dataSet));
                Assert.Equal("=Fields!SQL_Margin.Value > 0", dataSet.Element(Ns + "Filters").Descendants(Ns + "FilterExpression").Single().Value);
                string[] text = Row(mapped, "SQLExpressionField", "Margin", "Text");
                Assert.Equal(("Mapped", "DataSet/Query/CommandText", "computed column SQL_Margin of the command, read as the derived table Command"), (text[5], text[6], text[7]));
                Assert.Equal("Mapped", mapped.Ledger.Single(r => r[0] == "(main)" && r[1] == "MainReport" && r[3] == "RecordSelectionFormula")[5]);
                Assert.Empty(mapped.Pipeline.Results[0].FormulaFailures.Select(f => f.Where + ": " + f.Reason));
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ASqlExpressionOnACommandThatIsNotOneSelectStaysNoEquivalent()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                Mapped mapped = Map(fixture, report => SqlExpressionOnCommand(report, null));

                XElement dataSet = DataSet(mapped, "Command");
                Assert.StartsWith("SET DATEFORMAT mdy SELECT", Command(dataSet), StringComparison.Ordinal);
                Assert.DoesNotContain(Fields(dataSet), f => f.StartsWith("SQL_Margin", StringComparison.Ordinal));
                string[] text = Row(mapped, "SQLExpressionField", "Margin", "Text");
                Assert.Equal(("NoEquivalent", "a SQL expression needs a table query; this report reads a command that cannot be read as a derived table: " +
                                              "it does not start with SELECT but with SET"), (text[5], text[7]));
                AssertChecksPass(mapped);
            }
        }

        [Theory]
        [InlineData("SELECT a FROM t", null)]
        [InlineData("  -- the orders\nSELECT a FROM t WHERE b = ';' AND c IN (SELECT c FROM u ORDER BY c);", null)]
        [InlineData("SELECT \"order by\" FROM t /* ORDER BY */", null)]
        [InlineData("WITH x AS (SELECT a FROM t) SELECT a FROM x", "it does not start with SELECT but with WITH")]
        [InlineData("EXEC dbo.usp", "it does not start with SELECT but with EXEC")]
        [InlineData("SELECT a FROM t; SELECT b FROM u", "it holds more than one statement")]
        [InlineData("SELECT a FROM t ORDER BY a", "it orders its rows (ORDER BY), which a derived table does not keep")]
        public void OnlyOneSelectWithoutAFinalOrderIsReadAsADerivedTable(string command, string refusal)
        {
            Assert.Equal(refusal, Mapping.DataMapper.DerivedTableRefusal(command));
        }

        // ----- Cascading prompts -----------------------------------------------------------------------------------------

        private static string[] ParameterNames(Mapped mapped) =>
            mapped.Rdl.Root.Element(Ns + "ReportParameters").Elements(Ns + "ReportParameter").Select(p => (string)p.Attribute("Name")).ToArray();

        private static XElement ReportParameter(Mapped mapped, string name) =>
            mapped.Rdl.Root.Element(Ns + "ReportParameters").Elements(Ns + "ReportParameter").Single(p => (string)p.Attribute("Name") == name);

        private const string PersonTable = "\"AdventureWorks2019\".\"Person\".\"Person\" \"Person\"";

        [Fact]
        public void ACascadingPickListIsFilteredByItsParentParameter()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    AddParameter(report, "PersonType", "{Person.PersonType}");
                    AddParameter(report, "LastName", "{Person.LastName}", false, "PersonType");
                });

                XElement values = DataSet(mapped, "LastName_Values");
                Assert.Equal("SELECT DISTINCT \"Person\".\"LastName\" AS \"Value\" FROM " + PersonTable + " WHERE \"Person\".\"PersonType\" = @PersonType ORDER BY 1", Command(values));
                Assert.Equal(new[] { ("@PersonType", "=Parameters!PersonType.Value") }, QueryParameters(values));
                // The parent's own list is not filtered.
                Assert.Empty(QueryParameters(DataSet(mapped, "PersonType_Values")));
                Assert.Equal(new[] { "PersonType", "LastName" }, ParameterNames(mapped));
                Assert.Equal("True", ReportParameter(mapped, "PersonType").Element(Ns + "UsedInQuery").Value);
                Assert.Equal("LastName_Values", ReportParameter(mapped, "LastName").Descendants(Ns + "DataSetName").Single().Value);
                string[] prerequisite = Row(mapped, "Parameter", "LastName", "DirectPrerequisiteParameterNames[0]");
                Assert.Equal(("PersonType", "Mapped", "DataSet[LastName_Values]/Query/QueryParameters/QueryParameter (=Parameters!PersonType.Value)",
                              "parent PersonType, listed first: the list of values of LastName keeps the rows where \"Person\".\"PersonType\" = the value of PersonType"),
                             (prerequisite[4], prerequisite[5], prerequisite[6], prerequisite[7]));
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ACascadingPickListOnAnotherTableJoinsItAsCrystalsLinksDoAndAMultiValueParentIsAnInList()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    // Listed child first: RDL evaluates a list of values from the parameters before it, so the parent moves up.
                    AddParameter(report, "LastName", "{Person.LastName}", false, "{?Territory}");
                    AddParameter(report, "Territory", "{SalesPerson.TerritoryID}", true);
                });

                XElement values = DataSet(mapped, "LastName_Values");
                Assert.Equal("SELECT DISTINCT \"Person\".\"LastName\" AS \"Value\" FROM " + PersonTable + " " +
                             "INNER JOIN " + SalesPersonTable + " ON \"SalesPerson\".\"rowguid\" = \"Person\".\"rowguid\" " +
                             "AND \"SalesPerson\".\"BusinessEntityID\" = \"Person\".\"BusinessEntityID\" " +
                             "WHERE \"SalesPerson\".\"TerritoryID\" IN (@Territory) ORDER BY 1", Command(values));
                Assert.Equal(new[] { ("@Territory", "=Parameters!Territory.Value") }, QueryParameters(values));
                Assert.Equal(new[] { "Territory", "LastName" }, ParameterNames(mapped));
                Assert.Equal("true", ReportParameter(mapped, "Territory").Element(Ns + "MultiValue").Value);
                Assert.Equal("Mapped", Row(mapped, "Parameter", "LastName", "DirectPrerequisiteParameterNames[0]")[5]);
                AssertChecksPass(mapped);
            }
        }

        [Fact]
        public void ACascadingPromptWhoseParentHasNoDatabaseListIsListedAfterItUnfiltered()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                Mapped mapped = Map(fixture, report =>
                {
                    AddParameter(report, "PersonType", "{Person.PersonType}");
                    report.Element("Parameters").Elements("Parameter").Single().Elements("Object").Single(o => (string)o.Attribute("key") == "BrowseField").Remove();
                    AddParameter(report, "LastName", "{Person.LastName}", false, "PersonType");
                });

                Assert.Empty(QueryParameters(DataSet(mapped, "LastName_Values")));
                Assert.Equal(new[] { "PersonType", "LastName" }, ParameterNames(mapped));
                string[] prerequisite = Row(mapped, "Parameter", "LastName", "DirectPrerequisiteParameterNames[0]");
                Assert.Equal(("Approximated", "listed after parent PersonType; the list of values of LastName is not filtered by it: " +
                                              "parent PersonType has no list of values read from a database field, so the column its value selects is not known"),
                             (prerequisite[5], prerequisite[7]));
                AssertChecksPass(mapped);
            }
        }
    }
}
