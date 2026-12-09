using BoldMigrate.Engine.Support;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Extensions.Logging.Abstractions;

namespace BoldMigrate.Engine.Tests.Support;

public class SupportMailServiceTests
{
    private sealed class RecordingSender : ISupportMailSender
    {
        public List<SupportMailMessage> Sent { get; } = new();
        public Exception? Throw { get; set; }

        public Task SendAsync(SupportMailCredentialSet account, SupportMailMessage message, CancellationToken ct)
        {
            if (Throw != null) throw Throw;
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static (SupportMailService Service, RecordingSender Sender, InMemoryCredentialStore Store) Create(
        Action<SupportMailCredentialSet>? configure = null)
    {
        var store = new InMemoryCredentialStore();
        var account = new SupportMailCredentialSet
        {
            Host = "smtp.contoso.test",
            Port = 587,
            UserName = "me@contoso.test",
            Password = "smtp-password-123"
        };
        configure?.Invoke(account);
        store.SetSupportMailCredentials(account);

        var sender = new RecordingSender();
        return (new SupportMailService(store, sender, NullLogger<SupportMailService>.Instance), sender, store);
    }

    private static SupportRequest Request(string description = "The viewer will not open.") => new()
    {
        Description = description,
        ReplyTo = "customer@acme.test"
    };

    private static SupportBundle Bundle(int bytes = 1024, bool tooLarge = false) =>
        new(new byte[bytes], LogDropped: false, TooLarge: tooLarge);

    [Fact]
    public async Task SendsToTheSupportMailboxWithTheCustomerAsReplyTo()
    {
        var (service, sender, _) = Create();

        var result = await service.SendSupportRequestAsync(Request(), Bundle(), "bundle.zip", default);

        Assert.True(result.Success, result.Message);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("support@boldreports.com", sent.To.Address);
        Assert.Equal("Bold Reports Support", sent.To.DisplayName);
        Assert.Equal("customer@acme.test", sent.ReplyTo!.Address);
        Assert.Equal("me@contoso.test", sent.From.Address);
        Assert.Equal("bundle.zip", sent.AttachmentName);
        Assert.Equal(1024, sent.AttachmentBytes!.Length);
    }

    [Fact]
    public async Task AnOperatorTestRecipientRedirectsTheMailAndMarksTheSubject()
    {
        var (service, sender, _) = Create(a => a.RecipientOverride = "qa@contoso.test");

        var result = await service.SendSupportRequestAsync(Request(), Bundle(), "bundle.zip", default);

        Assert.True(result.Success, result.Message);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("qa@contoso.test", sent.To.Address);
        Assert.StartsWith("[TEST] ", sent.Subject);
    }

    [Fact]
    public async Task NothingIsSentUntilTheSmtpAccountIsSetUp()
    {
        var service = new SupportMailService(
            new InMemoryCredentialStore(), new RecordingSender(), NullLogger<SupportMailService>.Instance);

        var result = await service.SendSupportRequestAsync(Request(), Bundle(), "bundle.zip", default);

        Assert.False(result.Success);
        Assert.Contains("SMTP", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ADescriptionIsRequired(string description)
    {
        var (service, sender, _) = Create();

        var result = await service.SendSupportRequestAsync(Request(description), Bundle(), "bundle.zip", default);

        Assert.False(result.Success);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task ABadReplyAddressIsRefusedBeforeSending()
    {
        var (service, sender, _) = Create();
        var request = Request();
        request.ReplyTo = "not-an-address";

        var result = await service.SendSupportRequestAsync(request, Bundle(), "bundle.zip", default);

        Assert.False(result.Success);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task ABundleOverTheMailboxBudgetIsNotSent()
    {
        var (service, sender, _) = Create();

        var result = await service.SendSupportRequestAsync(Request(), Bundle(tooLarge: true), "bundle.zip", default);

        Assert.False(result.Success);
        Assert.Contains("20 MB", result.Message);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public void TheAttachmentBudgetLeavesRoomForBase64()
    {
        // Mail encoding adds about a third; the encoded size must still fit the 20 MB mailbox.
        var encoded = SupportMailDefaults.MaxAttachmentBytes * 4 / 3;
        Assert.True(encoded < SupportMailDefaults.MailboxLimitBytes);
    }

    [Fact]
    public void ASubjectIsOneLineAndCarriesNoSecret()
    {
        var subject = SupportMailService.BuildSubject(
            "Upload fails\r\nBcc: attacker@evil.test\nConnection Password=hunter2;",
            Guid.Parse("3d221eeb-0000-0000-0000-000000000000"),
            isTest: false);

        Assert.DoesNotContain('\r', subject);
        Assert.DoesNotContain('\n', subject);
        Assert.DoesNotContain("Bcc", subject);
        Assert.Contains("run 3d221eeb", subject);
        Assert.StartsWith("[Migrate ", subject);
    }

    [Fact]
    public void ASecretPastedIntoTheFirstLineIsRedactedFromTheSubject()
    {
        var subject = SupportMailService.BuildSubject("Data Source=x;Password=hunter2", null, isTest: false);

        Assert.DoesNotContain("hunter2", subject);
    }

    [Fact]
    public async Task ASecretInTheDescriptionNeverReachesTheMessageBody()
    {
        var (service, sender, _) = Create();

        await service.SendSupportRequestAsync(
            Request("It fails with Password=hunter2 in the string"), Bundle(), "bundle.zip", default);

        var sent = Assert.Single(sender.Sent);
        Assert.DoesNotContain("hunter2", sent.Body);
        Assert.DoesNotContain("hunter2", sent.Subject);
    }

    [Fact]
    public async Task AServerErrorIsReportedWithoutTheSmtpPassword()
    {
        var (service, sender, _) = Create();
        sender.Throw = new InvalidOperationException("535 auth failed for Password=smtp-password-123");

        var result = await service.SendSupportRequestAsync(Request(), Bundle(), "bundle.zip", default);

        Assert.False(result.Success);
        Assert.DoesNotContain("smtp-password-123", result.Message);
    }

    [Fact]
    public async Task TheTestMessageGoesToTheSenderNotToSupport()
    {
        var (service, sender, _) = Create();

        var result = await service.SendTestAsync(default);

        Assert.True(result.Success, result.Message);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("me@contoso.test", sent.To.Address);
        Assert.Null(sent.AttachmentBytes);
    }

    [Fact]
    public void TheFromAddressFallsBackToAnEmailUserName()
    {
        var from = SupportMailService.ResolveFrom(new SupportMailCredentialSet { UserName = "me@contoso.test" });
        Assert.Equal("me@contoso.test", from?.Address);

        Assert.Null(SupportMailService.ResolveFrom(new SupportMailCredentialSet { UserName = "DOMAIN\\me" }));
    }

    [Fact]
    public void TheSmtpAccountSurvivesARestartThroughTheEncryptedVault()
    {
        var dir = Path.Combine(Path.GetTempPath(), "BoldMigrate_SupportVault_" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var first = new InMemoryCredentialStore(dir))
            {
                first.SetMode(BoldMigrate.Core.Enums.CredentialMode.DpapiLocal);
                first.SetSupportMailCredentials(new SupportMailCredentialSet
                {
                    Host = "smtp.contoso.test",
                    Port = 2525,
                    UserName = "me@contoso.test",
                    Password = "persisted-secret"
                });
            }

            using var second = new InMemoryCredentialStore(dir);
            var stored = second.GetSupportMailCredentials();
            Assert.Equal("smtp.contoso.test", stored?.Host);
            Assert.Equal(2525, stored?.Port);
            Assert.Equal("persisted-secret", stored?.Password);

            // The vault file is encrypted: the password must not appear in clear text on disk.
            var raw = File.ReadAllBytes(Path.Combine(dir, "credentials.vault"));
            Assert.DoesNotContain("persisted-secret", System.Text.Encoding.UTF8.GetString(raw));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
