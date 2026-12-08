using System.Net;
using BoldMigrate.Api.Hosting;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Engine.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The desktop shell's front door (ADR-009): the per-launch session token that keeps other
/// processes and other signed-in users off the loopback port, and the host marker that tells the
/// console to lay itself out as an application rather than a web page.
///
/// Both are properties of the running host rather than of a controller, so these build the host the
/// way the shell does instead of going through WebApplicationFactory.
/// </summary>
public class DesktopSessionGateTests : IAsyncLifetime
{
    private const string Token = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    private string _root = string.Empty;
    private WebApplication? _app;
    private Uri? _baseUri;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "BoldMigrate_Gate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        _app = await BoldMigrateServer.BuildAsync(new BoldMigrateStartOptions
        {
            Args = [],
            DesktopPaths = MigrateAppPaths.Create(_root, Environment.ProcessId),
            SessionToken = Token,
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

    /// <summary>Cookies are left to the test so Set-Cookie can be read as the browser would get it.</summary>
    private HttpClient RawClient() =>
        new(new HttpClientHandler { UseCookies = false }) { BaseAddress = _baseUri };

    [Theory]
    [InlineData("/")]
    [InlineData("/api/capabilities")]
    [InlineData("/api/migration/active-run")]
    [InlineData("/js/app.js")]
    public async Task WithoutTheTokenEverythingIsRefused(string path)
    {
        using var client = RawClient();

        var res = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    /// <summary>The shell polls this before it points the browser at the host, so it cannot be gated.</summary>
    [Fact]
    public async Task HealthIsReachableWithoutTheToken()
    {
        using var client = RawClient();

        var res = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task TheTokenQueryOpensTheSessionAndTheCookieKeepsItOpen()
    {
        using var client = RawClient();

        var opening = await client.GetAsync($"/api/capabilities?{SessionTokenMiddleware.QueryName}={Token}");
        Assert.Equal(HttpStatusCode.OK, opening.StatusCode);

        var cookies = opening.Headers.GetValues("Set-Cookie").ToList();
        var session = Assert.Single(cookies, c => c.StartsWith(SessionTokenMiddleware.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", session, StringComparison.OrdinalIgnoreCase);

        using var carrying = RawClient();
        carrying.DefaultRequestHeaders.Add("Cookie", $"{SessionTokenMiddleware.CookieName}={Token}");

        var later = await carrying.GetAsync("/api/capabilities");
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    public async Task AWrongTokenIsRefused()
    {
        using var client = RawClient();

        var res = await client.GetAsync($"/api/capabilities?{SessionTokenMiddleware.QueryName}=not-the-token");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    /// <summary>
    /// The console picks its layout from this cookie in the document head, before first paint, so
    /// it has to be readable by script — unlike the session cookie beside it, which must not be.
    /// </summary>
    [Fact]
    public async Task TheHostMarkerIsSetAndIsReadableByTheConsole()
    {
        using var client = RawClient();

        var res = await client.GetAsync($"/api/capabilities?{SessionTokenMiddleware.QueryName}={Token}");

        var marker = Assert.Single(
            res.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith(SessionTokenMiddleware.HostCookieName + "=", StringComparison.Ordinal));

        Assert.Contains(SessionTokenMiddleware.DesktopHostValue, marker, StringComparison.Ordinal);
        Assert.DoesNotContain("httponly", marker, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The page the render validator drives is gated like everything else. This is the half of the
    /// bug that was visible from outside: Playwright opens each report in a fresh browser context
    /// with no cookies, so it got this 403, never saw data-render-status, and reported the refusal
    /// to the operator as "the viewer never began rendering within Ns".
    /// </summary>
    [Fact]
    public async Task TheRunnerPageTheValidatorDrivesIsRefusedWithoutTheCookie()
    {
        using var client = RawClient();

        var res = await client.GetAsync("/preview-runner.html");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    /// <summary>
    /// ...and the other half: the validator must be able to seed that cookie into the browser
    /// context it creates, so it is handed the live token in memory. Resolving the engine itself
    /// matters as much as the cookie — it takes the cookie as an optional constructor argument, and
    /// an engine that could not be constructed would fail every validation in both hosts.
    /// </summary>
    [Fact]
    public void TheRenderValidatorIsGivenTheCookieThatGetsItPastTheGate()
    {
        using var scope = _app!.Services.CreateScope();

        var cookie = scope.ServiceProvider.GetService<LoopbackSessionCookie>();

        Assert.NotNull(cookie);
        Assert.Equal(SessionTokenMiddleware.CookieName, cookie!.Name);
        Assert.Equal(Token, cookie.Value);

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RenderValidationEngine>());
    }
}

/// <summary>
/// The other half of the host marker: a host started without a session token is the web console or
/// the container, and must not be told it is a desktop app — or the browser would strip the page's
/// own top bar and footer, which only the shell's native menu and status bar replace.
/// </summary>
public class WebHostSendsNoDesktopMarkerTests : IAsyncLifetime
{
    private string _root = string.Empty;
    private WebApplication? _app;
    private Uri? _baseUri;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "BoldMigrate_NoMarker_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task NoSessionTokenMeansNoDesktopMarkerAndNoGate()
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = _baseUri };

        var res = await client.GetAsync("/api/capabilities");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var cookies = res.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        Assert.DoesNotContain(cookies, c => c.StartsWith(SessionTokenMiddleware.HostCookieName + "=", StringComparison.Ordinal));
    }

    /// <summary>
    /// Nothing gates the web host, so there is no cookie to seed and none is registered. The engine
    /// must still construct without it — the argument is optional precisely so this host keeps
    /// validating exactly as it did before the desktop gate existed.
    /// </summary>
    [Fact]
    public void NoGateMeansNoSeededCookieAndTheValidatorStillResolves()
    {
        using var scope = _app!.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<LoopbackSessionCookie>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RenderValidationEngine>());
    }
}
