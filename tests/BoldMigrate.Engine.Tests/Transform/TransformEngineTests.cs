using System.Text;
using System.Xml.Linq;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Transform;
using Xunit;

namespace BoldMigrate.Engine.Tests.Transform;

public class TransformEngineTests
{
    private readonly TransformEngine _engine;

    public TransformEngineTests()
    {
        var loader = new CompatibilityRulesLoader();
        _engine = new TransformEngine(loader);
    }

    [Fact]
    public void Transform_StripsUtf8Bom()
    {
        var xml = "<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\" />";
        var xmlBytes = Encoding.UTF8.GetBytes(xml);
        var bomBytes = new byte[xmlBytes.Length + 3];
        bomBytes[0] = 0xEF; bomBytes[1] = 0xBB; bomBytes[2] = 0xBF;
        Array.Copy(xmlBytes, 0, bomBytes, 3, xmlBytes.Length);

        var result = _engine.TransformAndClassify(Guid.NewGuid(), bomBytes);

        Assert.True(result.Success);
        Assert.Contains(result.Actions, a => a.ActionCode == "TR-STRIP-BOM");
    }

    [Fact]
    public void Transform_RebindsDataSourceReference()
    {
        var xml = @"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"">
  <DataSources>
    <DataSource Name=""SalesDS"">
      <DataSourceReference>/Shared/SalesDataSource</DataSourceReference>
    </DataSource>
  </DataSources>
</Report>";

        var mappings = new Dictionary<string, string>
        {
            ["/Shared/SalesDataSource"] = "dest-ds-123"
        };

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml), dataSourceMappings: mappings);

        Assert.True(result.Success);
        Assert.Contains(result.Actions, a => a.ActionCode == "TR-REBIND-DS" && a.After == "dest-ds-123");
        var rewrittenXml = Encoding.UTF8.GetString(result.RewrittenBytes);
        Assert.Contains("dest-ds-123", rewrittenXml);
    }

    [Fact]
    public void Transform_CustomAssembly_ClassifiedAsNeedsReview()
    {
        var xml = @"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"">
  <CodeModules>
    <CodeModule>CustomReportingLib.Security, Version=1.0.0.0</CodeModule>
  </CodeModules>
</Report>";

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml));

        Assert.Equal(ReportBucket.NeedsReview, result.Bucket);
        Assert.Equal("CF-ASSEMBLY", result.BlockReasonCode);
    }

    [Fact]
    public void Transform_Subreport_ClassifiedWithFeatureTag()
    {
        var xml = @"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"">
  <Body>
    <ReportItems>
      <Subreport Name=""Sub1"">
        <ReportName>/Finance/Details</ReportName>
      </Subreport>
    </ReportItems>
  </Body>
</Report>";

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml));

        Assert.Contains("Subreport", result.FeatureTags);
        Assert.NotEqual(ReportBucket.Blocked, result.Bucket);
    }

    [Theory]
    // Already rooted: left exactly as it is, and no action is logged.
    [InlineData("/Finance/Details", "/Finance/Details", false)]
    // Path-shaped but not rooted: Bold Reports would not resolve it, so the slash is added.
    [InlineData("Finance/Details", "/Finance/Details", true)]
    // Bare name: Bold Reports resolves it within the containing folder, so rooting it would break it.
    [InlineData("Details", "Details", false)]
    // Windows and UNC paths belong to CrystalConversionService.RewriteLocalSubreportPaths.
    [InlineData(@"C:\work\out\Details.rdl", @"C:\work\out\Details.rdl", false)]
    [InlineData(@"\share\out\Details.rdl", @"\share\out\Details.rdl", false)]
    public void Transform_SubreportReportName_IsRootedOnlyWhenPathShaped(string input, string expected, bool actionLogged)
    {
        var xml = $@"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"">
  <Body>
    <ReportItems>
      <Subreport Name=""Sub1"">
        <ReportName>{System.Security.SecurityElement.Escape(input)}</ReportName>
      </Subreport>
    </ReportItems>
  </Body>
</Report>";

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml));

        Assert.True(result.Success);
        var doc = XDocument.Parse(Encoding.UTF8.GetString(result.RewrittenBytes).TrimStart('\uFEFF'));
        var reportName = doc.Descendants()
            .Where(e => e.Name.LocalName == "Subreport")
            .Elements()
            .Single(e => e.Name.LocalName == "ReportName")
            .Value;

        Assert.Equal(expected, reportName);
        Assert.Equal(actionLogged, result.Actions.Any(a => a.ActionCode == "TR-PATH-SUB"));
    }

    [Theory]
    [InlineData("/Finance/Details", "/Finance/Details", false)]
    [InlineData("Finance/Details", "/Finance/Details", true)]
    [InlineData("Details", "Details", false)]
    [InlineData(@"C:\work\out\Details.rdl", @"C:\work\out\Details.rdl", false)]
    public void Transform_DrillthroughReportName_IsRootedOnlyWhenPathShaped(string input, string expected, bool actionLogged)
    {
        var xml = $@"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"">
  <Body>
    <ReportItems>
      <Textbox Name=""T1"">
        <ActionInfo>
          <Actions>
            <Action>
              <Drillthrough>
                <ReportName>{System.Security.SecurityElement.Escape(input)}</ReportName>
              </Drillthrough>
            </Action>
          </Actions>
        </ActionInfo>
      </Textbox>
    </ReportItems>
  </Body>
</Report>";

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml));

        Assert.True(result.Success);
        var doc = XDocument.Parse(Encoding.UTF8.GetString(result.RewrittenBytes).TrimStart('\uFEFF'));
        var reportName = doc.Descendants()
            .Where(e => e.Name.LocalName == "Drillthrough")
            .Elements()
            .Single(e => e.Name.LocalName == "ReportName")
            .Value;

        Assert.Equal(expected, reportName);
        Assert.Equal(actionLogged, result.Actions.Any(a => a.ActionCode == "TR-PATH-DRILL"));
    }

    [Fact]
    public void Transform_SubreportReportName_SurvivesSchemaUpgradeFrom2008()
    {
        // The leading slash must still be there after TR-SCHEMA-UP rewrites every element name.
        var xml = @"<Report xmlns=""http://schemas.microsoft.com/sqlserver/reporting/2008/01/reportdefinition"">
  <Body>
    <ReportItems>
      <Subreport Name=""Sub1"">
        <ReportName>Finance/Details</ReportName>
      </Subreport>
    </ReportItems>
  </Body>
</Report>";

        var result = _engine.TransformAndClassify(Guid.NewGuid(), Encoding.UTF8.GetBytes(xml));

        Assert.True(result.Success);
        Assert.Equal("2016", result.SchemaVersion);
        Assert.Contains("<ReportName>/Finance/Details</ReportName>", Encoding.UTF8.GetString(result.RewrittenBytes));
    }
}
