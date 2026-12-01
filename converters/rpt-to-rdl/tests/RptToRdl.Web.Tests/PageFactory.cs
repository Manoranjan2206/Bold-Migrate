using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

/// <summary>Hosts the page in memory with a given converter executable and a temporary jobs root.</summary>
internal sealed partial class PageFactory : WebApplicationFactory<Program>
{
    private readonly string executable;

    internal PageFactory(string executable, string jobsRoot)
    {
        this.executable = executable;
        JobsRoot = jobsRoot;
    }

    internal string JobsRoot { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Converter:ExecutablePath", executable);
        builder.UseSetting("Jobs:Root", JobsRoot);
    }

    /// <summary>A client that has fetched the page and holds its antiforgery cookie, plus the form token.</summary>
    internal async Task<(HttpClient Client, string Token)> ClientWithTokenAsync()
    {
        var client = CreateClient();
        var page = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        var match = TokenInput().Match(page);
        Assert.True(match.Success, "the page has no antiforgery token");
        return (client, match.Groups["token"].Value);
    }

    internal static MultipartFormDataContent Form(string token, params string[] names)
    {
        var content = new MultipartFormDataContent();
        foreach (var name in names)
        {
            ByteArrayContent? file = null;
            try
            {
                file = new ByteArrayContent("not really a report"u8.ToArray());
                file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                content.Add(file, "files", name);
                file = null;
            }
            finally
            {
                file?.Dispose();
            }
        }

        StringContent? field = null;
        try
        {
            field = new StringContent(token);
            content.Add(field, "__RequestVerificationToken");
            field = null;
        }
        finally
        {
            field?.Dispose();
        }

        return content;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(?<token>[^\"]+)\"")]
    private static partial Regex TokenInput();
}
