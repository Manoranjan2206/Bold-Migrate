using BoldMigrate.Engine.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BoldMigrate.Engine.Tests.Support;

public class SupportMailClientServiceTests
{
    private sealed class FakeLauncher : ISupportMailClientLauncher
    {
        public List<MailClientDraft> Drafts { get; } = new();
        public string Method { get; set; } = "outlook";
        public Exception? Throw { get; set; }

        public MailClientLaunchResult Launch(MailClientDraft draft)
        {
            if (Throw != null) throw Throw;
            Drafts.Add(draft);
            return new MailClientLaunchResult(Method, Method != "none", "detail");
        }
    }

    private static (SupportMailClientService Service, FakeLauncher Launcher) Create()
    {
        var launcher = new FakeLauncher();
        return (new SupportMailClientService(launcher, NullLogger<SupportMailClientService>.Instance), launcher);
    }

    private static SupportRequest Request(string description = "The viewer will not open.") => new() { Description = description };

    private static SupportBundle Bundle(bool tooLarge = false) => new(new byte[2048], LogDropped: false, TooLarge: tooLarge);

    [Fact]
    public void TheDraftIsAddressedToSupportWithTheZipAttached()
    {
        var (service, launcher) = Create();

        var result = service.Open(Request(), Bundle(), @"C:\data\support-requests\bundle.zip");

        Assert.True(result.Success, result.Message);
        Assert.Equal("outlook", result.Method);
        var draft = Assert.Single(launcher.Drafts);
        Assert.Equal("support@boldreports.com", draft.To);
        Assert.Equal(@"C:\data\support-requests\bundle.zip", draft.AttachmentPath);
        Assert.StartsWith("[Migrate ", draft.Subject);
        Assert.Contains("The viewer will not open.", draft.Body);
    }

    [Fact]
    public void ASecretInTheDescriptionNeverReachesTheDraft()
    {
        var (service, launcher) = Create();

        service.Open(Request("Fails with Password=hunter2 in the string"), Bundle(), "bundle.zip");

        var draft = Assert.Single(launcher.Drafts);
        Assert.DoesNotContain("hunter2", draft.Body);
        Assert.DoesNotContain("hunter2", draft.Subject);
    }

    [Fact]
    public void TheBodyDoesNotNameAReplyAddressBecauseTheCustomerSendsFromTheirOwnMailbox()
    {
        var (service, launcher) = Create();

        service.Open(Request(), Bundle(), "bundle.zip");

        Assert.DoesNotContain("Customer e-mail", Assert.Single(launcher.Drafts).Body);
    }

    [Fact]
    public void AMailtoFallbackTellsTheCustomerToAttachTheFile()
    {
        var (service, launcher) = Create();
        launcher.Method = "mailto";

        var result = service.Open(Request(), Bundle(), "bundle.zip");

        Assert.True(result.Success);
        Assert.Equal("mailto", result.Method);
        Assert.Contains("Attach the details file", result.Message);
    }

    [Fact]
    public void WhenNoMailProgramOpensTheFileIsStillOfferedForManualSending()
    {
        var (service, launcher) = Create();
        launcher.Method = "none";

        var result = service.Open(Request(), Bundle(), "bundle.zip");

        Assert.False(result.Success);
        Assert.Equal("bundle.zip", result.AttachmentPath);
    }

    [Fact]
    public void ALauncherFailureIsReportedWithoutThrowing()
    {
        var (service, launcher) = Create();
        launcher.Throw = new InvalidOperationException("boom Password=hunter2");

        var result = service.Open(Request(), Bundle(), "bundle.zip");

        Assert.False(result.Success);
        Assert.DoesNotContain("hunter2", result.Message);
        Assert.Equal("bundle.zip", result.AttachmentPath);
    }

    [Fact]
    public void ABundleOverTheMailboxBudgetIsNotOpened()
    {
        var (service, launcher) = Create();

        var result = service.Open(Request(), Bundle(tooLarge: true), "bundle.zip");

        Assert.False(result.Success);
        Assert.Contains("20 MB", result.Message);
        Assert.Empty(launcher.Drafts);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ADescriptionIsRequired(string description)
    {
        Assert.NotNull(SupportMailClientService.Precheck(Request(description)));
    }

    [Fact]
    public void TheMailtoLinkEncodesEverythingSoNoHeaderCanBeInjected()
    {
        var url = WindowsMailClientLauncher.BuildMailtoUrl(
            "support@boldreports.com",
            "Broken\r\nBcc: attacker@evil.test",
            "Line one\r\nBcc: attacker@evil.test&cc=x@evil.test");

        Assert.StartsWith("mailto:support%40boldreports.com?subject=", url);
        Assert.DoesNotContain('\r', url);
        Assert.DoesNotContain('\n', url);
        Assert.DoesNotContain(" ", url);
        Assert.Equal(2, url.Split("&body=").Length); // exactly one body parameter
        Assert.DoesNotContain("&cc=", url);
        Assert.Equal(1, url.Split('?').Length - 1);
    }

    [Fact]
    public void ALongBodyIsTrimmedToKeepTheLinkShortButTheSubjectSurvives()
    {
        var url = WindowsMailClientLauncher.BuildMailtoUrl(
            "support@boldreports.com", "[Migrate 1.0] Short subject", new string('x', 20000));

        Assert.True(url.Length <= 1800, $"Link was {url.Length} characters.");
        Assert.Contains("Short%20subject", url);
    }
}
