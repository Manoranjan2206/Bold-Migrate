using System.Security.Cryptography;
using System.Text;

namespace BoldMigrate.Api.Middleware;

/// <summary>
/// Desktop-shell gate (ADR-009).
///
/// The desktop host listens on loopback, but any page the operator opens in any browser — and any
/// other process or signed-in user on the same machine — could otherwise reach that port and drive
/// migrations, read staged RDL or bulk-delete reports on the destination server. The shell opens the
/// console with <c>?t=&lt;token&gt;</c>; that request sets an HttpOnly, SameSite=Strict cookie and
/// every later request must carry it.
///
/// Registered only when the host was started with a session token, so the web host and the container
/// keep their existing <c>ApiAccessToken</c> behaviour unchanged.
/// </summary>
public sealed class SessionTokenMiddleware
{
    public const string CookieName = "bm_session";
    public const string QueryName = "t";

    /// <summary>
    /// Tells the console it is running inside the desktop shell, so it can lay itself out as an
    /// application — sidebar and status bar — rather than as a web page.
    ///
    /// Deliberately not HttpOnly: the layout has to be chosen in the document head, before first
    /// paint, or the web chrome flashes up and is then replaced. This middleware is registered only
    /// in desktop mode, so the cookie's presence is the host saying so, not the page guessing. It
    /// carries no secret and gates nothing — the session cookie above is what authorises a request.
    /// </summary>
    public const string HostCookieName = "bm_host";

    public const string DesktopHostValue = "desktop";

    private readonly RequestDelegate _next;
    private readonly byte[] _token;

    public SessionTokenMiddleware(RequestDelegate next, string token)
    {
        _next = next;
        _token = Encoding.UTF8.GetBytes(token);
    }

    public Task InvokeAsync(HttpContext context)
    {
        // The health endpoint stays reachable so the shell can wait for readiness before navigating.
        if (context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            return _next(context);
        }

        if (Matches(context.Request.Query[QueryName]))
        {
            context.Response.Cookies.Append(CookieName, Encoding.UTF8.GetString(_token), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true
            });

            context.Response.Cookies.Append(HostCookieName, DesktopHostValue, new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true
            });

            return _next(context);
        }

        if (Matches(context.Request.Cookies[CookieName]))
        {
            return _next(context);
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private bool Matches(string? candidate) =>
        !string.IsNullOrEmpty(candidate) &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), _token);

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
