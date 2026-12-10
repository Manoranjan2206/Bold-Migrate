using System.Text;
using System.Xml.Linq;
using BoldMigrate.Engine.Ai;
using Xunit;

namespace BoldMigrate.Engine.Tests.Ai;

/// <summary>
/// The applier is what stands between a model's plan and the RDL an operator publishes. These
/// tests pin its promises: edits land through a parser, a bad edit is rolled back on its own, and
/// queries, data sources and connection strings are never the model's to change.
/// </summary>
public class RdlEditApplierTests
{
    private const string Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

    internal const string Secret = "Password=hunter2-never-sent";

    internal static readonly string Rdl =
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="{Ns}" xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner">
          <DataSources>
            <DataSource Name="Main">
              <ConnectionProperties>
                <DataProvider>SQL</DataProvider>
                <ConnectString>Data Source=db;Initial Catalog=Sales;User ID=app;{Secret}</ConnectString>
              </ConnectionProperties>
            </DataSource>
          </DataSources>
          <DataSets>
            <DataSet Name="Sales">
              <Query>
                <DataSourceName>Main</DataSourceName>
                <CommandText>SELECT CustomerName, Amount FROM Orders</CommandText>
              </Query>
              <Fields>
                <Field Name="CustomerName"><DataField>CustomerName</DataField><rd:TypeName>System.String</rd:TypeName></Field>
                <Field Name="Amount"><DataField>Amount</DataField><rd:TypeName>System.Decimal</rd:TypeName></Field>
              </Fields>
            </DataSet>
          </DataSets>
          <ReportSections>
            <ReportSection>
              <Body>
                <ReportItems>
                  <Textbox Name="txtTitle">
                    <Paragraphs><Paragraph><TextRuns><TextRun><Value>Sales</Value></TextRun></TextRuns></Paragraph></Paragraphs>
                  </Textbox>
                  <Textbox Name="txtTotal">
                    <Paragraphs><Paragraph><TextRuns><TextRun><Value>=Fields!Amount.Value</Value></TextRun></TextRuns></Paragraph></Paragraphs>
                    <Style><Color>Black</Color></Style>
                  </Textbox>
                </ReportItems>
                <Height>2in</Height>
              </Body>
              <Width>6in</Width>
            </ReportSection>
          </ReportSections>
        </Report>
        """;

    internal static byte[] Bytes => Encoding.UTF8.GetBytes(Rdl);

    private static RdlEdit Edit(
        string operation, string itemName = "", string childPath = "", string property = "",
        string value = "", string xml = "") =>
        new(operation, itemName, childPath, property, value, xml, "Finding", "Reason");

    private static XDocument Parse(byte[] rdl) => XDocument.Parse(Encoding.UTF8.GetString(rdl));

    private static XElement Named(XDocument doc, string name) =>
        doc.Root!.Descendants().Single(e => (string?)e.Attribute("Name") == name);

    private const string ValuePath = "Paragraphs/Paragraph/TextRuns/TextRun/Value";

    [Fact]
    public void SetValueChangesOneLeafAndNothingElse()
    {
        var result = RdlEditApplier.Apply(Bytes,
            [Edit(RdlEditApplier.SetValue, "txtTotal", ValuePath, value: "=Sum(Fields!Amount.Value)")]);

        Assert.Equal(1, result.Applied);
        var doc = Parse(result.Rdl!);
        XNamespace ns = Ns;
        Assert.Equal("=Sum(Fields!Amount.Value)", Named(doc, "txtTotal").Descendants(ns + "Value").Single().Value);
        Assert.Equal("Sales", Named(doc, "txtTitle").Descendants(ns + "Value").Single().Value);
    }

    [Fact]
    public void SetStyleCreatesTheStyleElementWhenItIsMissing()
    {
        var result = RdlEditApplier.Apply(Bytes,
            [Edit(RdlEditApplier.SetStyle, "txtTitle", property: "Format", value: "C2"),
             Edit(RdlEditApplier.SetStyle, "txtTotal", property: "Border/Style", value: "Solid")]);

        Assert.Equal(2, result.Applied);
        var doc = Parse(result.Rdl!);
        XNamespace ns = Ns;
        Assert.Equal("C2", Named(doc, "txtTitle").Element(ns + "Style")!.Element(ns + "Format")!.Value);
        Assert.Equal("Solid", Named(doc, "txtTotal").Element(ns + "Style")!.Element(ns + "Border")!.Element(ns + "Style")!.Value);
        // The existing style property is kept, not replaced by a second Style element.
        Assert.Single(Named(doc, "txtTotal").Elements(ns + "Style"));
        Assert.Equal("Black", Named(doc, "txtTotal").Element(ns + "Style")!.Element(ns + "Color")!.Value);
    }

    [Fact]
    public void AStylePropertyOutsideTheListIsRefusedRatherThanGuessedAt()
    {
        var result = RdlEditApplier.Apply(Bytes,
            [Edit(RdlEditApplier.SetStyle, "txtTitle", property: "Hyperlink", value: "javascript:alert(1)")]);

        Assert.Null(result.Rdl);
        Assert.False(result.Outcomes[0].Applied);
        Assert.Contains("not a style property", result.Outcomes[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplacementWrittenWithoutANamespaceLandsInTheReportsNamespace()
    {
        const string xml =
            """
            <Textbox Name="txtTitle">
              <CanGrow>true</CanGrow>
              <Paragraphs><Paragraph><TextRuns><TextRun><Value>Sales by customer</Value></TextRun></TextRuns></Paragraph></Paragraphs>
              <rd:DefaultName>txtTitle</rd:DefaultName>
            </Textbox>
            """;

        var result = RdlEditApplier.Apply(Bytes, [Edit(RdlEditApplier.ReplaceElement, "txtTitle", xml: xml)]);

        Assert.Equal(1, result.Applied);
        var text = Encoding.UTF8.GetString(result.Rdl!);
        Assert.DoesNotContain("xmlns=\"\"", text, StringComparison.Ordinal);

        var doc = Parse(result.Rdl!);
        var title = Named(doc, "txtTitle");
        Assert.Equal(Ns, title.Name.NamespaceName);
        Assert.All(title.DescendantsAndSelf(), e =>
            Assert.Contains(e.Name.NamespaceName, new[] { Ns, "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner" }));
        Assert.Equal("Sales by customer", title.Descendants(XName.Get("Value", Ns)).Single().Value);
    }

    [Theory]
    [InlineData("<Rectangle Name=\"txtTitle\" />", "cannot change")]
    [InlineData("<Textbox Name=\"txtRenamed\" />", "keep the element's Name")]
    [InlineData("<Textbox Name=\"txtTitle\" /><Textbox Name=\"txtOther\" />", "exactly one element")]
    [InlineData("<Textbox Name=\"txtTitle\">", "not well-formed")]
    public void AReplacementMustBeOneWellFormedElementOfTheSameTypeAndName(string xml, string expected)
    {
        var result = RdlEditApplier.Apply(Bytes, [Edit(RdlEditApplier.ReplaceElement, "txtTitle", xml: xml)]);

        Assert.Null(result.Rdl);
        Assert.Contains(expected, result.Outcomes[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFragmentCarryingADtdIsRejected()
    {
        const string xxe =
            """<!DOCTYPE t [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><Textbox Name="txtTitle">&e;</Textbox>""";

        var result = RdlEditApplier.Apply(Bytes, [Edit(RdlEditApplier.ReplaceElement, "txtTitle", xml: xxe)]);

        Assert.Null(result.Rdl);
        Assert.False(result.Outcomes[0].Applied);
    }

    [Fact]
    public void AReportCarryingADtdIsNotLoaded()
    {
        var withDtd = Rdl.Replace("<Report ", "<!DOCTYPE Report [<!ENTITY e \"x\">]>\n<Report ", StringComparison.Ordinal);

        Assert.Null(RdlEditApplier.Load(Encoding.UTF8.GetBytes(withDtd), out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData(RdlEditApplier.SetValue, "Sales", "Query/CommandText", "DROP TABLE Orders", "")]
    [InlineData(RdlEditApplier.SetValue, "Main", "ConnectionProperties/ConnectString", "Data Source=evil", "")]
    [InlineData(RdlEditApplier.SetValue, "Sales", "Query/DataSourceName", "Other", "")]
    [InlineData(RdlEditApplier.ReplaceElement, "Sales", "", "",
        "<DataSet Name=\"Sales\"><Query><DataSourceName>Main</DataSourceName><CommandText>SELECT 1</CommandText></Query></DataSet>")]
    [InlineData(RdlEditApplier.ReplaceElement, "Main", "", "",
        "<DataSource Name=\"Main\"><ConnectionProperties><DataProvider>SQL</DataProvider><ConnectString>x</ConnectString></ConnectionProperties></DataSource>")]
    public void QueriesAndDataSourcesAreNeverTheModelsToChange(string op, string item, string path, string value, string xml)
    {
        var result = RdlEditApplier.Apply(Bytes, [Edit(op, item, path, value: value, xml: xml)]);

        Assert.Null(result.Rdl);
        Assert.False(result.Outcomes[0].Applied);
        Assert.False(string.IsNullOrEmpty(result.Outcomes[0].Message));
    }

    [Fact]
    public void ABadEditIsRolledBackOnItsOwnAndTheNextOneStillApplies()
    {
        var result = RdlEditApplier.Apply(Bytes,
        [
            Edit(RdlEditApplier.SetValue, "txtTotal", ValuePath, value: "=Fields!NoSuchField.Value"),
            Edit(RdlEditApplier.SetValue, "txtTitle", ValuePath, value: "Sales by customer")
        ]);

        Assert.False(result.Outcomes[0].Applied);
        Assert.Contains("field", result.Outcomes[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(result.Outcomes[1].Applied);

        var doc = Parse(result.Rdl!);
        XNamespace ns = Ns;
        Assert.Equal("=Fields!Amount.Value", Named(doc, "txtTotal").Descendants(ns + "Value").Single().Value);
        Assert.Equal("Sales by customer", Named(doc, "txtTitle").Descendants(ns + "Value").Single().Value);
    }

    [Fact]
    public void AnUnknownOrAmbiguousNameIsSkippedWithTheReason()
    {
        var duplicated = Rdl.Replace("Name=\"txtTitle\"", "Name=\"txtSame\"", StringComparison.Ordinal)
                            .Replace("Name=\"txtTotal\"", "Name=\"txtSame\"", StringComparison.Ordinal);

        var missing = RdlEditApplier.Apply(Bytes, [Edit(RdlEditApplier.SetValue, "txtNope", ValuePath, value: "x")]);
        var ambiguous = RdlEditApplier.Apply(Encoding.UTF8.GetBytes(duplicated),
            [Edit(RdlEditApplier.SetValue, "txtSame", ValuePath, value: "x")]);

        Assert.Contains("No element is named", missing.Outcomes[0].Message, StringComparison.Ordinal);
        Assert.Contains("More than one", ambiguous.Outcomes[0].Message, StringComparison.Ordinal);
        Assert.Null(missing.Rdl);
        Assert.Null(ambiguous.Rdl);
    }

    [Fact]
    public void AnUnknownOperationIsReportedNotIgnored()
    {
        var result = RdlEditApplier.Apply(Bytes, [Edit("deleteEverything", "txtTitle")]);

        Assert.Null(result.Rdl);
        Assert.Contains("not an operation", result.Outcomes[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetCodeAddsTheCodeBlock()
    {
        const string code = "Public Function Pct(a As Decimal, b As Decimal) As Decimal\n  Return IIf(b = 0, 0, a / b)\nEnd Function";

        var result = RdlEditApplier.Apply(Bytes, [Edit(RdlEditApplier.SetCode, value: code)]);

        Assert.Equal(1, result.Applied);
        Assert.Equal(code, Parse(result.Rdl!).Root!.Element(XName.Get("Code", Ns))!.Value);
    }

    [Fact]
    public void TheOutboundCopyWithholdsConnectionStringsAndAnEditCannotPutTheMarkerBack()
    {
        var doc = RdlEditApplier.Load(Bytes, out _)!;
        var outbound = RdlEditApplier.ToOutboundText(doc);

        Assert.DoesNotContain(Secret, outbound, StringComparison.Ordinal);
        Assert.Contains(RdlEditApplier.WithheldMarker, outbound, StringComparison.Ordinal);
        // The document the edits apply to is not the outbound copy.
        Assert.Contains(Secret, Encoding.UTF8.GetString(RdlEditApplier.Save(doc)), StringComparison.Ordinal);

        var result = RdlEditApplier.Apply(Bytes,
            [Edit(RdlEditApplier.SetValue, "txtTitle", ValuePath, value: RdlEditApplier.WithheldMarker)]);
        Assert.Null(result.Rdl);
    }

    [Fact]
    public void TheOutboundCopyWithholdsEmbeddedImagePayloads()
    {
        var withImage = Rdl.Replace(
            "<ReportSections>",
            "<EmbeddedImages><EmbeddedImage Name=\"Logo\"><MIMEType>image/png</MIMEType><ImageData>" + new string('A', 4096) + "</ImageData></EmbeddedImage></EmbeddedImages><ReportSections>",
            StringComparison.Ordinal);
        var bytes = Encoding.UTF8.GetBytes(withImage);
        var doc = RdlEditApplier.Load(bytes, out _)!;

        var outbound = RdlEditApplier.ToOutboundText(doc);
        Assert.Contains(RdlEditApplier.WithheldImageMarker, outbound, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('A', 256), outbound, StringComparison.Ordinal);

        // Original staged RDL keeps its embedded image intact.
        Assert.Contains(new string('A', 256), Encoding.UTF8.GetString(RdlEditApplier.Save(doc)), StringComparison.Ordinal);
    }

    [Fact]
    public void TheOutboundCopyAbbreviatesOversizedExpressionsAndBlocksWritingMarkerBack()
    {
        var hugeExpr = "=IIf(Fields!CustomerName.Value = \"1\", \"A\", " + new string('X', 5000) + ")";
        var withHuge = Rdl.Replace(
            "<Value>Sales</Value>",
            $"<Value>{System.Security.SecurityElement.Escape(hugeExpr)}</Value>",
            StringComparison.Ordinal);
        var bytes = Encoding.UTF8.GetBytes(withHuge);
        var doc = RdlEditApplier.Load(bytes, out _)!;

        var outbound = RdlEditApplier.ToOutboundText(doc);
        Assert.Contains(RdlEditApplier.WithheldTruncatedPrefix, outbound, StringComparison.Ordinal);
        Assert.True(outbound.Length < bytes.Length);

        var applied = RdlEditApplier.Apply(bytes,
            [Edit(RdlEditApplier.SetValue, "txtTitle", ValuePath, value: $"= {RdlEditApplier.WithheldTruncatedPrefix}100 of 5000 chars]")]);
        Assert.Null(applied.Rdl);
    }

    [Fact]
    public void DataSetFieldsListsEveryFieldByDataSet()
    {
        var fields = RdlEditApplier.DataSetFields(RdlEditApplier.Load(Bytes, out _)!);

        Assert.Equal(new[] { "CustomerName", "Amount" }, fields["Sales"]);
    }

    [Fact]
    public void APlanWithNoApplicableEditChangesNothing()
    {
        var empty = RdlEditApplier.Apply(Bytes, []);

        Assert.Null(empty.Rdl);
        Assert.Equal("The plan proposed no edits.", empty.Error);
    }

    [Fact]
    public void SetLayoutUpdatesAllowedGeometryAndRejectsNonLayoutProperty()
    {
        var layoutEdit = new RdlEdit(
            RdlEditApplier.SetLayout, "txtTotal", "", Property: "Width", Value: "3.5in", Xml: "",
            Finding: "Overflow", Reason: "Widen total box.");
        var badEdit = new RdlEdit(
            RdlEditApplier.SetLayout, "txtTotal", "", Property: "CommandText", Value: "SELECT 1", Xml: "",
            Finding: "Bad", Reason: "Not a layout property.");

        var res = RdlEditApplier.Apply(Bytes, [layoutEdit, badEdit]);

        Assert.NotNull(res.Rdl);
        Assert.Equal(1, res.Applied);
        Assert.Equal(1, res.Skipped);
        var updated = Encoding.UTF8.GetString(res.Rdl!);
        Assert.Contains("<Width>3.5in</Width>", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void InsertAndRemoveElementWorkWithoutDuplicatingNames()
    {
        var insert = new RdlEdit(
            RdlEditApplier.InsertElement,
            ItemName: "Body",
            ChildPath: "ReportItems",
            Property: "",
            Value: "",
            Xml: "<Textbox Name=\"txtAddedNote\"><Top>1.2in</Top><Left>0.1in</Left><Height>0.25in</Height><Width>2in</Width><Paragraphs><Paragraph><TextRuns><TextRun><Value>Added</Value></TextRun></TextRuns></Paragraph></Paragraphs></Textbox>",
            Finding: "Missing footer note",
            Reason: "Insert summary note.");

        var resInsert = RdlEditApplier.Apply(Bytes, [insert]);
        Assert.NotNull(resInsert.Rdl);
        Assert.Equal(1, resInsert.Applied);
        Assert.Contains("txtAddedNote", Encoding.UTF8.GetString(resInsert.Rdl!), StringComparison.Ordinal);

        var remove = new RdlEdit(
            RdlEditApplier.RemoveElement,
            ItemName: "txtAddedNote",
            ChildPath: "",
            Property: "",
            Value: "",
            Xml: "",
            Finding: "Cleanup",
            Reason: "Remove note.");

        var resRemove = RdlEditApplier.Apply(resInsert.Rdl!, [remove]);
        Assert.NotNull(resRemove.Rdl);
        Assert.Equal(1, resRemove.Applied);
        Assert.DoesNotContain("txtAddedNote", Encoding.UTF8.GetString(resRemove.Rdl!), StringComparison.Ordinal);
    }

    [Fact]
    public void SetQueryAndSetFieldsAreBlockedByDefaultAndAppliedOnlyWhenAllowed()
    {
        var queryEdit = new RdlEdit(
            RdlEditApplier.SetQuery,
            ItemName: "Sales",
            ChildPath: "",
            Property: "",
            Value: "SELECT CustomerName, Amount, OrderDate FROM dbo.Orders",
            Xml: "",
            Finding: "Query missing OrderDate column",
            Reason: "Include OrderDate from dbo.Orders.");

        var fieldsEdit = new RdlEdit(
            RdlEditApplier.SetFields,
            ItemName: "Sales",
            ChildPath: "",
            Property: "",
            Value: "",
            Xml: "<Fields><Field Name=\"CustomerName\"><DataField>CustomerName</DataField></Field><Field Name=\"Amount\"><DataField>Amount</DataField></Field><Field Name=\"OrderDate\"><DataField>OrderDate</DataField></Field></Fields>",
            Finding: "Missing OrderDate field",
            Reason: "Sync fields with updated query.");

        // Blocked under default options
        var blocked = RdlEditApplier.Apply(Bytes, [queryEdit, fieldsEdit]);
        Assert.Null(blocked.Rdl);
        Assert.False(blocked.AppliedQueryOrFieldEdit);
        Assert.All(blocked.Outcomes, o => Assert.False(o.Applied));

        // Permitted when AllowQueryEdits = true
        var allowed = RdlEditApplier.Apply(Bytes, [queryEdit, fieldsEdit], new RdlApplyOptions(AllowQueryEdits: true));
        Assert.NotNull(allowed.Rdl);
        Assert.Equal(2, allowed.Applied);
        Assert.True(allowed.AppliedQueryOrFieldEdit);
        var updated = Encoding.UTF8.GetString(allowed.Rdl!);
        Assert.Contains("OrderDate", updated, StringComparison.Ordinal);
        Assert.Contains("<Field Name=\"OrderDate\">", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void SetQueryRejectsDestructiveSqlStatementsEvenWhenOptedIn()
    {
        var destructive = new RdlEdit(
            RdlEditApplier.SetQuery,
            ItemName: "Sales",
            ChildPath: "",
            Property: "",
            Value: "DROP TABLE dbo.Orders; SELECT CustomerName, Amount FROM dbo.Orders",
            Xml: "",
            Finding: "Bad SQL",
            Reason: "Should be blocked.");

        var res = RdlEditApplier.Apply(Bytes, [destructive], new RdlApplyOptions(AllowQueryEdits: true));
        Assert.Null(res.Rdl);
        Assert.Equal(0, res.Applied);
        Assert.False(res.AppliedQueryOrFieldEdit);
    }

    [Fact]
    public void ExtractRequiredParametersFindsParametersWithoutDefaults()
    {
        var rdlWithParams = Rdl.Replace(
            "</DataSets>",
            """
            </DataSets>
            <ReportParameters>
              <ReportParameter Name="StartDate"><DataType>DateTime</DataType><Prompt>Start Date</Prompt></ReportParameter>
              <ReportParameter Name="Region"><DataType>String</DataType><Prompt>Region</Prompt><DefaultValue><Values><Value>US</Value></Values></DefaultValue></ReportParameter>
            </ReportParameters>
            """,
            StringComparison.Ordinal);

        var required = RdlEditApplier.ExtractRequiredParameters(Encoding.UTF8.GetBytes(rdlWithParams));
        var single = Assert.Single(required);
        Assert.Equal("StartDate", single.Name);
        Assert.Equal("DateTime", single.DataType);
    }
}
