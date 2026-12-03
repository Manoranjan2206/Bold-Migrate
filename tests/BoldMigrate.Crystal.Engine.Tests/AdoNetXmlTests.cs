using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal's ADO.NET (XML) driver on a data set written with its schema (DataSet.WriteXml with WriteSchema, often saved
    /// as .xsd, as the customer's BOL_w_PC_Count.rpt reads it): Bold Reports' XML data source reads the nested elements
    /// through one element path. A schema without rows leaves the data to the application (ApplicationData). The fixture is
    /// Multidataset (SalesPerson linked to Person) with its connection made ADO.NET (XML) and a document nesting Person in
    /// SalesPerson.
    /// </summary>
    public sealed class AdoNetXmlTests : IDisposable
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Designed = @"C:\temp\XSDs\Designed.xsd";

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-adoxml-" + Guid.NewGuid().ToString("N"));

        public AdoNetXmlTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, true);

        /// <summary>A data set document: an inline schema, then SalesPerson rows each holding one Person.</summary>
        private string DataSetDocument(string name, bool rows = true)
        {
            string schema = "<xs:schema id=\"NewDataSet\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"SalesPerson\"><xs:complexType><xs:sequence>" +
                            "<xs:element name=\"TerritoryID\" type=\"xs:int\" /></xs:sequence></xs:complexType></xs:element></xs:schema>";
            string data = !rows ? string.Empty : string.Concat(Enumerable.Range(1, 3).Select(i =>
                "<SalesPerson><TerritoryID>" + i + "</TerritoryID><SalesQuota>100</SalesQuota><SalesLastYear>5</SalesLastYear><Bonus>1</Bonus><rowguid>g" + i + "</rowguid>" +
                "<Person><LastName>Last" + i + "</LastName><ROWGUID>p" + i + "</ROWGUID></Person></SalesPerson>"));
            string path = Path.Combine(_folder, name);
            File.WriteAllText(path, "<NewDataSet>" + schema + data + "</NewDataSet>");
            return path;
        }

        private static XElement AdoNetConnection(string file)
        {
            XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);
            return new XElement("Object", new XAttribute("key", "ConnectionInfo"),
                new XElement("Object", new XAttribute("key", "Attributes"),
                    V("Database DLL", "crdb_adoplus.dll"), V("QE_DatabaseType", "ADO.NET (XML)"),
                    new XElement("Object", new XAttribute("key", "QE_LogonProperties"), V("File Path ", file)),
                    V("QE_ServerDescription", "NewDataSet")));
        }

        /// <summary>Maps the Multidataset fixture read through ADO.NET (XML) from <paramref name="file"/>.</summary>
        private XDocument Map(Fixture fixture, string file, string selection = null, bool personKey = false, string usedSalesPersonField = null)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            foreach (XElement info in xml.Descendants("Object").Where(o => (string)o.Attribute("key") == "ConnectionInfo").ToList())
            {
                info.ReplaceWith(AdoNetConnection(file));
            }
            foreach (XElement name in xml.Descendants("Value").Where(v => (string)v.Attribute("key") == "QualifiedName").ToList())
            {
                name.Value = name.Value.Split('.').Last();
            }
            XElement Table(string alias) => xml.Descendants("Table").Single(t => t.Elements("Value").Any(v => (string)v.Attribute("key") == "Alias" && v.Value == alias));
            XElement Field(string alias, string name) => Table(alias).Descendants("Item").Single(i => i.Elements("Value").Any(v => (string)v.Attribute("key") == "Name" && v.Value == name));
            Field("Person", "LastName").Elements("Value").Single(v => (string)v.Attribute("key") == "UseCount").Value = "1";
            if (usedSalesPersonField != null)
            {
                Field("SalesPerson", usedSalesPersonField).Elements("Value").Single(v => (string)v.Attribute("key") == "UseCount").Value = "1";
            }
            if (personKey)
            {
                // The relation key the data set adds to the nested table.
                XElement key = new XElement(Field("Person", "LastName"));
                key.Elements("Value").Single(v => (string)v.Attribute("key") == "Name").Value = "SalesPerson_Id";
                key.Elements("Value").Single(v => (string)v.Attribute("key") == "FormulaForm").Value = "{Person.SalesPerson_Id}";
                key.Elements("Value").Single(v => (string)v.Attribute("key") == "Type").Value = "crFieldValueTypeInt32sField";
                Field("Person", "LastName").Parent.Add(key);
            }
            if (selection != null)
            {
                xml.Root.Element("MainReport").Add(new XElement("RecordSelectionFormula", selection));
            }
            string copy = Path.Combine(fixture.Output, "edited", "Multidataset.report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null) { DataFolders = new[] { _folder } }.ConvertXml(copy, fixture.Output, "Multidataset");
            return XDocument.Load(Path.Combine(fixture.Output, "Multidataset.rdl"));
        }

        private static XElement ReportDataSet(XDocument rdl) => rdl.Descendants(Ns + "DataSet").First();

        private static string[] Ledger(Fixture fixture) => File.ReadAllLines(Path.Combine(fixture.Output, "Multidataset.mapping.csv"));

        [Fact]
        public void ADataSetDocumentsPathsLeaveOutItsSchema()
        {
            XmlDataFile data = XmlDataFile.Read(DataSetDocument("rows.xsd"));

            Assert.True(data.HasData);
            Assert.Equal(new[] { "NewDataSet", "NewDataSet/SalesPerson" }, data.Paths.Take(2));
            Assert.Equal("NewDataSet/SalesPerson/Person", data.PathOf("person"));
            Assert.DoesNotContain("element", data.Names);
            Assert.False(XmlDataFile.Read(DataSetDocument("schema.xsd", rows: false)).HasData);
        }

        [Fact]
        public void ADataSetWithRowsIsReadByBoldsXmlDataSourceThroughOneNestedPath()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // Designed against C:\temp\XSDs\Designed.xsd; the data set beside the report has another name.
                string file = DataSetDocument("BillOfLading-export.xsd");
                XDocument rdl = Map(fixture, Designed);

                XElement source = rdl.Descendants(Ns + "DataSource").First();
                Assert.Equal(("XML", file), (source.Descendants(Ns + "DataProvider").Single().Value, source.Descendants(Ns + "ConnectString").Single().Value));
                XElement dataSet = ReportDataSet(rdl);
                Assert.Equal("<Query><ElementPath IgnoreNamespaces=\"true\">NewDataSet/SalesPerson/Person</ElementPath></Query>", dataSet.Descendants(Ns + "CommandText").Single().Value);
                Assert.Contains(dataSet.Descendants(Ns + "DataField"), f => f.Value == "LastName");
                // The link between the tables is their nesting.
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),TableLink,", StringComparison.Ordinal) && l.Contains(",Mapped,DataSet/Query (XML ElementPath),"));
                Assert.Contains(Ledger(fixture), l => l.Contains("Designed.xsd is not at " + Designed));
            }
        }

        [Fact]
        public void ASchemaWithoutRowsLeavesTheDataToTheApplication()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                DataSetDocument("Designed.xsd", rows: false);
                XDocument rdl = Map(fixture, Designed);

                XElement source = rdl.Descendants(Ns + "DataSource").First();
                Assert.Equal(("SQL", "ApplicationData"), (source.Descendants(Ns + "DataProvider").Single().Value, (string)source.Attribute("Name")));
                Assert.Contains(Ledger(fixture), l => l.Contains("the document is a schema without rows"));
            }
        }

        [Fact]
        public void ARelationKeyIsLeftOutWithTheSelectionThatTestsIt()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                DataSetDocument("rows.xml");
                XDocument rdl = Map(fixture, Designed, " (  {Person.SalesPerson_Id} = 0  )  ", personKey: true);

                Assert.DoesNotContain(rdl.Descendants(Ns + "DataField"), f => f.Value == "SalesPerson_Id");
                Assert.Empty(ReportDataSet(rdl).Descendants(Ns + "Filter"));
                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),MainReport,,RecordSelectionFormula,", StringComparison.Ordinal) && l.Contains(",Approximated,DataSet (no filter),"));
            }
        }

        [Fact]
        public void AFieldANestedElementAlsoNamesReadsThatElement()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // SalesPerson.rowguid and Person.rowguid: Bold's reader matches names in any case and keeps the nested one
                // (the customer's BOLHeader.BOLNumber came back empty beside Shipment.Bolnumber).
                DataSetDocument("rows.xml");
                Map(fixture, Designed, usedSalesPersonField: "rowguid");

                Assert.Contains(Ledger(fixture), l => l.StartsWith("(main),Table,SalesPerson,DataFields[", StringComparison.Ordinal) && l.Contains(",rowguid,Approximated,") &&
                                                      l.Contains("SalesPerson.rowguid reads the nested element rowguid"));
            }
        }

        [Fact]
        public void SiblingTablesAreReadFromTheirOwnDataSetsAndTheTableWithTheMostRowsDrivesTheReport()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // A data set written as sibling elements (one SalesPerson, three Person rows, related by a key column), as
                // the customer's SLI.rpt document holds ShipmentExport, Shipment and its ShipmentGood rows.
                string people = string.Concat(Enumerable.Range(1, 3).Select(i => "<Person><BusinessEntityID>" + i + "</BusinessEntityID><LastName>Last" + i + "</LastName></Person>"));
                File.WriteAllText(Path.Combine(_folder, "siblings.xml"),
                    "<NewDataSet><SalesPerson><BusinessEntityID>1</BusinessEntityID><TerritoryID>7</TerritoryID><SalesQuota>100</SalesQuota><SalesLastYear>5</SalesLastYear></SalesPerson>" +
                    people + "</NewDataSet>");
                XDocument rdl = Map(fixture, Designed);

                XElement dataSet = ReportDataSet(rdl);
                Assert.Equal("Person", (string)dataSet.Attribute("Name"));
                Assert.Equal("<Query><ElementPath IgnoreNamespaces=\"true\">NewDataSet/Person</ElementPath></Query>", dataSet.Descendants(Ns + "CommandText").Single().Value);
                Assert.DoesNotContain(dataSet.Descendants(Ns + "DataField"), f => f.Value == "SalesQuota");
                XElement own = rdl.Descendants(Ns + "DataSet").Single(d => (string)d.Attribute("Name") == "SalesPerson");
                Assert.Contains(own.Descendants(Ns + "DataField"), f => f.Value == "SalesQuota");
                // Every SalesPerson value is read from its own dataset.
                string[] values = rdl.Descendants(Ns + "Value").Select(v => v.Value).Where(v => v.Contains("Fields!SalesQuota.Value")).ToArray();
                Assert.NotEmpty(values);
                Assert.All(values, v => Assert.Contains("(Fields!SalesQuota.Value, \"SalesPerson\")", v, StringComparison.Ordinal));
                Assert.Contains(Ledger(fixture), l => l.Contains(",SalesQuota,Approximated,") && l.Contains("read from dataset SalesPerson"));
            }
        }

        [Fact]
        public void ADataFilesRowsAreCountedByPath()
        {
            XmlDataFile data = XmlDataFile.Read(DataSetDocument("rows.xsd"));

            Assert.Equal(1, data.Rows("NewDataSet"));
            Assert.Equal(3, data.Rows("NewDataSet/SalesPerson"));
            Assert.Equal(3, data.Rows("NewDataSet/SalesPerson/Person"));
            Assert.Equal(0, data.Rows("NewDataSet/Nothing"));
        }

        [Theory]
        [InlineData(" (  {Shipment.BOLLine_Id} = 0  )  ", new[] { "{Shipment.BOLLine_Id} = 0" })]
        [InlineData("{A.x} = 1 and ({B.y} = 'p and q')", new[] { "{A.x} = 1", "{B.y} = 'p and q'" })]
        [InlineData("(({A.x} = 1) And {B.y} > Year(CurrentDate))", new[] { "{A.x} = 1", "{B.y} > Year(CurrentDate)" })]
        public void TopLevelAndConditionsAreSplit(string formula, string[] parts)
        {
            Assert.Equal(parts, DataMapper.AndParts(formula));
        }

        [Theory]
        [InlineData("{A.x} = 1 or {B.y} = 2")]
        [InlineData("not ({A.x} = 1)")]
        public void AnOrOrNotAtTheTopLevelIsNotSplit(string formula)
        {
            Assert.Null(DataMapper.AndParts(formula));
        }
    }
}
