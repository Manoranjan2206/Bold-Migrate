using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Mapping;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// A data file the report reads (here an Excel workbook through the Access engine's OLE DB provider, as excel.rpt
    /// does) is stored with the full path of the machine the report was designed on. The RDL's ODBC Excel driver opens
    /// exactly that path, and Bold Reports' viewer fails where it is not ("'(unknown)' is not a valid path"). When the
    /// file is not there but a file of the same name is in a data folder (the .rpt's own folder first), the RDL reads it.
    /// </summary>
    public sealed class DataFileLocationTests : IDisposable
    {
        private const string Designed = @"C:\Users\Designer\Downloads\sample_sales.xlsx";

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-data-" + Guid.NewGuid().ToString("N"));

        public DataFileLocationTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, true);

        /// <summary>Crystal's ConnectionInfo of an Excel workbook read with Microsoft.ACE.OLEDB.12.0 (excel.rpt).</summary>
        private static XElement ExcelConnection(string file)
        {
            XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);
            return new XElement("Object", new XAttribute("key", "ConnectionInfo"),
                new XElement("Object", new XAttribute("key", "Attributes"),
                    V("Database DLL", "crdb_ado.dll"), V("QE_DatabaseType", "OLE DB (ADO)"),
                    new XElement("Object", new XAttribute("key", "QE_LogonProperties"),
                        V("Data Source", file), V("Extended Properties", "Excel 12.0"), V("Office Database Type", "Access"), V("Provider", "Microsoft.ACE.OLEDB.12.0")),
                    V("QE_ServerDescription", file)),
                V("UserName", "Admin"));
        }

        private const string Driver = "Driver={Microsoft Excel Driver (*.xls, *.xlsx, *.xlsm, *.xlsb)};Dbq=";

        [Fact]
        public void AWorkbookIsReadThroughTheOdbcExcelDriverAtItsStoredPath()
        {
            DatabaseTarget target = DatabaseTarget.Resolve(ExcelConnection(Designed));

            Assert.Equal(("ODBC", Driver + Designed, "sample_sales"), (target.Provider, target.ConnectString, target.Name));
            Assert.True(target.FileData);
            Assert.Equal(Designed, target.DataFile);
        }

        [Fact]
        public void AWorkbookMissingFromItsStoredPathIsReadFromTheDataFolderThatHasIt()
        {
            string other = Path.Combine(_folder, "other");
            Directory.CreateDirectory(other);
            string found = Path.Combine(_folder, "sample_sales.xlsx");
            File.WriteAllBytes(found, new byte[] { 0x50, 0x4B });

            DatabaseTarget target = DatabaseTarget.Resolve(ExcelConnection(Designed));
            target.Locate(new[] { other, _folder });

            Assert.Equal(Driver + found, target.ConnectString);
            Assert.Equal(found, target.DataFile);
            Assert.Contains("is not at " + Designed, target.Relocation, StringComparison.Ordinal);
            Assert.Contains(_folder, target.Relocation, StringComparison.Ordinal);
        }

        [Fact]
        public void AWorkbookAtItsStoredPathIsReadThere()
        {
            string stored = Path.Combine(_folder, "stored", "sample_sales.xlsx");
            Directory.CreateDirectory(Path.GetDirectoryName(stored));
            File.WriteAllBytes(stored, new byte[] { 0x50, 0x4B });
            File.WriteAllBytes(Path.Combine(_folder, "sample_sales.xlsx"), new byte[] { 0x50, 0x4B });

            DatabaseTarget target = DatabaseTarget.Resolve(ExcelConnection(stored));
            target.Locate(new[] { _folder });

            Assert.Equal(Driver + stored, target.ConnectString);
            Assert.Null(target.Relocation);
        }

        [Fact]
        public void AWorkbookFoundNowhereKeepsItsStoredPath()
        {
            DatabaseTarget target = DatabaseTarget.Resolve(ExcelConnection(Designed));
            target.Locate(new[] { _folder, null, " " });

            Assert.Equal(Driver + Designed, target.ConnectString);
            Assert.Null(target.Relocation);
        }

        /// <summary>Crystal's ConnectionInfo of a folder read with Microsoft.ACE.OLEDB.12.0 and the given extended properties.</summary>
        private static XElement AceConnection(string folder, string extended)
        {
            XElement connection = ExcelConnection(folder);
            connection.Descendants("Value").Single(v => (string)v.Attribute("key") == "Extended Properties").Value = extended;
            return connection;
        }

        private const string TextDriver = "Driver={Microsoft Access Text Driver (*.txt, *.csv)};DefaultDir=";

        [Theory]
        [InlineData("text;HDR=Yes;FMT=Delimited", "Driver={Microsoft Access Text Driver (*.txt, *.csv)};DefaultDir=")]
        [InlineData("Text", "Driver={Microsoft Access Text Driver (*.txt, *.csv)};DefaultDir=")]
        [InlineData("dBASE IV", "Driver={Microsoft Access dBASE Driver (*.dbf, *.ndx, *.mdx)};DefaultDir=")]
        [InlineData("Excel 12.0 Xml;HDR=YES", "Driver={Microsoft Excel Driver (*.xls, *.xlsx, *.xlsm, *.xlsb)};Dbq=")]
        [InlineData("", "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=")]
        public void TheAccessEnginesExtendedPropertiesNameTheDriver(string extended, string connectPrefix)
        {
            const string Folder = @"C:\Users\Designer\Downloads\csv";

            DatabaseTarget target = DatabaseTarget.Resolve(AceConnection(Folder, extended));

            Assert.Equal(("ODBC", connectPrefix + Folder), (target.Provider, target.ConnectString));
            Assert.True(target.FileData);
        }

        [Fact]
        public void ACsvFolderMissingFromItsStoredPathIsReadFromTheDataFolderThatHoldsTheTable()
        {
            const string Designed = @"C:\Users\Designer\Downloads\csv";
            string empty = Path.Combine(_folder, "empty");
            Directory.CreateDirectory(empty);
            File.WriteAllText(Path.Combine(_folder, "Orders.csv"), "OrderID\n1");

            DatabaseTarget target = DatabaseTarget.Resolve(AceConnection(Designed, "text;HDR=Yes;FMT=Delimited"));
            target.Locate(new[] { empty, _folder }, new[] { "Customer.csv", "Orders.csv" });

            Assert.Equal(TextDriver + _folder, target.ConnectString);
            Assert.Equal(_folder, target.DataFolder);
            Assert.Contains("the folder " + Designed + " (where the report was designed) is not on this machine", target.Relocation, StringComparison.Ordinal);
        }

        [Fact]
        public void ATableNamedWithoutItsExtensionFindsItsFile()
        {
            File.WriteAllText(Path.Combine(_folder, "Orders.txt"), "OrderID\n1");

            DatabaseTarget target = DatabaseTarget.Resolve(AceConnection(@"C:\Users\Designer\csv", "text"));
            target.Locate(new[] { _folder }, new[] { "Orders" });

            Assert.Equal(TextDriver + _folder, target.ConnectString);
        }

        [Fact]
        public void ACsvFolderOnThisMachineOrWithoutTheTableIsKept()
        {
            File.WriteAllText(Path.Combine(_folder, "Orders.csv"), "OrderID\n1");
            string other = Path.Combine(_folder, "other");
            Directory.CreateDirectory(other);

            DatabaseTarget present = DatabaseTarget.Resolve(AceConnection(other, "text"));
            present.Locate(new[] { _folder }, new[] { "Orders.csv" });
            DatabaseTarget missing = DatabaseTarget.Resolve(AceConnection(@"C:\Users\Designer\csv", "text"));
            missing.Locate(new[] { _folder }, new[] { "Customer.csv" });

            Assert.Equal((TextDriver + other, (string)null), (present.ConnectString, present.Relocation));
            Assert.Equal((TextDriver + @"C:\Users\Designer\csv", (string)null), (missing.ConnectString, missing.Relocation));
        }

        [Fact]
        public void ConvertingACsvReportReadsTheTablesFromTheFolderThatHasThem()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // The fixture's two tables (SalesPerson, Person) made CSV files of a folder that is not on this machine.
                XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
                foreach (XElement info in xml.Descendants("Object").Where(o => (string)o.Attribute("key") == "ConnectionInfo").ToList())
                {
                    info.ReplaceWith(AceConnection(@"C:\Users\Designer\Downloads\csv", "text;HDR=Yes;FMT=Delimited"));
                }
                foreach (XElement name in xml.Descendants("Value").Where(v => (string)v.Attribute("key") == "QualifiedName").ToList())
                {
                    // As csv.rpt names them (ODBC text driver): the file name, customer.csv.
                    name.Value = name.Value.Split('.').Last() + ".csv";
                }
                string copy = Path.Combine(fixture.Output, "edited", "Multidataset.report.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                xml.Save(copy, SaveOptions.DisableFormatting);
                File.WriteAllText(Path.Combine(_folder, "SalesPerson.csv"), "TerritoryID\n1");

                new Pipeline(fixture.Output, null) { DataFolders = new[] { _folder } }.ConvertXml(copy, fixture.Output, "Multidataset");

                XNamespace ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
                XDocument rdl = XDocument.Load(Path.Combine(fixture.Output, "Multidataset.rdl"));
                Assert.Equal(new[] { TextDriver + _folder }, rdl.Descendants(ns + "ConnectString").Select(c => c.Value).Distinct());
                Assert.Contains("FROM \"SalesPerson#csv\" \"SalesPerson\"", rdl.Descendants(ns + "CommandText").First().Value, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void AnXmlDocumentAtAUrlIsNotLookedFor()
        {
            var info = new XElement("Object", new XAttribute("key", "ConnectionInfo"),
                new XElement("Object", new XAttribute("key", "Attributes"),
                    new XElement("Value", new XAttribute("key", "Database DLL"), "crdb_xml.dll"),
                    new XElement("Object", new XAttribute("key", "QE_LogonProperties"),
                        new XElement("Value", new XAttribute("key", "XML File Path"), "https://example.com/data/orders.xml"))));
            File.WriteAllText(Path.Combine(_folder, "orders.xml"), "<Orders/>");

            DatabaseTarget target = DatabaseTarget.Resolve(info);
            target.Locate(new[] { _folder });

            Assert.Equal(("XML", "https://example.com/data/orders.xml"), (target.Provider, target.ConnectString));
            Assert.Null(target.Relocation);
        }

        [Fact]
        public void ConvertingFromTheRptsFolderPointsTheRdlAtTheWorkbookBesideIt()
        {
            using (var fixture = new Fixture("Multidataset"))
            {
                // The fixture's tables made Excel sheets on a path that is not on this machine; the workbook is in a data folder.
                XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
                foreach (XElement info in xml.Descendants("Object").Where(o => (string)o.Attribute("key") == "ConnectionInfo").ToList())
                {
                    info.ReplaceWith(ExcelConnection(Designed));
                }
                string copy = Path.Combine(fixture.Output, "edited", "Multidataset.report.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                xml.Save(copy, SaveOptions.DisableFormatting);
                string workbook = Path.Combine(_folder, "sample_sales.xlsx");
                File.WriteAllBytes(workbook, new byte[] { 0x50, 0x4B });

                new Pipeline(fixture.Output, null) { DataFolders = new[] { _folder } }.ConvertXml(copy, fixture.Output, "Multidataset");

                XNamespace ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
                XDocument rdl = XDocument.Load(Path.Combine(fixture.Output, "Multidataset.rdl"));
                Assert.Equal(new[] { Driver + workbook }, rdl.Descendants(ns + "ConnectString").Select(c => c.Value).Distinct());
                Assert.Contains(File.ReadAllLines(Path.Combine(fixture.Output, "Multidataset.mapping.csv")),
                    l => l.Contains("QE_LogonProperties") && l.Contains("sample_sales.xlsx is not at " + Designed));
            }
        }
    }
}
