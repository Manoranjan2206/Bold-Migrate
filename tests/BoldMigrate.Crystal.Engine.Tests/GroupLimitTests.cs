using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using Microsoft.VisualBasic;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Group limits Crystal has and RDL has no single property for (T-074 A), without the Crystal runtime: edited copies
    /// of G10's extraction (one group on {Customers.Country}). The group sort becomes a Top/Bottom N percentage on
    /// Sum ({Customers.Balance}) (RAS TopNSort: Direction crSortDirectionTopNPercentage/BottomNPercentage, the percentage
    /// in NIndividualGroups - TopNSort has no other number), and the group footer gets "New page after N visible
    /// groups" (Format/VisibleGroupNumberPerPage).
    /// Until T-074 A both were recorded NoEquivalent and left the group unchanged (pinned in this file's first commit);
    /// the pins below are the mapping that replaced that.
    /// Every RDL is checked as the converter checks it (expressions and report code compile, unique names) and read
    /// through Bold Reports' RDL object model. That load is done here, not through RdlChecks with the assembly's path:
    /// RdlChecks keeps the first serializer (or the first "assembly not found") for the whole process, which would make
    /// PipelineResultsTests' "load check skipped" test depend on the order the tests run in.
    /// </summary>
    public class GroupLimitTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        private const string Name = "G10 Subreports";
        private const string Balance = "=Sum(Fields!Balance.Value)";

        private static XElement V(string key, string value) => new XElement("Value", new XAttribute("key", key), value);

        /// <summary>Maps an edited copy of G10's extraction; returns the main report's result.</summary>
        private static RdlResult MapEdited(Fixture fixture, Action<XElement> editMainReport)
        {
            XDocument xml = XDocument.Load(fixture.Xml, LoadOptions.PreserveWhitespace);
            XElement main = xml.Root.Element("MainReport");
            // The summarized field is read by the report (Crystal puts it in its query).
            main.Descendants("Item").Single(i => i.Elements("Value").Any(v => (string)v.Attribute("key") == "FormulaForm" && v.Value == "{Customers.Balance}"))
                .Elements("Value").Single(v => (string)v.Attribute("key") == "UseCount").Value = "1";
            editMainReport(main);
            string copy = Path.Combine(fixture.Output, "edited", fixture.Name + ".report.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            xml.Save(copy, SaveOptions.DisableFormatting);
            var pipeline = new Pipeline(fixture.Output, null) { SubreportFolder = Fixture.SubreportFolder };
            pipeline.ConvertXml(copy, fixture.Output, fixture.Name);
            return pipeline.Results[0];
        }

        /// <summary>The Country group's sort becomes a Top/Bottom N sort on Sum ({Customers.Balance}) per country.</summary>
        private static Action<XElement> SortByBalance(string direction, int n, bool discardOthers, string othersName = "Other countries") => main =>
        {
            XElement sorts = main.Element("Sorts");
            sorts.Elements("Sort").First().Remove();
            sorts.AddFirst(new XElement("Sort",
                new XElement("Object", new XAttribute("key", "SortField"),
                    V("Name", "Sum of Customers.Balance"),
                    V("Type", "crFieldValueTypeNumberField"),
                    V("Length", "8"),
                    V("FormulaForm", "Sum ({Customers.Balance}, {Customers.Country})"),
                    V("Kind", "crFieldKindSummaryField")),
                V("Direction", "crSortDirection" + direction),
                V("NotInTopBottomName", othersName),
                V("NIndividualGroups", n.ToString(CultureInfo.InvariantCulture)),
                V("DiscardOthers", discardOthers ? "true" : "false"),
                V("WithTies", "false")));
        };

        /// <summary>"New page after N visible groups" on the Country group footer.</summary>
        private static Action<XElement> GroupsPerPage(int n) => main =>
            main.Element("ReportItems").Elements("Area").Single(a => (string)a.Attribute("name") == "CountryFooter")
                .Elements("Object").Single(o => (string)o.Attribute("key") == "Format")
                .Elements("Value").Single(v => (string)v.Attribute("key") == "VisibleGroupNumberPerPage").Value = n.ToString(CultureInfo.InvariantCulture);

        private static XDocument Rdl(Fixture fixture) => XDocument.Load(Path.Combine(fixture.Output, fixture.Name + ".rdl"));

        private static XElement Group(XDocument rdl, string name) => rdl.Descendants(Ns + "Group").Single(g => (string)g.Attribute("Name") == name);

        private static string GroupExpression(XElement group) => group.Element(Ns + "GroupExpressions").Element(Ns + "GroupExpression").Value;

        private static string DataSet(XDocument rdl) => rdl.Descendants(Ns + "Tablix").First().Element(Ns + "DataSetName").Value;

        /// <summary>The main report's ledger rows for one property: report, owner kind, owner, path, value, status, target, note.</summary>
        private static List<string[]> Ledger(Fixture fixture, string ownerKind, string path) =>
            File.ReadAllLines(Path.Combine(fixture.Output, fixture.Name + ".mapping.csv")).Skip(1).Select(Csv)
                .Where(r => r[0] == "(main)" && r[1] == ownerKind && r[3] == path).ToList();

        private static string[] Csv(string line)
        {
            var fields = new List<string>();
            var field = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (c == ',' && !quoted)
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else
                {
                    field.Append(c);
                }
            }
            fields.Add(field.ToString());
            return fields.ToArray();
        }

        /// <summary>The status of the one ledger row of a property of the percentage sort (its Direction and SortField are told from the other sort's by their value).</summary>
        private static string Status(Fixture fixture, string ownerKind, string path) => Row(fixture, ownerKind, path)[5];

        private static string[] Row(Fixture fixture, string ownerKind, string path) =>
            Ledger(fixture, ownerKind, path).Single(r => (path != "Direction" || r[4].EndsWith("Percentage", StringComparison.Ordinal)) &&
                                                         (path != "SortField/FormulaForm" || r[4].StartsWith("Sum (", StringComparison.Ordinal)));

        private static string[] FooterRow(Fixture fixture) =>
            Ledger(fixture, "Area", "Format/VisibleGroupNumberPerPage").Single(r => r[2] == "CountryFooter");

        // ----- The converter's checks and Bold Reports' RDL object model -----------------------------------------------

        private static readonly Lazy<XmlSerializer> BoldSerializer = new Lazy<XmlSerializer>(() =>
        {
            string folder = Path.Combine(RepoPath.ConverterRoot(), "src", "BoldMigrate.Crystal.Assemblies");
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string candidate = Path.Combine(folder, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };
            Type type = Assembly.LoadFrom(Path.Combine(folder, "BoldReports-15.1.17", "BoldReports.Web.dll")).GetType("BoldReports.RDL.DOM.ReportDefinition", throwOnError: true);
            return new XmlSerializer(type, Ns.NamespaceName);
        });

        /// <summary>
        /// Every expression compiles, the report code compiles, the names are unique, and Bold Reports' RDL object model
        /// reads the main report with no unknown element or attribute (rd: designer metadata aside, as RdlChecks does).
        /// </summary>
        private static void ChecksPass(RdlResult result)
        {
            Assert.Empty(result.Checks.ExpressionFailures);
            Assert.Null(result.Checks.CodeError);
            Assert.Empty(result.Checks.DuplicateNames);

            var unknown = new List<string>();
            XmlSerializer serializer = BoldSerializer.Value;
            XmlElementEventHandler onElement = (s, e) => unknown.Add("element " + e.Element.Name + " (line " + e.LineNumber + ")");
            XmlAttributeEventHandler onAttribute = (s, e) =>
            {
                if (e.Attr.NamespaceURI != "http://www.w3.org/2000/xmlns/" && e.Attr.NamespaceURI != "http://www.w3.org/2001/XMLSchema-instance")
                    unknown.Add("attribute " + e.Attr.Name + " (line " + e.LineNumber + ")");
            };
            serializer.UnknownElement += onElement;
            serializer.UnknownAttribute += onAttribute;
            try
            {
                using (XmlReader reader = XmlReader.Create(result.RdlPath))
                {
                    Assert.NotNull(serializer.Deserialize(reader));
                }
            }
            finally
            {
                serializer.UnknownElement -= onElement;
                serializer.UnknownAttribute -= onAttribute;
            }
            Assert.DoesNotContain(unknown, u => !u.Contains("rd:"));
        }

        /// <summary>Compiles the report's code as RdlChecks does (Option Strict Off, System and Microsoft.VisualBasic) and returns an instance.</summary>
        private static object ReportCode(XDocument rdl)
        {
            string source = "Option Strict Off\nOption Explicit On\nImports System\nImports Microsoft.VisualBasic\nPublic Class ReportCode\n" +
                            rdl.Root.Element(Ns + "Code").Value.Replace("\r\n", "\n") + "\nEnd Class\n";
            using (var provider = new VBCodeProvider())
            {
                var options = new CompilerParameters { GenerateInMemory = true, GenerateExecutable = false };
                options.ReferencedAssemblies.Add("System.dll");
                options.ReferencedAssemblies.Add("Microsoft.VisualBasic.dll");
                CompilerResults compiled = provider.CompileAssemblyFromSource(options, source);
                Assert.DoesNotContain(compiled.Errors.Cast<CompilerError>(), e => !e.IsWarning);
                return Activator.CreateInstance(compiled.CompiledAssembly.GetType("ReportCode"));
            }
        }

        private static object Call(object code, string function, params object[] arguments) =>
            code.GetType().GetMethod(function).Invoke(code, arguments);

        // Five countries, one row each but Germany (two): balances France 10, Germany 70 (30 + 40), Italy 50, Spain 20, UK 90.
        private static readonly object[] Countries = { "France", "Germany", "Italy", "Germany", "Spain", "UK" };
        private static readonly object[] Balances = { 10.0, 30.0, 50.0, 40.0, 20.0, 90.0 };

        // ----- Top/Bottom N percentage -----------------------------------------------------------------------------

        [Fact]
        public void TopPercentageWithTheOthersDiscardedIsATopPercentGroupFilter()
        {
            using (var fixture = new Fixture(Name))
            {
                RdlResult result = MapEdited(fixture, SortByBalance("TopNPercentage", 25, discardOthers: true));
                XElement country = Group(Rdl(fixture), "Country");

                XElement filter = country.Element(Ns + "Filters").Elements(Ns + "Filter").Single();
                Assert.Equal(Balance, filter.Element(Ns + "FilterExpression").Value);
                Assert.Equal("TopPercent", filter.Element(Ns + "Operator").Value);
                XElement value = filter.Element(Ns + "FilterValues").Elements(Ns + "FilterValue").Single();
                Assert.Equal("25", value.Value);
                Assert.Equal("Integer", (string)value.Attribute("DataType"));
                // Largest balance first, as Crystal lists the top groups.
                XElement sort = country.Parent.Element(Ns + "SortExpressions").Elements(Ns + "SortExpression").Single();
                Assert.Equal(Balance, sort.Element(Ns + "Value").Value);
                Assert.Equal("Descending", sort.Element(Ns + "Direction").Value);
                Assert.Equal("=Fields!Country.Value", GroupExpression(country));

                Assert.Equal("Mapped", Status(fixture, "Sort", "Direction"));
                string[] percentage = Row(fixture, "Sort", "NIndividualGroups");
                Assert.Equal("Approximated", percentage[5]);
                Assert.Contains("TopPercent", percentage[6], StringComparison.Ordinal);
                Assert.Contains("rounded up", percentage[7], StringComparison.Ordinal);
                Assert.Equal("NotApplicable", Status(fixture, "Sort", "NotInTopBottomName"));
                Assert.Equal("Mapped", Status(fixture, "Sort", "SortField/FormulaForm"));
                ChecksPass(result);
            }
        }

        [Fact]
        public void TopPercentageWithTheOthersKeptPutsTheRestInTheOthersGroup()
        {
            using (var fixture = new Fixture(Name))
            {
                RdlResult result = MapEdited(fixture, SortByBalance("TopNPercentage", 40, discardOthers: false));
                XDocument rdl = Rdl(fixture);
                XElement country = Group(rdl, "Country");
                string ds = "\"" + DataSet(rdl) + "\"";

                string member = "Code.crTopGroup(\"\", LookupSet(\"\", \"\", CStr(Fields!Country.Value), " + ds + "), LookupSet(\"\", \"\", Fields!Balance.Value, " + ds + "), " +
                                "CStr(Fields!Country.Value), 40, True, \"Sum\", True)";
                Assert.Equal("=IIf(" + member + ", CStr(Fields!Country.Value), \"Other countries\")", GroupExpression(country));
                Assert.Null(country.Element(Ns + "Filters"));
                // The others group sorts last, the kept groups by their balance.
                List<XElement> sorts = country.Parent.Element(Ns + "SortExpressions").Elements(Ns + "SortExpression").ToList();
                Assert.Equal(new[] { "=IIf(" + member + ", 0, 1)", Balance }, sorts.Select(s => s.Element(Ns + "Value").Value));

                Assert.Equal("Mapped", Status(fixture, "Sort", "NotInTopBottomName"));
                Assert.Equal("Approximated", Status(fixture, "Sort", "NIndividualGroups"));
                Assert.Equal("Mapped", Status(fixture, "Sort", "Direction"));
                ChecksPass(result);

                // 40 percent of 5 countries is 2: the two largest balances (UK 90, Germany 70) keep their own group.
                object code = ReportCode(rdl);
                bool Kept(string current) => (bool)Call(code, "crTopGroup", "", Countries, Balances, current, 40, true, "Sum", true);
                Assert.Equal(new[] { "Germany", "UK" }, Countries.Cast<string>().Distinct().Where(Kept).OrderBy(c => c, StringComparer.Ordinal));
                // A fractional count is rounded up: 30 percent of 5 is 1.5, so 2 groups; 1 percent keeps 1.
                Assert.True((bool)Call(code, "crTopGroup", "", Countries, Balances, "Germany", 30, true, "Sum", true));
                Assert.True((bool)Call(code, "crTopGroup", "", Countries, Balances, "UK", 1, true, "Sum", true));
                Assert.False((bool)Call(code, "crTopGroup", "", Countries, Balances, "Germany", 1, true, "Sum", true));
                // Top N by count is unchanged: 3 means 3 groups.
                Assert.True((bool)Call(code, "crTopGroup", "", Countries, Balances, "Italy", 3, true, "Sum", false));
                Assert.False((bool)Call(code, "crTopGroup", "", Countries, Balances, "Spain", 3, true, "Sum", false));
            }
        }

        [Fact]
        public void BottomPercentageIsABottomPercentGroupFilterOnTheSmallestGroupsFirst()
        {
            using (var fixture = new Fixture(Name))
            {
                RdlResult result = MapEdited(fixture, SortByBalance("BottomNPercentage", 10, discardOthers: true));
                XElement country = Group(Rdl(fixture), "Country");

                XElement filter = country.Element(Ns + "Filters").Elements(Ns + "Filter").Single();
                Assert.Equal(Balance, filter.Element(Ns + "FilterExpression").Value);
                Assert.Equal("BottomPercent", filter.Element(Ns + "Operator").Value);
                Assert.Equal("10", filter.Element(Ns + "FilterValues").Element(Ns + "FilterValue").Value);
                XElement sort = country.Parent.Element(Ns + "SortExpressions").Elements(Ns + "SortExpression").Single();
                Assert.Equal(Balance, sort.Element(Ns + "Value").Value);
                Assert.Null(sort.Element(Ns + "Direction"));

                Assert.Equal("Mapped", Status(fixture, "Sort", "Direction"));
                Assert.Contains("BottomPercent", Row(fixture, "Sort", "Direction")[7], StringComparison.Ordinal);
                Assert.Equal("Approximated", Status(fixture, "Sort", "NIndividualGroups"));
                ChecksPass(result);
            }
        }

        // ----- New page after N visible groups ---------------------------------------------------------------------

        [Fact]
        public void NewPageAfterNVisibleGroupsPutsNGroupsOnEachPage()
        {
            using (var fixture = new Fixture(Name))
            {
                ChecksPass(MapEdited(fixture, main => { }));
                XDocument before = Rdl(fixture);
                RdlResult result = MapEdited(fixture, GroupsPerPage(3));
                XDocument rdl = Rdl(fixture);
                string ds = "\"" + DataSet(rdl) + "\"";

                XElement country = Group(rdl, "Country");
                XElement pages = Group(rdl, "Country_Pages");
                string place = "Code.crGroupRank(\"Country\", \"\", LookupSet(\"\", \"\", Fields!Country.Value, " + ds + "), " +
                               "LookupSet(\"\", \"\", Fields!Country.Value, " + ds + "), Fields!Country.Value, \"\", False, -1, False, False, False)";
                Assert.Equal("=Ceiling(" + place + " / 3)", GroupExpression(pages));
                Assert.Equal("Between", pages.Element(Ns + "PageBreak").Element(Ns + "BreakLocation").Value);
                Assert.Null(pages.Element(Ns + "Filters"));
                Assert.Equal("=Ceiling(" + place + " / 3)", pages.Parent.Element(Ns + "SortExpressions").Element(Ns + "SortExpression").Element(Ns + "Value").Value);
                // The page group holds the Country member and nothing else; that member, the rows and the columns are the
                // ones written without the option.
                XElement countryMember = Assert.Single(pages.Parent.Element(Ns + "TablixMembers").Elements(Ns + "TablixMember"));
                Assert.Same(country, countryMember.Element(Ns + "Group"));
                XElement plainCountry = Group(before, "Country").Parent;
                Assert.True(XNode.DeepEquals(plainCountry, countryMember), "the Country member changed");
                Assert.True(XNode.DeepEquals(before.Descendants(Ns + "TablixBody").First(), rdl.Descendants(Ns + "TablixBody").First()), "the rows changed");
                Assert.Equal(before.Descendants(Ns + "Group").Count() + 1, rdl.Descendants(Ns + "Group").Count());

                string[] row = FooterRow(fixture);
                Assert.Equal("3", row[4]);
                Assert.Equal("Mapped", row[5]);
                Assert.StartsWith("Group Country_Pages", row[6], StringComparison.Ordinal);
                ChecksPass(result);

                // The places in Country's own order (ascending): France 1, Germany 2, Italy 3, Spain 4, UK 5 - pages 1, 1, 1, 2, 2.
                object code = ReportCode(rdl);
                int Place(string current) => (int)Call(code, "crGroupRank", "Country", "", Countries, Countries, current, "", false, -1, false, false, false);
                Assert.Equal(new[] { 1, 2, 3, 4, 5 }, new[] { "France", "Germany", "Italy", "Spain", "UK" }.Select(Place));
                // Descending, and in data order.
                Assert.Equal(5, (int)Call(code, "crGroupRank", "Desc", "", Countries, Countries, "France", "", true, -1, false, false, false));
                Assert.Equal(4, (int)Call(code, "crGroupRank", "Data", "", Countries, Countries, "Spain", "None", false, -1, false, false, false));
            }
        }

        [Fact]
        public void NGroupsPerPageWithTheTopPercentDiscardedKeepTheTopGroupsOnThePageGroup()
        {
            using (var fixture = new Fixture(Name))
            {
                RdlResult result = MapEdited(fixture, main =>
                {
                    SortByBalance("TopNPercentage", 40, discardOthers: true)(main);
                    GroupsPerPage(2)(main);
                });
                XDocument rdl = Rdl(fixture);
                string ds = "\"" + DataSet(rdl) + "\"";

                // A TopPercent filter on Country would keep 40 percent of each page's groups: the page group keeps the
                // top groups (place above 0) instead.
                XElement country = Group(rdl, "Country");
                Assert.Null(country.Element(Ns + "Filters"));
                XElement pages = Group(rdl, "Country_Pages");
                string place = "Code.crGroupRank(\"Country\", \"\", LookupSet(\"\", \"\", Fields!Country.Value, " + ds + "), " +
                               "LookupSet(\"\", \"\", Fields!Balance.Value, " + ds + "), Fields!Country.Value, \"Sum\", True, 40, True, False, False)";
                Assert.Equal("=Ceiling(" + place + " / 2)", GroupExpression(pages));
                XElement filter = pages.Element(Ns + "Filters").Elements(Ns + "Filter").Single();
                Assert.Equal("GreaterThan", filter.Element(Ns + "Operator").Value);
                Assert.Equal("0", filter.Element(Ns + "FilterValues").Element(Ns + "FilterValue").Value);

                string[] row = FooterRow(fixture);
                Assert.Equal("Approximated", row[5]);
                Assert.Contains("in place of the group's TopPercent filter", row[7], StringComparison.Ordinal);
                ChecksPass(result);

                // By balance, largest first: UK 1, Germany 2 (40 percent of 5 is 2); the rest place 0 and are filtered out.
                object code = ReportCode(rdl);
                int Place(string current) => (int)Call(code, "crGroupRank", "Country", "", Countries, Balances, current, "Sum", true, 40, true, false, false);
                Assert.Equal(new[] { 0, 2, 0, 0, 1 }, new[] { "France", "Germany", "Italy", "Spain", "UK" }.Select(Place));
                // With the others kept, they are one group after the kept ones.
                Assert.Equal(3, (int)Call(code, "crGroupRank", "Others", "", Countries, Balances, "Spain", "Sum", true, 40, true, true, false));
            }
        }
    }
}
