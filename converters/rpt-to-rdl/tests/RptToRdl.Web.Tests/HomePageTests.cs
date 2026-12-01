using System.Net;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public sealed class HomePageTests : IDisposable
{
    private readonly TempFolder temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task The_page_offers_report_files_and_a_folder()
    {
        using var page = new PageFactory(Path.Combine(temp.Path, "none.exe"), Path.Combine(temp.Path, "jobs"));
        var client = page.CreateClient();

        var response = await client.GetAsync(new Uri("/", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("webkitdirectory", html, StringComparison.Ordinal);
        Assert.Contains("accept=\".rpt\"", html, StringComparison.Ordinal);
        Assert.Contains("multiple", html, StringComparison.Ordinal);
        Assert.Contains("name=\"files\"", html, StringComparison.Ordinal);
        Assert.Contains("__RequestVerificationToken", html, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_loads_its_local_bootstrap_and_script()
    {
        using var page = new PageFactory(Path.Combine(temp.Path, "none.exe"), Path.Combine(temp.Path, "jobs"));
        var client = page.CreateClient();

        var css = await client.GetAsync(new Uri("/lib/bootstrap/bootstrap.min.css", UriKind.Relative));
        var js = await client.GetAsync(new Uri("/js/site.js", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.DoesNotContain("innerHTML", await js.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
