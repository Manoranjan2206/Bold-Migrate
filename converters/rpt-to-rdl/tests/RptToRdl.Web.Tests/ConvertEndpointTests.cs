using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public sealed class ConvertEndpointTests : IDisposable
{
    private readonly TempFolder temp = new();

    public void Dispose() => temp.Dispose();

    private PageFactory NewPage(string? executable = null) =>
        new(executable ?? StandInConverter.Write(Path.Combine(temp.Path, "tool"), 0), Path.Combine(temp.Path, "jobs"));

    private static bool IsEmpty(string folder) =>
        !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();

    private static async Task<JsonElement> WaitForEndAsync(HttpClient client, string id)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            var job = await client.GetFromJsonAsync<JsonElement>(new Uri("/jobs/" + id, UriKind.Relative));
            var state = job.GetProperty("state").GetString();
            if (state is "Finished" or "Failed")
            {
                return job;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("The job did not end.");
    }

    [Fact]
    public async Task A_file_that_is_not_a_report_is_rejected_and_nothing_is_written()
    {
        using var page = NewPage();
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token, "good.rpt", "notes.txt");

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(IsEmpty(page.JobsRoot), "the jobs root is not empty");
    }

    [Fact]
    public async Task A_traversal_name_is_rejected_and_nothing_is_written()
    {
        using var page = NewPage();
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token, "../../evil.rpt");

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(IsEmpty(page.JobsRoot), "the jobs root is not empty");
        Assert.False(File.Exists(Path.Combine(temp.Path, "evil.rpt")));
    }

    [Fact]
    public async Task A_request_without_files_is_rejected()
    {
        using var page = NewPage();
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token);

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_request_without_the_antiforgery_token_is_rejected()
    {
        using var page = NewPage();
        var client = page.CreateClient();
        using var form = PageFactory.Form("no-token", "a.rpt");

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(IsEmpty(page.JobsRoot), "the jobs root is not empty");
    }

    [Fact]
    public async Task Two_reports_are_converted_and_offered_as_zip_and_summary()
    {
        using var page = NewPage();
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token, "A.rpt", "Sales/B.rpt");

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.True(File.Exists(Path.Combine(page.JobsRoot, id, "input", "A.rpt")));
        Assert.True(File.Exists(Path.Combine(page.JobsRoot, id, "input", "Sales", "B.rpt")));

        var job = await WaitForEndAsync(client, id);
        Assert.Equal("Finished", job.GetProperty("state").GetString());
        Assert.Equal(0, job.GetProperty("exitCode").GetInt32());
        var files = job.GetProperty("files").EnumerateArray().Select(file => file.GetString()).ToArray();
        Assert.Contains("summary.html", files);
        Assert.Contains("a.rdl", files);
        Assert.Contains(job.GetProperty("lines").EnumerateArray(), line => line.GetString()!.Contains("Converting reports", StringComparison.Ordinal));

        var download = await client.GetAsync(new Uri("/jobs/" + id + "/download", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/zip", download.Content.Headers.ContentType?.MediaType);
        using (var zip = new ZipArchive(await download.Content.ReadAsStreamAsync(), ZipArchiveMode.Read))
        {
            var entries = zip.Entries.Select(entry => entry.FullName).ToArray();
            Assert.Contains("summary.html", entries);
            Assert.Contains("a.rdl", entries);
        }

        Assert.False(File.Exists(Path.Combine(page.JobsRoot, id, "output", "output.zip")), "the zip was written into the output folder");

        var summary = await client.GetAsync(new Uri("/jobs/" + id + "/summary", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        Assert.Equal("text/html", summary.Content.Headers.ContentType?.MediaType);
        Assert.Contains("summary", await summary.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/jobs/not-a-guid")]
    [InlineData("/jobs/not-a-guid/download")]
    [InlineData("/jobs/not-a-guid/summary")]
    [InlineData("/jobs/3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("/jobs/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download")]
    [InlineData("/jobs/3f2504e0-4f89-11d3-9a0c-0305e82c3301/summary")]
    public async Task An_unknown_job_is_not_found(string url)
    {
        using var page = NewPage();
        var client = page.CreateClient();

        var response = await client.GetAsync(new Uri(url, UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_missing_converter_fails_the_job_naming_build_source()
    {
        using var page = NewPage(Path.Combine(temp.Path, "nowhere", "CrystalReportToSSRSConverter.exe"));
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token, "A.rpt");

        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var job = await WaitForEndAsync(client, id);
        Assert.Equal("Failed", job.GetProperty("state").GetString());
        Assert.Contains("build-source.bat", job.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Job_files_are_not_served_as_static_files()
    {
        using var page = NewPage();
        var (client, token) = await page.ClientWithTokenAsync();
        using var form = PageFactory.Form(token, "A.rpt");
        var response = await client.PostAsync(new Uri("/convert", UriKind.Relative), form);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        await WaitForEndAsync(client, id);

        var direct = await client.GetAsync(new Uri("/" + id + "/output/summary.html", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
    }
}
