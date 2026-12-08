using System.Net;
using System.Text.Json;
using BoldMigrate.Api.Hosting;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The desktop shell is a WPF executable that hosts the API in-process, so the entry assembly is
/// BoldReportsMigrate and the controllers live in a referenced library. ASP.NET Core only adds the
/// entry assembly as an application part by default, so without an explicit part registration MVC
/// discovers no controllers at all: every /api/* route falls through to MapFallbackToFile and
/// answers with index.html. The console then loads and looks healthy while nothing works.
///
/// The rest of the suite runs through WebApplicationFactory&lt;Program&gt;, which pins the
/// application name to the API assembly and therefore cannot catch this. These tests build the host
/// the way the shell does — directly, from a test assembly that is not the API — so the desktop
/// hosting path is actually exercised.
/// </summary>
public class HostedFromAnotherEntryAssemblyTests : IAsyncLifetime
{
    private string _root = string.Empty;
    private Microsoft.AspNetCore.Builder.WebApplication? _app;
    private Uri? _baseUri;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "BoldMigrate_HostTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        _app = await BoldMigrateServer.BuildAsync(new BoldMigrateStartOptions
        {
            Args = [],
            DesktopPaths = MigrateAppPaths.Create(_root, Environment.ProcessId),
            ListenOnRandomLoopbackPort = true
        });

        _baseUri = await BoldMigrateServer.StartAndResolveAddressAsync(_app);
    }

    public async Task DisposeAsync()
    {
        if (_app != null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private HttpClient Client() => new() { BaseAddress = _baseUri, Timeout = TimeSpan.FromSeconds(30) };

    [Theory]
    [InlineData("api/capabilities")]
    [InlineData("api/sources")]
    [InlineData("api/settings")]
    [InlineData("api/migration/active-run")]
    public async Task ApiRoutesReturnJsonRatherThanTheSpaFallback(string route)
    {
        using var client = Client();

        var res = await client.GetAsync(route);
        var mediaType = res.Content.Headers.ContentType?.MediaType;
        var body = await res.Content.ReadAsStringAsync();

        // The failure this guards against is silent: the status is 200 and the body is the console's
        // own HTML, so the SPA's first fetch fails to parse and every workflow dies at startup.
        Assert.False(
            body.TrimStart().StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase),
            $"{route} served the SPA fallback instead of reaching its controller. " +
            "MVC found no controllers, most likely because the API assembly is not registered " +
            "as an application part when the entry assembly is not the API itself.");

        // active-run answers 204 when nothing is running, which is still the controller answering.
        Assert.True(
            res.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent,
            $"{route} answered {(int)res.StatusCode} {res.StatusCode}; expected its controller to handle it.");

        if (res.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal("application/json", mediaType);
        }
    }

    [Fact]
    public async Task CapabilitiesReportsTheSourceKindsTheConsoleGatesOn()
    {
        using var client = Client();

        using var doc = JsonDocument.Parse(await client.GetStringAsync("api/capabilities"));
        var kinds = doc.RootElement.GetProperty("sourceKinds").EnumerateArray()
            .Select(k => k.GetProperty("kind").GetString())
            .ToList();

        Assert.Contains("SsrsRest", kinds);
        Assert.Contains("CrystalFolder", kinds);
    }

    /// <summary>
    /// The shell polls /health to know when to point the browser at the host, and the session gate
    /// exempts it for that reason. It is also the control for the tests above: it is mapped without
    /// MVC, so a 200 here alongside a 404 on /api/* localises the failure to controller discovery
    /// rather than to a host that never came up.
    ///
    /// The console's own static files are not asserted here — the test project does not copy
    /// wwwroot, and the desktop shell's csproj is what places it beside the executable.
    /// </summary>
    [Fact]
    public async Task HealthIsServedWithoutMvc()
    {
        using var client = Client();

        var res = await client.GetAsync("health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
