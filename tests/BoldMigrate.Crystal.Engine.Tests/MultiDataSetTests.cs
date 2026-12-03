using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal tables as named RDL datasets (T-072), without the Crystal runtime. The fixture is the extraction of the
    /// user's Multidataset.rpt (server and user names replaced): one OLE DB connection to AdventureWorks2019, tables
    /// SalesPerson and Person, one link SalesPerson -> Person on rowguid and BusinessEntityID; the layout uses
    /// SalesPerson.TerritoryID, SalesQuota and SalesLastYear. The other shapes (unlinked groups, a second connection, a
    /// stored procedure, a pick list, a name clash) are edited copies of it.
    /// </summary>
    public class MultiDataSetTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "Multidataset";

        private const string SalesPersonJoin =
            "FROM \"AdventureWorks2019\".\"Sales\".\"SalesPerson\" \"SalesPerson\" " +
            "INNER JOIN \"AdventureWorks2019\".\"Person\".\"Person\" \"Person\" ON \"SalesPerson\".\"rowguid\" = \"Person\".\"rowguid\" " +
            "AND \"SalesPerson\".\"BusinessEntityID\" = \"Person\".\"BusinessEntityID\"";

        private static readonly string[] PersonColumns =
        {
            "BusinessEntityID", "PersonType", "NameStyle", "Title", "FirstName", "MiddleName", "LastName", "Suffix", "EmailPromotion",
            "AdditionalContactInfo", "Demographics", "rowguid", "ModifiedDate",
        };

        private static XDocument Rdl(Fixture fixture, string file = Name) => XDocument.Load(Path.Combine(fixture.Output, file + ".rdl"));

        private static List<XElement> DataSets(XDocument rdl) => rdl.Root.Element(Ns + "DataSets").Elements(Ns + "DataSet").ToList();

        private static XElement DataSet(XDocument rdl, string name) => DataSets(rdl).Single(d => (string)d.Attribute("Name") == name);

        private static string[] Names(IEnumerable<XElement> elements) => elements.Select(e => (string)e.Attribute("Name")).ToArray();

        private static string Command(XElement dataSet) => Regex.Replace(dataSet.Element(Ns + "Query").Element(Ns + "CommandText").Value, @"\s+", " ").Trim();

        private static string Source(XElement dataSet) => dataSet.Element(Ns + "Query").Element(Ns + "DataSourceName").Value;

        private static string[] Fields(XElement dataSet) => Names(dataSet.Element(Ns + "Fields").Elements(Ns + "Field"));

        /// <summary>The datasets the report's data regions and scoped aggregates read.</summary>
        private static string[] ReadDataSets(XDocument rdl) => rdl.Descendants(Ns + "DataSetName").Where(e => e.Parent.Name != Ns + "DataSetReference").Select(e => e.Value).Distinct().ToArray();

        private static string Select(string table, IEnumerable<string> columns, Func<string, string> rdlName = null) =>
            "SELECT " + string.Join(", ", columns.Select(c => "\"" + table + "\".\"" + c + "\" AS \"" + (rdlName ?? (n => n))(c) + "\""));

        private static string[] Ledger(Fixture fixture) => File.ReadAllLines(Path.Combine(fixture.Output, Name + ".mapping.csv"));

        private static XElement MainReport(XDocument xml) => xml.Root.Element("MainReport");

        private static XElement Table(XDocument xml, string alias) =>
            MainReport(xml).Element("DataConnections").Elements("Table").Single(t => Own(t, "Alias").Value == alias);

        private static XElement Own(XElement owner, string key) => owner.Elements("Value").Single(v => (string)v.Attribute("key") == key);

        private static XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);

        /// <summary>Maps an edited copy of the fixture's extraction.</summary>
        private static Pipeline MapEdited(Fixture fixture, Action<XDocument> edit)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            edit(xml);
            string copy = Path.Combine(fixture.Output, "edited", Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null);
            pipeline.ConvertXml(copy, fixture.Output, Name);
            return pipeline;
        }

        /// <summary>Adds a copy of the Person table (its 13 fields) under another alias and qualified name.</summary>
        private static void AddTable(XDocument xml, string alias, string qualified)
        {
            var copy = new XElement(Table(xml, "Person"));
            copy.SetAttributeValue("name", alias);
            Own(copy, "Alias").Value = alias;
            Own(copy, "Name").Value = alias;
            Own(copy, "QualifiedName").Value = qualified;
            foreach (XElement value in copy.Descendants("Value").Where(v => (string)v.Attribute("key") == "TableAlias"))
                value.Value = alias;
            foreach (XElement value in copy.Descendants("Value").Where(v => (string)v.Attribute("key") == "FormulaForm"))
                value.Value = value.Value.Replace("{Person.", "{" + alias + ".");
            MainReport(xml).Element("DataConnections").Add(copy);
        }

        /// <summary>Makes the report use a field of a table (its UseCount, as when an item or formula reads it).</summary>
        private static void UseField(XDocument xml, string alias, string field) =>
            Table(xml, alias).Elements("List").Single(l => (string)l.Attribute("key") == "DataFields").Elements("Item")
                .Single(i => Own(i, "Name").Value == field).Elements("Value").Single(v => (string)v.Attribute("key") == "UseCount").Value = "1";

        private static void AddLink(XDocument xml, string source, string target, string field) =>
            MainReport(xml).Element("TableLinks").Add(new XElement("TableLink", V("SourceTableAlias", source), V("TargetTableAlias", target),
                new XElement("List", new XAttribute("key", "SourceFieldNames"), new XElement("Value", field)),
                new XElement("List", new XAttribute("key", "TargetFieldNames"), new XElement("Value", field)),
                V("JoinType", "crTableJoinTypeEqualJoin")));

        /// <summary>Puts the Person table on another server and database.</summary>
        private static void PersonOnAnotherConnection(XDocument xml)
        {
            XElement info = Table(xml, "Person").Elements("Object").Single(o => (string)o.Attribute("key") == "ConnectionInfo");
            foreach (XElement value in info.Descendants("Value"))
            {
                switch ((string)value.Attribute("key"))
                {
                    case "Data Source":
                    case "QE_ServerDescription":
                        value.Value = "OTHERHOST";
                        break;
                    case "Initial Catalog":
                    case "QE_DatabaseName":
                        value.Value = "People";
                        break;
                }
            }
        }

        // ----- The user's report ---------------------------------------------------------------------------------------

        [Fact]
        public void TheReportDatasetReadsOnlyTheTableWhoseFieldsTheReportUsesAndSelectsOnlyTheUsedColumns()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture);

                Assert.Equal(new[] { "SalesPerson", "Person" }, Names(DataSets(rdl)));
                XElement salesPerson = DataSet(rdl, "SalesPerson");
                Assert.Equal(new[] { "TerritoryID", "SalesQuota", "SalesLastYear" }, Fields(salesPerson));
                // The report uses no field of Person: Crystal leaves it out of its query (the link is not enforced), so
                // the inner join would only drop SalesPerson rows Crystal prints.
                Assert.Equal(Select("SalesPerson", new[] { "TerritoryID", "SalesQuota", "SalesLastYear" }) + " FROM \"AdventureWorks2019\".\"Sales\".\"SalesPerson\" \"SalesPerson\"",
                             Command(salesPerson));
                // Bonus has UseCount 0 and is named only by its own table definition.
                Assert.DoesNotContain("Bonus", Command(salesPerson));
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),TableLink,,TargetTableAlias,Person,NotApplicable,,link to a table the report uses no field of", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void ALinkedTableTheReportReadsIsJoinedOnBothConditions()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml => UseField(xml, "Person", "LastName"));
                string command = Command(DataSet(Rdl(fixture), "SalesPerson"));

                Assert.Equal(Select("SalesPerson", new[] { "TerritoryID", "SalesQuota", "SalesLastYear" }) + ", \"Person\".\"LastName\" AS \"LastName\" " + SalesPersonJoin, command);
                Assert.DoesNotContain(Ledger(fixture), l => l.StartsWith("(main),TableLink,", StringComparison.Ordinal) && l.Contains(",NotApplicable,"));
            }
        }

        [Fact]
        public void EveryDataRegionAndScopedAggregateReadsTheReportDataset()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture);

                Assert.Equal(new[] { "SalesPerson" }, ReadDataSets(rdl));
                Assert.Equal("SalesPerson", (string)rdl.Descendants(Ns + "Tablix").Single().Element(Ns + "DataSetName"));
                Assert.DoesNotContain("Main", rdl.Root.ToString());
            }
        }

        [Fact]
        public void TheOtherTableHasItsOwnDatasetListingEveryColumnWhenTheReportUsesNone()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture);

                XElement person = DataSet(rdl, "Person");
                Assert.Equal(PersonColumns, Fields(person));
                Assert.Equal(Select("Person", PersonColumns) + " FROM \"AdventureWorks2019\".\"Person\".\"Person\" \"Person\"", Command(person));
                // One connection: one data source, read by both datasets.
                XElement source = rdl.Root.Element(Ns + "DataSources").Elements(Ns + "DataSource").Single();
                Assert.Equal("SQLHOST_INSTANCE01", (string)source.Attribute("Name"));
                Assert.All(DataSets(rdl), d => Assert.Equal("SQLHOST_INSTANCE01", Source(d)));
            }
        }

        [Fact]
        public void TheLedgerNamesEachTablesDataset()
        {
            using (var fixture = new Fixture(Name))
            {
                fixture.Map();
                string[] ledger = Ledger(fixture);

                Assert.Contains(ledger, l => l.StartsWith("(main),Table,SalesPerson,Alias,SalesPerson,Mapped,DataSet/@Name,\"SalesPerson: the report's dataset", StringComparison.Ordinal));
                Assert.Contains(ledger, l => l.StartsWith("(main),Table,Person,Alias,Person,Mapped,DataSet/@Name,\"Person: its own dataset, read by no data region", StringComparison.Ordinal));
                Assert.Contains(ledger, l => l.StartsWith("(main),Table,SalesPerson,DataFields[3]/Name,Bonus,NotApplicable,", StringComparison.Ordinal));
                Assert.Contains(ledger, l => l.StartsWith("(main),Table,SalesPerson,DataFields[1]/Name,TerritoryID,Mapped,DataSet/Fields/Field/DataField", StringComparison.Ordinal));
                Assert.Equal(PersonColumns.Length, ledger.Count(l => Regex.IsMatch(l, @"^\(main\),Table,Person,DataFields\[\d+\]/Name,") &&
                                                                       l.Contains(",Mapped,DataSet/Fields/Field,\"column of dataset Person, which lists every column")));
                Assert.DoesNotContain(ledger, l => l.Contains(",Unmapped,"));
            }
        }

        // ----- Other shapes --------------------------------------------------------------------------------------------

        [Fact]
        public void AnUnlinkedGroupGetsItsOwnJoinedDatasetAndTheReportDatasetStillCombinesItByACrossJoin()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    AddTable(xml, "SalesTerritory", "AdventureWorks2019.Sales.SalesTerritory");
                    AddTable(xml, "CountryRegion", "AdventureWorks2019.Person.CountryRegion");
                    AddLink(xml, "SalesTerritory", "CountryRegion", "rowguid");
                    // Tables the report reads: Crystal leaves out of its query a table none of whose fields it uses.
                    UseField(xml, "Person", "LastName");
                    UseField(xml, "SalesTerritory", "Title");
                    UseField(xml, "CountryRegion", "Title");
                });
                XDocument rdl = Rdl(fixture);

                Assert.Equal(new[] { "SalesPerson", "Person", "SalesTerritory", "CountryRegion" }, Names(DataSets(rdl)));
                Assert.Equal(new[] { "SalesPerson" }, ReadDataSets(rdl));
                // The report's rows stay Crystal's: every combination of the two groups. Columns the groups share are
                // named by their table.
                string groupJoin = "\"AdventureWorks2019\".\"Sales\".\"SalesTerritory\" \"SalesTerritory\" INNER JOIN \"AdventureWorks2019\".\"Person\".\"CountryRegion\" \"CountryRegion\" " +
                                   "ON \"SalesTerritory\".\"rowguid\" = \"CountryRegion\".\"rowguid\"";
                string groupColumns = "\"SalesTerritory\".\"Title\" AS \"SalesTerritory_Title\", \"CountryRegion\".\"Title\" AS \"CountryRegion_Title\"";
                Assert.Equal(Select("SalesPerson", new[] { "TerritoryID", "SalesQuota", "SalesLastYear" }) + ", \"Person\".\"LastName\" AS \"LastName\", " + groupColumns + " " +
                             SalesPersonJoin + " CROSS JOIN " + groupJoin,
                             Command(DataSet(rdl, "SalesPerson")));
                // The group's own dataset joins the group alone and selects its used columns.
                XElement territory = DataSet(rdl, "SalesTerritory");
                Assert.Equal("SELECT " + groupColumns + " FROM " + groupJoin, Command(territory));
                Assert.Equal(new[] { "SalesTerritory_Title", "CountryRegion_Title" }, Fields(territory));
                Assert.Equal(Select("CountryRegion", new[] { "Title" }) + " FROM \"AdventureWorks2019\".\"Person\".\"CountryRegion\" \"CountryRegion\"", Command(DataSet(rdl, "CountryRegion")));
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),Table,SalesTerritory,Alias,SalesTerritory,Mapped,DataSet/@Name,", StringComparison.Ordinal) &&
                                                      l.Contains("by a CROSS JOIN, as Crystal combines unlinked tables"));
            }
        }

        [Fact]
        public void AnUnlinkedTableTheReportUsesNoFieldOfIsNotCrossJoined()
        {
            using (var fixture = new Fixture(Name))
            {
                // Crystal leaves the table out of its query: a CROSS JOIN would repeat every row once per row of it.
                MapEdited(fixture, xml => AddTable(xml, "SalesTerritory", "AdventureWorks2019.Sales.SalesTerritory"));
                XDocument rdl = Rdl(fixture);

                string command = Command(DataSet(rdl, "SalesPerson"));
                Assert.DoesNotContain("CROSS JOIN", command, StringComparison.Ordinal);
                Assert.DoesNotContain("SalesTerritory", command, StringComparison.Ordinal);
                Assert.Contains("SalesTerritory", Names(DataSets(rdl)));
                Assert.Equal(new[] { "SalesPerson" }, ReadDataSets(rdl));
            }
        }

        [Fact]
        public void ATableOnAnotherConnectionHasItsOwnDataSourceAndTheReportDatasetStillJoinsIt()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    PersonOnAnotherConnection(xml);
                    UseField(xml, "Person", "LastName");
                });
                XDocument rdl = Rdl(fixture);

                XElement[] sources = rdl.Root.Element(Ns + "DataSources").Elements(Ns + "DataSource").ToArray();
                Assert.Equal(new[] { "SQLHOST_INSTANCE01", "OTHERHOST" }, Names(sources));
                Assert.Equal("Data Source=OTHERHOST;Initial Catalog=People", sources[1].Descendants(Ns + "ConnectString").Single().Value);
                Assert.Equal("SQLHOST_INSTANCE01", Source(DataSet(rdl, "SalesPerson")));
                Assert.Equal("OTHERHOST", Source(DataSet(rdl, "Person")));
                Assert.EndsWith(SalesPersonJoin, Command(DataSet(rdl, "SalesPerson")));
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),Table,Person,ConnectionInfo/Attributes/QE_ServerDescription,OTHERHOST,Approximated,DataSource,", StringComparison.Ordinal) &&
                                                      l.Contains("data source OTHERHOST, read by its own dataset"));
            }
        }

        [Fact]
        public void APickListReadsItsTablesDataSource()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    PersonOnAnotherConnection(xml);
                    MainReport(xml).Add(new XElement("Parameters", new XElement("Parameter", new XAttribute("name", "LastName"),
                        V("Name", "LastName"), V("Type", "crFieldValueTypeStringField"), V("FormulaForm", "{?LastName}"),
                        V("ParameterType", "crParameterFieldTypeReportParameter"), V("ValueRangeKind", "crParameterValueRangeKindDiscrete"),
                        new XElement("Object", new XAttribute("key", "BrowseField"), V("FormulaForm", "{Person.LastName}")))));
                });
                XDocument rdl = Rdl(fixture);

                XElement values = DataSet(rdl, "LastName_Values");
                Assert.Equal("OTHERHOST", Source(values));
                Assert.Equal("SELECT DISTINCT \"Person\".\"LastName\" AS \"Value\" FROM \"AdventureWorks2019\".\"Person\".\"Person\" \"Person\" ORDER BY 1", Command(values));
                Assert.Equal("LastName_Values", rdl.Descendants(Ns + "DataSetReference").Single().Element(Ns + "DataSetName").Value);
            }
        }

        [Fact]
        public void AStoredProcedureDatasetIsNamedByTheProcedureWithoutItsNumber()
        {
            using (var fixture = new Fixture(Name))
            {
                MapEdited(fixture, xml =>
                {
                    foreach (XElement value in xml.Descendants("Value"))
                    {
                        value.Value = value.Value == "SalesPerson" ? "uspSalesPerson;1" : value.Value.Replace("{SalesPerson.", "{uspSalesPerson;1.");
                    }
                    XElement procedure = Table(xml, "uspSalesPerson;1");
                    Own(procedure, "TableType").Value = "StoredProcedure";
                    Own(procedure, "QualifiedName").Value = "AdventureWorks2019.dbo.uspSalesPerson;1";
                });
                XDocument rdl = Rdl(fixture);

                Assert.Equal(new[] { "uspSalesPerson", "Person" }, Names(DataSets(rdl)));
                XElement procedureData = DataSet(rdl, "uspSalesPerson");
                Assert.Equal("StoredProcedure", procedureData.Element(Ns + "Query").Element(Ns + "CommandType").Value);
                Assert.Equal("dbo.uspSalesPerson", Command(procedureData));
                Assert.Equal(new[] { "uspSalesPerson" }, ReadDataSets(rdl));
                Assert.Equal(Select("Person", PersonColumns) + " FROM \"AdventureWorks2019\".\"Person\".\"Person\" \"Person\"", Command(DataSet(rdl, "Person")));
            }
        }

        [Fact]
        public void ACommandDatasetIsNamedByItsAlias()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                fixture.Map();
                XDocument rdl = Rdl(fixture, "CrossTab 3");

                Assert.Equal(new[] { "Command" }, Names(DataSets(rdl)));
                Assert.Equal(new[] { "Command" }, ReadDataSets(rdl));
            }
        }

        [Fact]
        public void DatasetNamesAreValidIdentifiersAndNoOtherObjectTakesThem()
        {
            using (var fixture = new Fixture(Name))
            {
                Pipeline pipeline = MapEdited(fixture, xml =>
                {
                    foreach (XElement value in xml.Descendants("Value"))
                    {
                        value.Value = value.Value == "Person" && (string)value.Attribute("key") != "Name" ? "Report Data" : value.Value.Replace("{Person.", "{Report Data.");
                    }
                });
                XDocument rdl = Rdl(fixture);

                Assert.Equal(new[] { "SalesPerson", "Report_Data" }, Names(DataSets(rdl)));
                // The data table would be Report_Data: the dataset took the name first.
                Assert.Equal("Report_Data_2", (string)rdl.Descendants(Ns + "Tablix").Single().Attribute("Name"));
                Assert.Empty(pipeline.Results.Single().Checks.DuplicateNames);
                // The table's own name is quoted in the query.
                Assert.Contains("\"Report Data\".\"rowguid\"", Command(DataSet(rdl, "Report_Data")));
            }
        }

        [Fact]
        public void SubreportsNameTheirDatasetsTheSameWay()
        {
            using (var fixture = new Fixture("G10 Subreports"))
            {
                fixture.Map();

                Assert.Equal(new[] { "Orders", "Customers" }, Names(DataSets(Rdl(fixture, "CountrySummary"))));
                Assert.Equal(new[] { "Orders" }, Names(DataSets(Rdl(fixture, "CustomerOrders"))));
                Assert.Equal(new[] { "Products", "Categories" }, Names(DataSets(Rdl(fixture, "Products"))));
                Assert.Equal(new[] { "Orders" }, ReadDataSets(Rdl(fixture, "CountrySummary")));
                Assert.Equal(new[] { "Products" }, ReadDataSets(Rdl(fixture, "Products")));
            }
        }
    }
}
