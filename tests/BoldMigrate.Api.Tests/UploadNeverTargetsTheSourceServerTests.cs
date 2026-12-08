using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The upload must never aim at the source server (AGENTS.md invariant 1).
///
/// Both the real upload and this dry run used to read
/// <c>run.DestinationServerUrl</c> with a fallback to <c>run.SourceServerUrl</c>, so a run whose
/// Bold Reports server was never connected quietly pointed the whole upload at the read-only SSRS
/// source and POSTed category, data-source and report creation calls at it. In the field that
/// surfaced as "HTTP 404" with an IIS error page for every item — the requests were going to SSRS,
/// which has no such API. They failed because the source could not answer them, not because
/// anything stopped them being sent.
///
/// A fallback that silently chooses a different server cannot be correct, so there is none: an
/// unconnected destination is refused, and the message says what to do about it.
/// </summary>
public class UploadNeverTargetsTheSourceServerTests
{
    private const string SourceHost = "ssrs-source.invalid";

    [Fact]
    public async Task DryRunIsRefusedWhenNoBoldReportsServerIsConnected()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient();

        var runRes = await client.PostAsJsonAsync("/api/migration/runs", new
        {
            name = "No destination connected",
            sourceUrl = $"http://{SourceHost}/ReportServer",
            forceNew = true
        });
        Assert.Equal(HttpStatusCode.OK, runRes.StatusCode);

        using var runDoc = JsonDocument.Parse(await runRes.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("id").GetGuid();

        var dryRun = await client.PostAsync($"/api/migration/runs/{runId}/upload/dry-run", null);
        var body = await dryRun.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, dryRun.StatusCode);

        // The decisive assertion: the source server must not appear as the thing being uploaded to.
        // Before the fix this request succeeded and planned an upload against SourceHost.
        Assert.DoesNotContain(SourceHost, body, StringComparison.OrdinalIgnoreCase);

        // And the operator is told what is actually wrong, rather than being left with a 404 from a
        // server that was never the destination.
        Assert.Contains("connect", body, StringComparison.OrdinalIgnoreCase);
    }
}
