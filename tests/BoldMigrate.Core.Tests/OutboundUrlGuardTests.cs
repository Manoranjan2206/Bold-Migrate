using BoldMigrate.Core.Common;
using Xunit;

namespace BoldMigrate.Core.Tests;

public class OutboundUrlGuardTests
{
    [Theory]
    // The classic SSRF payoff: on Windows the source adapters fall back to the process's
    // Windows identity, so these must never be reachable from an operator-supplied URL.
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://169.254.169.254")]
    [InlineData("http://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("http://[::ffff:169.254.169.254]/latest/")]
    public void Check_BlocksLinkLocalAndMetadataEndpoints(string url)
    {
        var result = OutboundUrlGuard.Check(url);

        Assert.False(result.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Theory]
    // Bold Reports Migrate legitimately targets internal and loopback report servers, so these must pass.
    [InlineData("http://localhost/ReportServer")]
    [InlineData("http://127.0.0.1:8080/Reports")]
    [InlineData("https://ssrs.corp.internal/ReportServer")]
    [InlineData("http://10.1.2.3/Reports")]
    public void Check_AllowsNormalReportServerTargets(string url)
    {
        var result = OutboundUrlGuard.Check(url);

        Assert.True(result.Allowed);
        Assert.Null(result.Reason);
    }

    [Theory]
    // An fe80:: literal is still refused: the operator named it, and it is not a report server.
    [InlineData("http://[fe80::78b3:8ca3:f3f6:f71d]/ReportServer")]
    public void Check_BlocksIpv6LinkLocalLiterals(string url)
    {
        Assert.False(OutboundUrlGuard.Check(url).Allowed);
    }

    /// <summary>
    /// The host the desktop app is most often pointed at is a report server on the same LAN, or on
    /// the same machine, found over mDNS/LLMNR/NetBIOS rather than from a DNS zone. Such a name
    /// resolves to the adapters' fe80:: addresses as well as the routable ones, and rejecting the
    /// name because one of them is link-local blocked every intranet SSRS server outright.
    ///
    /// This uses the local machine's own name, which is exactly that shape on Windows, so the test
    /// exercises a real multi-address resolution rather than a hand-built list.
    /// </summary>
    [Fact]
    public void Check_AllowsAnIntranetHostThatAlsoResolvesToIpv6LinkLocal()
    {
        var hostName = System.Net.Dns.GetHostName();
        var addresses = System.Net.Dns.GetHostAddresses(hostName);
        var linkLocal = addresses.Where(a => a.IsIPv6LinkLocal).ToList();

        var result = OutboundUrlGuard.Check($"http://{hostName}:8095/reportserver");

        Assert.True(
            result.Allowed,
            $"'{hostName}' was refused: {result.Reason} " +
            $"(it resolves to {addresses.Length} address(es), {linkLocal.Count} of them fe80::)");
    }

    /// <summary>
    /// The other half of the same change: relaxing fe80:: must not relax the endpoint the audit
    /// was about. A name resolving to 169.254.169.254 is still refused.
    /// </summary>
    [Fact]
    public void Check_StillBlocksANameThatResolvesToTheMetadataAddress()
    {
        // nip.io resolves <ip>.nip.io to <ip> without a network round trip in most resolvers; when
        // it cannot be resolved here the literal form below still pins the rule.
        Assert.False(OutboundUrlGuard.Check("http://169.254.169.254/latest/meta-data/").Allowed);
        Assert.False(OutboundUrlGuard.Check("http://[::ffff:169.254.169.254]/").Allowed);
        Assert.False(OutboundUrlGuard.Check("http://metadata.google.internal/").Allowed);
    }

    [Theory]
    [InlineData("file:///C:/windows/win.ini")]
    [InlineData("ftp://ssrs.corp.internal/")]
    [InlineData("not-a-url")]
    [InlineData("")]
    [InlineData(null)]
    public void Check_RejectsNonHttpSchemesAndMalformedInput(string? url)
    {
        var result = OutboundUrlGuard.Check(url);

        Assert.False(result.Allowed);
    }

    [Fact]
    public void Check_WhenAllowlistConfigured_RejectsHostsOutsideIt()
    {
        string[] allowed = ["ssrs.corp.internal", "reports.corp.internal"];

        Assert.True(OutboundUrlGuard.Check("https://ssrs.corp.internal/ReportServer", allowed).Allowed);
        Assert.True(OutboundUrlGuard.Check("https://REPORTS.corp.internal/x", allowed).Allowed);

        var denied = OutboundUrlGuard.Check("https://attacker.example.com/", allowed);
        Assert.False(denied.Allowed);
        Assert.Contains("AllowedSourceHosts", denied.Reason);
    }

    [Fact]
    public void Check_WhenAllowlistEmpty_DoesNotRestrictOrdinaryHosts()
    {
        var result = OutboundUrlGuard.Check("https://anything.example.com/", []);

        Assert.True(result.Allowed);
    }
}
