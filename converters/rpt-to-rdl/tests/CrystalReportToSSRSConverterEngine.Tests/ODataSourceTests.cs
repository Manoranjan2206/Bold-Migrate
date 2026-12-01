using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal's OData driver (crdb_odata.dll, as odata.rpt reads Northwind's Invoices) as Bold Reports' OData data source:
    /// one data source per entity set, its URL naming the set, and the query its Report Designer writes (the entity set
    /// and the columns it hides). The connection and query were read from what Bold's designer generates for that service.
    /// </summary>
    public class ODataSourceTests
    {
        private const string Service = "https://services.odata.org/V4/Northwind/Northwind.svc/";

        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        /// <summary>Crystal's ConnectionInfo of an OData service (odata.rpt).</summary>
        private static XElement ODataConnection()
        {
            XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);
            return new XElement("Object", new XAttribute("key", "ConnectionInfo"),
                new XElement("Object", new XAttribute("key", "Attributes"),
                    V("Database DLL", "crdb_odata.dll"),
                    new XElement("Object", new XAttribute("key", "QE_LogonProperties"),
                        V("PropInfo_DialogCaption", "OData"), V("Server", Service), V("URL", Service)),
                    V("QE_ServerDescription", Service), V("QE_SQLDB", "false")));
        }

        [Fact]
        public void AnODataServiceIsReadEntitySetByEntitySet()
        {
            DatabaseTarget service = DatabaseTarget.Resolve(ODataConnection());
            DatabaseTarget invoices = service.ForEntitySet("Invoices");

            Assert.Equal(("OData", Service), (service.Provider, service.ODataService));
            Assert.Equal(("OData", "Invoices_OData"), (invoices.Provider, invoices.Name));
            Assert.Equal("{\"MethodType\":\"Get\",\"SecurityType\":\"None\",\"URL\":\"" + Service + "Invoices\",\"IsCSVFirstRowHeader\":false,\"DataFormat\":\"JSON\"," +
                         "\"Separator\":\"Comma\",\"Delimiter\":\"\"}", invoices.ConnectString);
            // Bold reads the first response of a service that pages its results (Northwind: 500 of 2,155 invoices).
            Assert.Contains("first response", invoices.Approximation, StringComparison.Ordinal);
        }

        /// <summary>Maps the Multidataset fixture with its tables made entity sets of an OData service.</summary>
        private static XDocument MapAsOData(Fixture fixture, Action<XDocument> edit = null)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            foreach (XElement info in xml.Descendants("Object").Where(o => (string)o.Attribute("key") == "ConnectionInfo").ToList())
            {
                info.ReplaceWith(ODataConnection());
            }
            foreach (XElement name in xml.Descendants("Value").Where(v => (string)v.Attribute("key") == "QualifiedName").ToList())
            {
                name.Value = "NorthwindModel.Container/" + name.Value.Split('.').Last();
            }
            edit?.Invoke(xml);
            string copy = Path.Combine(fixture.Output, "edited", "Multidataset.report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null).ConvertXml(copy, fixture.Output, "Multidataset");
            return XDocument.Load(Path.Combine(fixture.Output, "Multidataset.rdl"));
        }

        private static XElement DataSet(XDocument rdl, string name) => rdl.Descendants(Ns + "DataSet").Single(d => (string)d.Attribute("Name") == name);

        [Fact]
        public void TheReportsDatasetReadsItsEntitySetAndHidesTheColumnsItDoesNotUse()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                XDocument rdl = MapAsOData(fixture);

                XElement source = rdl.Descendants(Ns + "DataSource").Single(s => (string)s.Attribute("Name") == "SalesPerson_OData");
                Assert.Equal("OData", source.Descendants(Ns + "DataProvider").Single().Value);
                Assert.Contains("\"URL\":\"" + Service + "SalesPerson\"", source.Descendants(Ns + "ConnectString").Single().Value, StringComparison.Ordinal);
                XElement dataSet = DataSet(rdl, "SalesPerson");
                Assert.Equal("SalesPerson_OData", dataSet.Descendants(Ns + "DataSourceName").Single().Value);
                string query = dataSet.Descendants(Ns + "CommandText").Single().Value;
                Assert.StartsWith("{\"Name\":\"SalesPerson\",\"Columns\":[", query, StringComparison.Ordinal);
                string[] hidden = Regex.Matches(query, "\\{\"Name\":\"([^\"]+)\",\"IsHidden\":true,\"AliasName\":\"\"\\}").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
                Assert.Contains("Bonus", hidden);
                Assert.DoesNotContain(hidden, c => c == "TerritoryID" || c == "SalesQuota" || c == "SalesLastYear");
                // The fields are read by the service's names.
                Assert.Equal(new[] { "TerritoryID", "SalesQuota", "SalesLastYear" }, dataSet.Descendants(Ns + "DataField").Select(f => f.Value));
                // No SQL connection is left behind (the engineer's error: an empty SQL Server data source).
                Assert.DoesNotContain(rdl.Descendants(Ns + "DataProvider"), p => p.Value == "SQL");
            }
        }

        [Fact]
        public void LinkedEntitySetsAreNotJoinedAndTheLedgerSaysSo()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // The report also reads Person.LastName: Bold's OData source cannot join it.
                XDocument rdl = MapAsOData(fixture, xml =>
                {
                    XElement person = xml.Descendants("Table").Single(t => t.Elements("Value").Any(v => (string)v.Attribute("key") == "Alias" && v.Value == "Person"));
                    person.Descendants("Item").Single(i => i.Elements("Value").Any(v => (string)v.Attribute("key") == "Name" && v.Value == "LastName"))
                        .Elements("Value").Single(v => (string)v.Attribute("key") == "UseCount").Value = "1";
                });

                Assert.DoesNotContain(DataSet(rdl, "SalesPerson").Descendants(Ns + "DataField"), f => f.Value == "LastName");
                Assert.Contains(rdl.Descendants(Ns + "DataSource"), s => (string)s.Attribute("Name") == "Person_OData");
                string[] ledger = File.ReadAllLines(Path.Combine(fixture.Output, "Multidataset.mapping.csv"));
                Assert.Contains(ledger, l => l.StartsWith("(main),Table,Person,DataFields[", StringComparison.Ordinal) && l.Contains(",LastName,NoEquivalent,") &&
                                             l.Contains("reads one entity set per dataset"));
                Assert.Contains(ledger, l => l.StartsWith("(main),TableLink,", StringComparison.Ordinal) && l.Contains(",NoEquivalent,"));
            }
        }
    }
}
