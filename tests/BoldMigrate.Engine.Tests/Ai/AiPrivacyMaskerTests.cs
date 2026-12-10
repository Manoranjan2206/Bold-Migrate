using System.Text;
using System.Xml.Linq;
using BoldMigrate.Engine.Ai;
using Xunit;

namespace BoldMigrate.Engine.Tests.Ai;

public sealed class AiPrivacyMaskerTests
{
    private const string SampleRdlWithSecrets = """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition" xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner">
          <DataSources>
            <DataSource Name="ProdSql">
              <ConnectionProperties>
                <DataProvider>SQL</DataProvider>
                <ConnectString>Data Source=prod-db.corp.local;Initial Catalog=FinanceLedger;User ID=svc_report;Password=UltraSecretP@ss123!</ConnectString>
              </ConnectionProperties>
            </DataSource>
          </DataSources>
          <DataSets>
            <DataSet Name="InvoiceRows">
              <Query>
                <DataSourceName>ProdSql</DataSourceName>
                <CommandText>SELECT CustomerSSN, InvoiceTotal FROM dbo.Invoices WHERE TenantCode = 'ACME-CORP' AND ContactEmail = 'cfo@acme.com'</CommandText>
              </Query>
              <Fields>
                <Field Name="CustomerSSN"><DataField>CustomerSSN</DataField></Field>
                <Field Name="InvoiceTotal"><DataField>InvoiceTotal</DataField></Field>
              </Fields>
            </DataSet>
          </DataSets>
          <ReportParameters>
            <ReportParameter Name="TenantFilter">
              <DataType>String</DataType>
              <Prompt>Tenant Filter</Prompt>
            </ReportParameter>
          </ReportParameters>
          <ReportSections>
            <ReportSection>
              <Body>
                <ReportItems>
                  <Textbox Name="txtHeader">
                    <Paragraphs>
                      <Paragraph>
                        <TextRuns>
                          <TextRun>
                            <Value>Acme Confidential Revenue Report</Value>
                          </TextRun>
                        </TextRuns>
                      </Paragraph>
                    </Paragraphs>
                    <Top>0.1in</Top><Left>0.1in</Left><Height>0.25in</Height><Width>4in</Width>
                  </Textbox>
                  <Textbox Name="txtAmount">
                    <Paragraphs>
                      <Paragraph>
                        <TextRuns>
                          <TextRun>
                            <Value>=Parameters!TenantFilter.Value &amp; ": " &amp; Fields!InvoiceTotal.Value</Value>
                          </TextRun>
                        </TextRuns>
                      </Paragraph>
                    </Paragraphs>
                    <Top>0.5in</Top><Left>0.1in</Left><Height>0.25in</Height><Width>2in</Width>
                  </Textbox>
                </ReportItems>
                <Height>2in</Height>
              </Body>
              <Width>8in</Width>
              <Page><PageWidth>8.5in</PageWidth><PageHeight>11in</PageHeight></Page>
            </ReportSection>
          </ReportSections>
        </Report>
        """;

    [Fact]
    public void Tier1AndTier2StripSecretsPseudonymizeIdentifiersAndRemapCleanly()
    {
        var doc = RdlEditApplier.Load(Encoding.UTF8.GetBytes(SampleRdlWithSecrets), out var loadErr);
        Assert.Null(loadErr);
        Assert.NotNull(doc);

        var session = new AiMaskSession(new AiMaskOptions(StrictMasking: true, MaskFieldAndParameterNames: true, MaskStaticTextLiterals: true));
        var (outbound, maskedDataSets) = session.PrepareRdl(doc!);

        Assert.True(session.MaskedTokenCount > 0);

        // Secrets & connection details never leave the host.
        Assert.DoesNotContain("UltraSecretP@ss123!", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("prod-db.corp.local", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("FinanceLedger", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("svc_report", outbound, StringComparison.Ordinal);
        Assert.Contains(RdlEditApplier.WithheldMarker, outbound, StringComparison.Ordinal);

        // Tier 2 pseudonymizes field names, parameter names, expressions, emails, SQL string literals, and static text literals.
        Assert.DoesNotContain("Fields!CustomerSSN", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("Fields!InvoiceTotal", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("<Field Name=\"CustomerSSN\">", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("<Field Name=\"InvoiceTotal\">", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("TenantFilter", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("ACME-CORP", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("cfo@acme.com", outbound, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme Confidential Revenue Report", outbound, StringComparison.Ordinal);

        // Masked DataSet inventory contains masked field tokens matching the RDL.
        Assert.True(maskedDataSets.ContainsKey("InvoiceRows"));
        var maskedFields = maskedDataSets["InvoiceRows"];
        Assert.Equal(2, maskedFields.Count);
        Assert.All(maskedFields, f => Assert.StartsWith("__FLD_", f, StringComparison.Ordinal));

        var amountToken = maskedFields[1]; // corresponds to InvoiceTotal
        var paramToken = session.TokenMap.First(kv => kv.Value == "TenantFilter").Key;

        // Error logs referencing host/DB/path/Fields are masked using the exact same session mapping.
        var maskedErr = session.MaskExternalText(
            @"Login failed on prod-db.corp.local for database FinanceLedger, path C:\Secrets\key.pfx, expression Fields!CustomerSSN.Value");
        Assert.DoesNotContain("prod-db.corp.local", maskedErr, StringComparison.Ordinal);
        Assert.DoesNotContain("FinanceLedger", maskedErr, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Secrets\key.pfx", maskedErr, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomerSSN", maskedErr, StringComparison.Ordinal);

        // When AI responds referencing the masked tokens, UnmaskEdit deterministically remaps back.
        var edit = new RdlEdit(
            Operation: RdlEditApplier.SetValue,
            ItemName: "txtAmount",
            ChildPath: "Paragraphs/Paragraph/TextRuns/TextRun/Value",
            Property: "",
            Value: $"=Parameters!{paramToken}.Value & \" = \" & FormatCurrency(Fields!{amountToken}.Value)",
            Xml: "",
            Finding: $"Missing format on {amountToken}",
            Reason: "Format currency");

        var (unmasked, unmaskErr) = session.UnmaskEdit(edit);
        Assert.Null(unmaskErr);
        Assert.Contains("Parameters!TenantFilter.Value", unmasked.Value, StringComparison.Ordinal);
        Assert.Contains("Fields!InvoiceTotal.Value", unmasked.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void UnmaskEditRejectsUnknownOrHallucinatedMaskTokens()
    {
        var doc = RdlEditApplier.Load(Encoding.UTF8.GetBytes(SampleRdlWithSecrets), out _)!;
        var session = new AiMaskSession(new AiMaskOptions(StrictMasking: true));
        _ = session.PrepareRdl(doc);

        var forged = new RdlEdit(
            Operation: RdlEditApplier.SetValue,
            ItemName: "txtAmount",
            ChildPath: "Paragraphs/Paragraph/TextRuns/TextRun/Value",
            Property: "",
            Value: "=Fields!__FLD_999__.Value",
            Xml: "",
            Finding: "Test",
            Reason: "Test");

        var (_, error) = session.UnmaskEdit(forged);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Contains("__FLD_999__", error, StringComparison.Ordinal);
    }

    [Fact]
    public void SkeletonExtractorCondensesOversizedRdlWhilePreservingFocusedItemsAndDataSets()
    {
        var doc = RdlEditApplier.Load(Encoding.UTF8.GetBytes(SampleRdlWithSecrets), out _)!;
        var session = new AiMaskSession(new AiMaskOptions(StrictMasking: false));
        var (outbound, _) = session.PrepareRdl(doc);

        // Inflate many dummy textboxes so total exceeds tiny maxBytes budget
        var filler = new StringBuilder();
        for (var i = 0; i < 40; i++)
        {
            filler.Append($"<Textbox Name=\"txtFiller{i}\"><Top>{i}in</Top><Left>0in</Left><Width>1in</Width><Height>0.2in</Height></Textbox>");
        }
        var bigRdl = outbound.Replace("</ReportItems>", filler + "</ReportItems>", StringComparison.Ordinal);

        var focused = RdlSkeletonExtractor.ExtractFocusedContext(bigRdl, ["txtAmount"], maxBytes: 2500);

        Assert.Contains("ReportLayoutSummary", focused, StringComparison.Ordinal);
        Assert.Contains("txtAmount", focused, StringComparison.Ordinal);
        Assert.Contains("InvoiceRows", focused, StringComparison.Ordinal);
    }
}
