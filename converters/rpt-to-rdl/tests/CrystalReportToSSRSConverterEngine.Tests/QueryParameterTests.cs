using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal parameters that reach the database as RDL query parameters, each bound to the report parameter of the same
    /// name: the {?Name} placeholders of a command (CrossTab 3's SQL Server command, edited) and the parameters of a
    /// stored procedure (Multidataset's first table made a procedure). Crystal puts a command parameter's value into the
    /// command as text, so a string parameter is written inside quotes; a query parameter is a value, so the quotes go.
    /// </summary>
    public class QueryParameterTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

        private static XElement Own(XElement owner, string key) => owner.Elements("Value").Single(v => (string)v.Attribute("key") == key);

        private static XDocument MapEdited(Fixture fixture, Action<XElement> editMainReport)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            editMainReport(xml.Root.Element("MainReport"));
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            new Pipeline(fixture.Output, null).ConvertXml(copy, fixture.Output, fixture.Name);
            return XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));
        }

        /// <summary>Adds a discrete report parameter of the given Crystal type.</summary>
        private static void AddParameter(XElement report, string name, string type, string parameterType = "crParameterFieldTypeReportParameter")
        {
            XElement parameters = report.Element("Parameters");
            if (parameters == null)
            {
                parameters = new XElement("Parameters");
                report.Add(parameters);
            }
            XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);
            parameters.Add(new XElement("Parameter", new XAttribute("name", name),
                V("Name", name), V("Type", type), V("Description", name), V("FormulaForm", "{?" + name + "}"), V("Kind", "crFieldKindParameterField"),
                V("UseCount", "1"), V("AllowMultiValue", "false"), V("ParameterType", parameterType), V("AllowNullValue", "false"),
                V("ValueRangeKind", "crParameterValueRangeKindDiscrete"), V("PromptToUser", "true")));
        }

        private static XElement CommandTable(XElement report) =>
            report.Element("DataConnections").Elements("Table").Single(t => Own(t, "TableType").Value == "CommandTable");

        private static XElement DataSet(XDocument rdl) => rdl.Root.Element(Ns + "DataSets").Elements(Ns + "DataSet").First();

        private static string Command(XElement dataSet) => Regex.Replace(dataSet.Element(Ns + "Query").Element(Ns + "CommandText").Value, @"\s+", " ").Trim();

        private static (string name, string value)[] QueryParameters(XElement dataSet) =>
            dataSet.Element(Ns + "Query").Element(Ns + "QueryParameters")?.Elements(Ns + "QueryParameter")
                .Select(q => ((string)q.Attribute("Name"), q.Element(Ns + "Value").Value)).ToArray() ?? new (string, string)[0];

        [Fact]
        public void AQuotedCommandParameterIsAQueryParameterWithoutTheQuotes()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                // "parameter in command.rpt": WHERE ... = '{?Territory}' gave '@Territory' (a text, not the parameter).
                XDocument rdl = MapEdited(fixture, report =>
                {
                    AddParameter(report, "Category", "crFieldValueTypeStringField");
                    Own(CommandTable(report), "CommandText").Value = "SELECT PC.Name AS ProdCat FROM Production.ProductCategory PC WHERE PC.Name = '{?Category}'";
                });

                XElement dataSet = DataSet(rdl);
                Assert.Equal("SELECT PC.Name AS ProdCat FROM Production.ProductCategory PC WHERE PC.Name = @Category", Command(dataSet));
                Assert.Equal(new[] { ("@Category", "=Parameters!Category.Value") }, QueryParameters(dataSet));
            }
        }

        [Fact]
        public void ALiteralWithTextAroundAParameterIsJoinedFromItsParts()
        {
            using (var fixture = new Fixture("CrossTab 3"))
            {
                XDocument rdl = MapEdited(fixture, report =>
                {
                    AddParameter(report, "Sub", "crFieldValueTypeStringField");
                    AddParameter(report, "Year", "crFieldValueTypeNumberField");
                    Own(CommandTable(report), "CommandText").Value =
                        "SELECT PS.Name AS SubCat FROM Production.ProductSubcategory PS WHERE PS.Name LIKE '%{?Sub}%' AND YEAR(PS.ModifiedDate) = {?Year} " +
                        "AND PS.Name <> 'it''s {x}' AND PS.Name <> '{?Sub}'";
                });

                XElement dataSet = DataSet(rdl);
                // A parameter outside quotes is replaced as it is; a literal holding no parameter is left alone ('' kept);
                // the same parameter twice is one query parameter.
                Assert.Equal(
                    "SELECT PS.Name AS SubCat FROM Production.ProductSubcategory PS WHERE PS.Name LIKE CONCAT('%', @Sub, '%') AND YEAR(PS.ModifiedDate) = @Year " +
                    "AND PS.Name <> 'it''s {x}' AND PS.Name <> @Sub", Command(dataSet));
                Assert.Equal(new[] { ("@Sub", "=Parameters!Sub.Value"), ("@Year", "=Parameters!Year.Value") }, QueryParameters(dataSet));
            }
        }

        [Fact]
        public void AStoredProcedureGetsAQueryParameterForEachOfItsParameters()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // "procedure test.rpt": dbo.usp_SalesByTerritory with @TerritoryID had no QueryParameters. Crystal's type for
                // a procedure's parameter is crParameterFieldTypeStoredProcedureParameter; a report parameter is not one.
                XDocument rdl = MapEdited(fixture, report =>
                {
                    foreach (XElement value in report.Descendants("Value"))
                    {
                        value.Value = value.Value == "SalesPerson" ? "uspSalesPerson;1" : value.Value.Replace("{SalesPerson.", "{uspSalesPerson;1.");
                    }
                    XElement procedure = report.Element("DataConnections").Elements("Table").Single(t => Own(t, "Alias").Value == "uspSalesPerson;1");
                    Own(procedure, "TableType").Value = "StoredProcedure";
                    Own(procedure, "QualifiedName").Value = "AdventureWorks2019.dbo.uspSalesPerson;1";
                    AddParameter(report, "@TerritoryID", "crFieldValueTypeInt32sField", "crParameterFieldTypeStoredProcedureParameter");
                    AddParameter(report, "Title", "crFieldValueTypeStringField");
                });

                XElement dataSet = DataSet(rdl);
                Assert.Equal("StoredProcedure", dataSet.Element(Ns + "Query").Element(Ns + "CommandType").Value);
                Assert.Equal("dbo.uspSalesPerson", Command(dataSet));
                Assert.Equal(new[] { ("@TerritoryID", "=Parameters!TerritoryID.Value") }, QueryParameters(dataSet));
                Assert.Contains(rdl.Descendants(Ns + "ReportParameter"), p => (string)p.Attribute("Name") == "TerritoryID");
            }
        }
    }
}
