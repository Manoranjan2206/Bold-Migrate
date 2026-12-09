using BoldMigrate.Api.Hosting;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// Bold Reports Cloud is a single site with no site name in its URL and a shared report service;
/// an on-premise (enterprise, multi-tenant) server carries the site in its URL and runs its own
/// report service. The host name does not decide it - an on-premise server can sit on
/// <c>cloud.boldreports.com</c> - so these pin the choice to the URL shape.
/// </summary>
public class BoldEmbedEndpointsTests
{
    [Fact]
    public void OnPremiseUrlWithSite_UsesItsOwnReportService_EvenOnABoldReportsDotComHost()
    {
        var e = BoldEmbedEndpoints.For(new Uri("https://cloud.boldreports.com/reporting/site/b1159702/"));

        Assert.False(e.IsCloud);
        Assert.Equal("b1159702", e.TenantId);
        Assert.Equal("https://cloud.boldreports.com/reporting/reportservice/api/Viewer", e.ViewerServiceUrl);
        Assert.Equal("https://cloud.boldreports.com/reporting/reportservice/api/Designer", e.DesignerServiceUrl);
        Assert.Equal("https://cloud.boldreports.com/reporting/api/site/b1159702", e.ReportServerUrl);
    }

    [Fact]
    public void SelfHostedOnPremise_UsesItsOwnReportService()
    {
        var e = BoldEmbedEndpoints.For(new Uri("http://reports.contoso.local:8090/reporting/site/site1"));

        Assert.False(e.IsCloud);
        Assert.Equal("site1", e.TenantId);
        Assert.Equal("http://reports.contoso.local:8090/reporting/reportservice/api/Viewer", e.ViewerServiceUrl);
        Assert.Equal("http://reports.contoso.local:8090/reporting/api/site/site1", e.ReportServerUrl);
    }

    [Theory]
    [InlineData("https://live-test.boldreports.com/reporting/reports?view=all")]
    [InlineData("https://live-test.boldreports.com")]
    [InlineData("https://live-test.boldreports.com/reporting/")]
    public void CloudUrlWithoutSite_UsesTheSharedReportService_AndHasNoSite(string url)
    {
        var e = BoldEmbedEndpoints.For(new Uri(url));

        Assert.True(e.IsCloud);
        Assert.Null(e.TenantId);
        Assert.Equal("https://service.boldreports.com/api/Viewer", e.ViewerServiceUrl);
        Assert.Equal("https://service.boldreports.com/api/Designer", e.DesignerServiceUrl);
        Assert.Equal("https://live-test.boldreports.com/reporting/api", e.ReportServerUrl);
    }

    [Theory]
    [InlineData("https://h/reporting/site/acme", "acme")]
    [InlineData("https://h/reporting/site/acme/reports", "acme")]
    [InlineData("https://h/REPORTING/SITE/Acme", "Acme")]
    [InlineData("https://h/reporting/reports", null)]
    public void ParseSite_ReadsTheSiteSegmentOnly(string url, string? expected)
    {
        Assert.Equal(expected, BoldEmbedEndpoints.ParseSite(new Uri(url)));
    }
}
