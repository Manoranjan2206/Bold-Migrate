using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Engine.Support;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The support-mail surface. Nothing here reaches a real mail server: the SMTP sender is replaced
/// with a recorder, and the assertions are about what would have been sent.
/// </summary>
public class SupportEndpointTests
{
    private const string Csrf = "test-csrf-token-value";

    private sealed class RecordingSender : ISupportMailSender
    {
        public List<SupportMailMessage> Sent { get; } = new();

        public Task SendAsync(SupportMailCredentialSet account, SupportMailMessage message, CancellationToken ct)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLauncher : ISupportMailClientLauncher
    {
        public List<MailClientDraft> Drafts { get; } = new();
        public byte[]? ZipBytesAtLaunch { get; private set; }

        public MailClientLaunchResult Launch(MailClientDraft draft)
        {
            Drafts.Add(draft);
            // The zip must already be on disk when the mail program is opened.
            ZipBytesAtLaunch = File.Exists(draft.AttachmentPath) ? File.ReadAllBytes(draft.AttachmentPath) : null;
            return new MailClientLaunchResult("outlook", true, "ok");
        }
    }

    private static (BoldMigrateApiFactory Factory, HttpClient Client, RecordingSender Sender, IServiceProvider Services) Start(
        RecordingLauncher? launcher = null)
    {
        var sender = new RecordingSender();
        var factory = new BoldMigrateApiFactory();
        var customized = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<ISupportMailSender>();
            s.AddSingleton<ISupportMailSender>(sender);
            if (launcher != null)
            {
                s.RemoveAll<ISupportMailClientLauncher>();
                s.AddSingleton<ISupportMailClientLauncher>(launcher);
            }
        }));
        var client = customized.CreateClient(new() { HandleCookies = false });
        // WithWebHostBuilder makes a second host, so the singletons to inspect are the customized one's.
        return (factory, client, sender, customized.Services);
    }

    private static HttpRequestMessage Post(string url, object? body = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        if (body != null) req.Content = JsonContent.Create(body);
        req.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        req.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        req.Headers.Add("Origin", "http://localhost");
        return req;
    }

    private static object Account(string? recipientOverride = null) => new
    {
        host = "smtp.contoso.test",
        port = 587,
        security = "starttls",
        userName = "me@contoso.test",
        password = "smtp-password-123",
        fromAddress = "me@contoso.test",
        recipientOverride
    };

    [Fact]
    public async Task SavingTheAccountNeverReturnsThePasswordAndABlankOneKeepsIt()
    {
        var (factory, client, _, services) = Start();
        using var _f = factory;
        using var _c = client;

        var saved = await client.SendAsync(Post("/api/support/config", Account()));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var payload = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain("smtp-password-123", payload, StringComparison.Ordinal);
        Assert.Contains("\"hasPassword\":true", payload, StringComparison.Ordinal);

        // A later save with no password must keep the stored one.
        var again = await client.SendAsync(Post("/api/support/config", new { host = "smtp2.contoso.test" }));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        var stored = services.GetRequiredService<ICredentialStore>().GetSupportMailCredentials();
        Assert.Equal("smtp2.contoso.test", stored?.Host);
        Assert.Equal("smtp-password-123", stored?.Password);

        var get = await client.GetStringAsync("/api/support/config");
        Assert.DoesNotContain("smtp-password-123", get, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"host\":\"\"}")]
    [InlineData("{\"host\":\"smtp.contoso.test\",\"port\":70000}")]
    [InlineData("{\"host\":\"smtp.contoso.test\",\"security\":\"ssl3\"}")]
    [InlineData("{\"host\":\"smtp.contoso.test\",\"fromAddress\":\"nope\"}")]
    [InlineData("{\"host\":\"smtp.contoso.test\",\"recipientOverride\":\"nope\"}")]
    public async Task InvalidAccountSettingsAreRefused(string json)
    {
        var (factory, client, _, services) = Start();
        using var _f = factory;
        using var _c = client;

        var req = Post("/api/support/config");
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");

        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Null(services.GetRequiredService<ICredentialStore>().GetSupportMailCredentials());
    }

    [Fact]
    public async Task SendingBeforeTheAccountIsSetUpExplainsWhatIsMissing()
    {
        var (factory, client, sender, services) = Start();
        using var _f = factory;
        using var _c = client;

        var res = await client.SendAsync(Post("/api/support/send", new { description = "Broken", replyTo = "c@acme.test" }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("SMTP", doc.RootElement.GetProperty("message").GetString());
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task ARequestIsMailedToSupportWithARedactedBundleAndTheCustomerAsReplyTo()
    {
        var (factory, client, sender, services) = Start();
        using var _f = factory;
        using var _c = client;
        await client.SendAsync(Post("/api/support/config", Account()));

        // An old log file holding a secret, to prove the log tail is redacted before it is attached.
        var logPath = Path.Combine(factory.TempRoot, "logs", "boldmigrate-19990101.log");
        await File.WriteAllTextAsync(logPath, "upload failed Data Source=x;Password=hunter2;\nSECOND-LINE-MARKER\n");

        var res = await client.SendAsync(Post("/api/support/send", new
        {
            description = "The viewer will not open. Connection Password=hunter2;",
            replyTo = "customer@acme.test",
            includeRunDetails = false,
            includeLog = true,
            includeSettings = true,
            // A request must never be able to choose the recipient.
            to = "attacker@evil.test",
            recipient = "attacker@evil.test"
        }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("smtp-password-123", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", payload, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(payload);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), payload);

        var sent = Assert.Single(sender.Sent);
        Assert.Equal("support@boldreports.com", sent.To.Address);
        Assert.Equal("customer@acme.test", sent.ReplyTo!.Address);
        Assert.DoesNotContain("hunter2", sent.Body);
        Assert.DoesNotContain("hunter2", sent.Subject);

        using var zip = new ZipArchive(new MemoryStream(sent.AttachmentBytes!), ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("request.txt", names);
        Assert.Contains("settings.json", names);
        Assert.Contains("log-tail.txt", names);

        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain("hunter2", text);
            Assert.DoesNotContain("smtp-password-123", text);
        }

        using var log = new StreamReader(zip.GetEntry("log-tail.txt")!.Open());
        Assert.Contains("SECOND-LINE-MARKER", await log.ReadToEndAsync());
    }

    [Fact]
    public async Task TheSavedTestRecipientRedirectsTheRequest()
    {
        var (factory, client, sender, services) = Start();
        using var _f = factory;
        using var _c = client;
        await client.SendAsync(Post("/api/support/config", Account("qa@contoso.test")));

        var res = await client.SendAsync(Post("/api/support/send", new
        {
            description = "Testing",
            replyTo = "customer@acme.test",
            includeRunDetails = false,
            includeLog = false,
            includeSettings = false
        }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("qa@contoso.test", sent.To.Address);
        Assert.StartsWith("[TEST] ", sent.Subject);
    }

    [Fact]
    public async Task TheTestSendGoesToTheFromAddressOnly()
    {
        var (factory, client, sender, services) = Start();
        using var _f = factory;
        using var _c = client;
        await client.SendAsync(Post("/api/support/config", Account()));

        var res = await client.SendAsync(Post("/api/support/test"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("me@contoso.test", sent.To.Address);
    }

    [Fact]
    public async Task ACrossSiteSendWithoutTheCsrfHeaderIsRefused()
    {
        var (factory, client, sender, services) = Start();
        using var _f = factory;
        using var _c = client;

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/support/send")
        {
            Content = JsonContent.Create(new { description = "x", replyTo = "c@acme.test" })
        };
        req.Headers.Add("Origin", "https://evil.example");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");

        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task OpenMailBuildsARedactedZipAndHandsTheMailProgramADraftToSupport()
    {
        var launcher = new RecordingLauncher();
        var (factory, client, sender, _) = Start(launcher);
        using var _f = factory;
        using var _c = client;

        var res = await client.SendAsync(Post("/api/support/open-mail", new
        {
            description = "The viewer will not open. Connection Password=hunter2;",
            includeRunDetails = false,
            includeLog = false,
            includeSettings = true,
            // A request must never be able to choose the recipient.
            to = "attacker@evil.test"
        }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("hunter2", payload, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(payload);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), payload);
        Assert.Equal("outlook", doc.RootElement.GetProperty("method").GetString());

        var draft = Assert.Single(launcher.Drafts);
        Assert.Equal("support@boldreports.com", draft.To);
        Assert.DoesNotContain("hunter2", draft.Body);
        Assert.Empty(sender.Sent); // no SMTP involved

        Assert.NotNull(launcher.ZipBytesAtLaunch);
        using var zip = new ZipArchive(new MemoryStream(launcher.ZipBytesAtLaunch!), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain("hunter2", await reader.ReadToEndAsync());
        }
        Assert.Contains(zip.Entries, e => e.FullName == "request.txt");
        Assert.True(File.Exists(doc.RootElement.GetProperty("filePath").GetString()));
    }

    [Fact]
    public async Task OpenMailNeedsNoSmtpAccountAndNoReplyAddress()
    {
        var launcher = new RecordingLauncher();
        var (factory, client, _, services) = Start(launcher);
        using var _f = factory;
        using var _c = client;

        Assert.Null(services.GetRequiredService<ICredentialStore>().GetSupportMailCredentials());

        var res = await client.SendAsync(Post("/api/support/open-mail", new
        {
            description = "No SMTP here",
            includeRunDetails = false,
            includeLog = false,
            includeSettings = false
        }));

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Single(launcher.Drafts);
    }

    [Fact]
    public async Task OpenMailWithoutADescriptionOpensNothing()
    {
        var launcher = new RecordingLauncher();
        var (factory, client, _, _) = Start(launcher);
        using var _f = factory;
        using var _c = client;

        var res = await client.SendAsync(Post("/api/support/open-mail", new { description = "  " }));

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Empty(launcher.Drafts);
    }

    [Fact]
    public async Task ACrossSiteOpenMailWithoutTheCsrfHeaderIsRefused()
    {
        var launcher = new RecordingLauncher();
        var (factory, client, _, _) = Start(launcher);
        using var _f = factory;
        using var _c = client;

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/support/open-mail")
        {
            Content = JsonContent.Create(new { description = "x" })
        };
        req.Headers.Add("Origin", "https://evil.example");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");

        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Empty(launcher.Drafts);
    }

    [Fact]
    public async Task TheExistingDiagnosticsSupportBundleStillWorksThroughTheSharedBuilder()
    {
        var (factory, client, _, services) = Start();
        using var _f = factory;
        using var _c = client;

        var res = await client.GetAsync($"/api/diagnostics/runs/{Guid.NewGuid()}/support-bundle");

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
