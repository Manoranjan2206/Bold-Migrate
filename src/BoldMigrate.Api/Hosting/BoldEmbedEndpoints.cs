using System.Text.RegularExpressions;

namespace BoldMigrate.Api.Hosting;

/// <summary>
/// The URLs the Bold Reports Viewer / Designer widgets need to open a report on the destination
/// server: the report service and the server's REST root.
/// </summary>
/// <remarks>
/// Bold Reports comes in two shapes, and the host name does not tell them apart (an on-premise
/// multi-tenant server can be reached on <c>cloud.boldreports.com</c>). The URL does:
/// <list type="bullet">
/// <item><b>On-premise / enterprise</b> has one or more sites, so its URL carries the site
/// (<c>https://host/reporting/site/{site}</c>) and it runs its own dedicated report service at
/// <c>{origin}/reporting/reportservice/api/*</c>.</item>
/// <item><b>Cloud</b> is a single site with no site name in the URL
/// (<c>https://{domain}.boldreports.com/reporting/...</c>), and every Cloud account shares one
/// hosted report service, <c>https://service.boldreports.com/api/*</c>.</item>
/// </list>
/// </remarks>
public sealed record BoldEmbedEndpoints(
    string Origin,
    string? TenantId,
    string ReportServerUrl,
    string ViewerServiceUrl,
    string DesignerServiceUrl,
    bool IsCloud)
{
    /// <summary>The report service shared by every Bold Reports Cloud account.</summary>
    public const string CloudViewerServiceUrl = "https://service.boldreports.com/api/Viewer";

    public const string CloudDesignerServiceUrl = "https://service.boldreports.com/api/Designer";

    private static readonly Regex SitePath = new(@"/site/([^/]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The site name in a destination URL, or null when it has none (Bold Reports Cloud).</summary>
    public static string? ParseSite(Uri destination)
    {
        var match = SitePath.Match(destination.AbsolutePath);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// Builds the endpoints for a destination server, choosing Cloud or on-premise from the URL
    /// shape. An earlier revision pointed every server at its own
    /// <c>/reporting/reportservice/api/Viewer</c>, which Cloud does not serve, and the widget then
    /// reported "A network failure, slow connection, or incorrect service information".
    /// </summary>
    public static BoldEmbedEndpoints For(Uri destination)
    {
        var origin = $"{destination.Scheme}://{destination.Authority}".TrimEnd('/');
        var site = ParseSite(destination);

        if (site == null)
        {
            return new BoldEmbedEndpoints(
                origin, null, $"{origin}/reporting/api",
                CloudViewerServiceUrl, CloudDesignerServiceUrl, IsCloud: true);
        }

        return new BoldEmbedEndpoints(
            origin, site, $"{origin}/reporting/api/site/{site}",
            $"{origin}/reporting/reportservice/api/Viewer",
            $"{origin}/reporting/reportservice/api/Designer",
            IsCloud: false);
    }
}
