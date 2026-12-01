using System.Text.Json;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public class HostingTests
{
    private static string WebFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "web", "RptToRdl.Web.csproj");
            if (File.Exists(candidate))
            {
                return Path.GetDirectoryName(candidate)!;
            }
        }

        throw new DirectoryNotFoundException("No ancestor of '" + AppContext.BaseDirectory + "' holds web\\RptToRdl.Web.csproj.");
    }

    private static JsonDocument Read(params string[] parts) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine([WebFolder(), .. parts])));

    [Fact]
    public void Kestrel_listens_on_localhost_5180_only()
    {
        using var settings = Read("appsettings.json");

        var endpoints = settings.RootElement.GetProperty("Kestrel").GetProperty("Endpoints").EnumerateObject().ToArray();

        var endpoint = Assert.Single(endpoints);
        Assert.Equal("http://localhost:5180", endpoint.Value.GetProperty("Url").GetString());
    }

    [Fact]
    public void Allowed_hosts_is_localhost()
    {
        using var settings = Read("appsettings.json");

        Assert.Equal("localhost", settings.RootElement.GetProperty("AllowedHosts").GetString());
    }

    [Fact]
    public void Every_launch_profile_uses_localhost_5180_only()
    {
        using var launch = Read("Properties", "launchSettings.json");

        var profiles = launch.RootElement.GetProperty("profiles").EnumerateObject().ToArray();

        Assert.NotEmpty(profiles);
        Assert.All(profiles, profile => Assert.Equal("http://localhost:5180", profile.Value.GetProperty("applicationUrl").GetString()));
    }

    [Fact]
    public void The_upload_caps_are_200_MB_per_request_and_50_MB_per_file()
    {
        using var settings = Read("appsettings.json");
        var upload = settings.RootElement.GetProperty("Upload");

        Assert.Equal(209715200, upload.GetProperty("MaxRequestBytes").GetInt64());
        Assert.Equal(52428800, upload.GetProperty("MaxFileBytes").GetInt64());
    }

    [Fact]
    public void The_settings_hold_no_secrets()
    {
        var text = File.ReadAllText(Path.Combine(WebFolder(), "appsettings.json"));

        foreach (var word in new[] { "key", "password", "secret", "token", "connectionstring" })
        {
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
