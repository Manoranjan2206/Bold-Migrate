using System.Net;
using BoldMigrate.Engine.Upload;
using Xunit;

namespace BoldMigrate.Engine.Tests.Upload;

/// <summary>
/// Bold Reports Cloud is one site with no site name in its URL, so its REST API has no
/// <c>/site/{name}</c> segment; an on-premise server carries the site in the URL and in the API
/// path. The client used to assume a site (defaulting to "site1") for every server.
/// </summary>
public class DestinationClientApiBaseTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static async Task<List<string>> UrlsTriedForItemsAsync(string destination)
    {
        var handler = new RecordingHandler();
        using var client = new DestinationClient(destination, "token", handler);
        try { await client.GetItemsAsync(null, "Report"); } catch { /* every endpoint answers 404 */ }
        return handler.Urls;
    }

    [Fact]
    public async Task CloudUrlWithoutSite_CallsTheApiWithNoSiteSegment()
    {
        var urls = await UrlsTriedForItemsAsync("https://live-test.boldreports.com/reporting/reports?view=all");

        Assert.True(new DestinationClient("https://live-test.boldreports.com", "t", new RecordingHandler()).IsCloud);
        Assert.Equal("https://live-test.boldreports.com/reporting/api/v1.0/items?ItemType=Report", urls[0]);
    }

    [Fact]
    public async Task OnPremiseUrlWithSite_KeepsTheSiteSegment_EvenOnCloudDotBoldReportsDotCom()
    {
        var urls = await UrlsTriedForItemsAsync("https://cloud.boldreports.com/reporting/site/b1159702/");

        Assert.False(new DestinationClient("https://cloud.boldreports.com/reporting/site/b1159702", "t", new RecordingHandler()).IsCloud);
        Assert.Equal("https://cloud.boldreports.com/reporting/api/site/b1159702/v1.0/items?ItemType=Report", urls[0]);
    }

    [Fact]
    public void GetTenantId_StillDefaultsToSite1WhenTheUrlNamesNoSite()
    {
        using var client = new DestinationClient("https://live-test.boldreports.com", "t", new RecordingHandler());
        Assert.Equal("site1", client.GetTenantId());
    }
}
