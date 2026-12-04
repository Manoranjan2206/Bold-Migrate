using System.Text;
using BoldMigrate.Engine.Transform;

namespace BoldMigrate.Engine.Tests;

/// <summary>
/// Report-level connections - the ones written inside an RDL. Every Crystal-converted report has
/// only these, and before this scanner existed they travelled to Bold Reports pointing at whatever
/// server the source environment used, with no UI that could even list them.
/// </summary>
public class EmbeddedDataSourceScannerTests
{
    private const string Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";

    private static byte[] Rdl(string dataSources) => Encoding.UTF8.GetBytes(
        $"<Report xmlns=\"{Ns}\"><DataSources>{dataSources}</DataSources></Report>");

    private static string Embedded(string name, string connect, string provider = "SQL", string? integrated = null) =>
        $"<DataSource Name=\"{name}\"><ConnectionProperties>" +
        $"<DataProvider>{provider}</DataProvider><ConnectString>{connect}</ConnectString>" +
        (integrated == null ? "" : $"<IntegratedSecurity>{integrated}</IntegratedSecurity>") +
        "</ConnectionProperties></DataSource>";

    [Fact]
    public void AnEmbeddedConnectionIsFoundWithItsServerAndDatabaseReadOut()
    {
        var found = EmbeddedDataSourceScanner.Read(
            Rdl(Embedded("CrystalDb", "Data Source=sql-prod01;Initial Catalog=Sales;User ID=app;Password=hunter2")));

        var ds = Assert.Single(found);
        Assert.Equal("CrystalDb", ds.DataSourceName);
        Assert.Equal("SQL", ds.Provider);
        Assert.Equal("sql-prod01", ds.Server);
        Assert.Equal("Sales", ds.Database);
        Assert.False(ds.IntegratedSecurity);
    }

    [Fact]
    public void AnEmbeddedConnectionKeepsItsPasswordForTheUploadButNeverForDisplay()
    {
        var found = EmbeddedDataSourceScanner.Read(
            Rdl(Embedded("Db", "Server=sql01;Database=Sales;User ID=app;Password=hunter2")));

        // The upload needs the real string to create the matching server-side data source...
        Assert.Contains("hunter2", found[0].ConnectString);
        // ...and nothing that reaches a response body, a log line or a screen may carry it.
        Assert.DoesNotContain("hunter2", found[0].Redacted().ConnectString);
    }

    [Fact]
    public void ASharedReferenceIsNotAnEmbeddedConnection()
    {
        // It already has a home in the Discovered Data Sources drawer; listing it twice would ask
        // the operator to configure the same credentials in two places.
        var found = EmbeddedDataSourceScanner.Read(Rdl(
            "<DataSource Name=\"Shared\"><DataSourceReference>/Shared/Sales</DataSourceReference></DataSource>" +
            Embedded("Inline", "Server=sql01;Database=Sales")));

        Assert.Equal("Inline", Assert.Single(found).DataSourceName);
    }

    [Theory]
    [InlineData("Server=sql01;Integrated Security=SSPI")]
    [InlineData("Server=sql01;Integrated Security=true")]
    [InlineData("Server=sql01;Trusted_Connection=yes")]
    public void IntegratedSecurityIsRecognisedFromTheConnectionStringAsWellAsTheElement(string connect) =>
        Assert.True(EmbeddedDataSourceScanner.Read(Rdl(Embedded("Db", connect)))[0].IntegratedSecurity);

    [Fact]
    public void IntegratedSecurityIsAlsoRecognisedFromItsOwnElement() =>
        Assert.True(EmbeddedDataSourceScanner.Read(
            Rdl(Embedded("Db", "Server=sql01", integrated: "true")))[0].IntegratedSecurity);

    [Fact]
    public void AFileThatWillNotParseListsNothingRatherThanThrowing()
    {
        Assert.Empty(EmbeddedDataSourceScanner.Read(Encoding.UTF8.GetBytes("<Report><broken")));
        Assert.Empty(EmbeddedDataSourceScanner.Read(Array.Empty<byte>()));
    }

    [Fact]
    public void ADocumentTypeDeclarationIsRefusedRatherThanResolved()
    {
        // XXE: an RDL is attacker-controlled input as far as this process is concerned.
        var hostile = Encoding.UTF8.GetBytes(
            "<!DOCTYPE Report [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>" +
            $"<Report xmlns=\"{Ns}\"><DataSources>{Embedded("Db", "&xxe;")}</DataSources></Report>");

        Assert.Empty(EmbeddedDataSourceScanner.Read(hostile));
    }

    [Fact]
    public void RemappingTheServerRewritesOnlyTheServerKey()
    {
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Db", "Data Source=sales;Initial Catalog=sales;User ID=app")),
            new EmbeddedDataSourceScanner.RemapRequest(FindServer: "sales", ReplaceServer: "sql-new"));

        Assert.NotNull(result.Rewritten);
        var after = Encoding.UTF8.GetString(result.Rewritten!);
        Assert.Contains("Data Source=sql-new", after);
        // A database that happens to share the server's name must not be dragged along with it.
        Assert.Contains("Initial Catalog=sales", after);
    }

    [Fact]
    public void RemappingIsCaseInsensitiveOnTheValueItLooksFor()
    {
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Db", "Server=SQL-PROD01;Database=Sales")),
            new EmbeddedDataSourceScanner.RemapRequest(FindServer: "sql-prod01", ReplaceServer: "sql-uat"));

        Assert.Contains("Server=sql-uat", Encoding.UTF8.GetString(result.Rewritten!));
    }

    [Fact]
    public void NothingMatchingMeansNoRewrittenBytesAtAll()
    {
        // This is what lets a dry run and a real run share one method: the caller re-stages a report
        // only when there are bytes to write.
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Db", "Server=sql01;Database=Sales")),
            new EmbeddedDataSourceScanner.RemapRequest(FindServer: "nowhere", ReplaceServer: "elsewhere"));

        Assert.Null(result.Rewritten);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void ARemapCanBeLimitedToNamedDataSources()
    {
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Keep", "Server=sql01;Database=A") + Embedded("Change", "Server=sql01;Database=B")),
            new EmbeddedDataSourceScanner.RemapRequest(
                DataSourceNames: new[] { "Change" }, FindServer: "sql01", ReplaceServer: "sql02"));

        var change = Assert.Single(result.Changes);
        Assert.Equal("Change", change.DataSourceName);
        var after = Encoding.UTF8.GetString(result.Rewritten!);
        Assert.Contains("Server=sql02;Database=B", after);
        Assert.Contains("Server=sql01;Database=A", after);
    }

    [Fact]
    public void AChangeRowNeverCarriesThePasswordItRewroteAround()
    {
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Db", "Server=sql01;Database=Sales;Password=hunter2")),
            new EmbeddedDataSourceScanner.RemapRequest(FindServer: "sql01", ReplaceServer: "sql02"));

        var change = Assert.Single(result.Changes);
        Assert.DoesNotContain("hunter2", change.Before);
        Assert.DoesNotContain("hunter2", change.After);
        // The document itself still holds it: the remap changes the server, not the account.
        Assert.Contains("hunter2", Encoding.UTF8.GetString(result.Rewritten!));
    }

    [Fact]
    public void ARawFindAndReplaceIsThereForWhatTheKeyAwareRulesWillNotTouch()
    {
        var result = EmbeddedDataSourceScanner.Remap(
            Rdl(Embedded("Db", "Provider=SQLOLEDB;Data Source=old;Extended Properties=\"legacy\"")),
            new EmbeddedDataSourceScanner.RemapRequest(RawFind: "legacy", RawReplace: "current"));

        Assert.Contains("current", Encoding.UTF8.GetString(result.Rewritten!));
    }

    [Fact]
    public void TheCredentialKeyIsPerReportAndPerDataSource()
    {
        var report = Guid.NewGuid();
        var other = Guid.NewGuid();

        // A report can carry several embedded connections, each with its own account, so the catalog
        // item id alone would collapse them into one.
        Assert.NotEqual(
            EmbeddedDataSourceScanner.CredentialKey(report, "Sales"),
            EmbeddedDataSourceScanner.CredentialKey(report, "Finance"));
        Assert.NotEqual(
            EmbeddedDataSourceScanner.CredentialKey(report, "Sales"),
            EmbeddedDataSourceScanner.CredentialKey(other, "Sales"));
        Assert.Equal(
            EmbeddedDataSourceScanner.CredentialKey(report, "Sales"),
            EmbeddedDataSourceScanner.CredentialKey(report, "Sales"));
    }
}
