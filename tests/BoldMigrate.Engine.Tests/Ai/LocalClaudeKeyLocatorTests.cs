using System.Text.Json;
using BoldMigrate.Engine.Ai;

namespace BoldMigrate.Engine.Tests.Ai;

/// <summary>
/// The locator's job is to find a key an operator already has, and to be honest when there isn't
/// one. The case worth guarding hardest is the Claude sign-in: it is a subscription token, not an
/// API key, and it must never be picked up as one.
/// </summary>
public class LocalClaudeKeyLocatorTests : IDisposable
{
    private readonly string _home;
    private readonly string _claudeDir;
    private readonly string? _savedEnv;

    public LocalClaudeKeyLocatorTests()
    {
        _home = Path.Combine(Path.GetTempPath(), "bm-claude-" + Guid.NewGuid().ToString("N"));
        _claudeDir = Path.Combine(_home, ".claude");
        Directory.CreateDirectory(_claudeDir);

        _savedEnv = Environment.GetEnvironmentVariable(LocalClaudeKeyLocator.EnvironmentVariableName);
        Environment.SetEnvironmentVariable(LocalClaudeKeyLocator.EnvironmentVariableName, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(LocalClaudeKeyLocator.EnvironmentVariableName, _savedEnv);
        try { Directory.Delete(_home, recursive: true); } catch { /* best effort */ }
    }

    private LocalClaudeKeyLocator Locator() => new(logger: null, homeDirectory: () => _home);

    private void WriteSettings(string fileName, object content) =>
        File.WriteAllText(Path.Combine(_claudeDir, fileName), JsonSerializer.Serialize(content));

    [Fact]
    public void TheEnvironmentVariableWinsOverEverythingElse()
    {
        Environment.SetEnvironmentVariable(LocalClaudeKeyLocator.EnvironmentVariableName, "sk-ant-from-environment-0001");
        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-from-settings-0001" } });

        var scan = Locator().Scan();

        Assert.NotNull(scan.Key);
        Assert.Equal(LocalClaudeKeyLocator.SourceEnvironment, scan.Key!.Source);
        Assert.Equal("sk-ant-from-environment-0001", scan.Key.ApiKey);
    }

    [Fact]
    public void AKeyInClaudeSettingsIsPickedUpAndTheFileIsNamed()
    {
        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-from-settings-0002" } });

        var scan = Locator().Scan();

        Assert.NotNull(scan.Key);
        Assert.Equal(LocalClaudeKeyLocator.SourceClaudeSettings, scan.Key!.Source);
        Assert.Equal("sk-ant-from-settings-0002", scan.Key.ApiKey);
        Assert.Contains("settings.json", scan.Key.Detail);
    }

    [Fact]
    public void TheLocalSettingsFileIsPreferredOverTheSharedOne()
    {
        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-shared-0003" } });
        WriteSettings("settings.local.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-local-0003" } });

        var scan = Locator().Scan();

        Assert.Equal("sk-ant-local-0003", scan.Key?.ApiKey);
    }

    /// <summary>
    /// The whole point of the guard rail: a signed-in Claude install is not a configured API key.
    /// </summary>
    [Fact]
    public void ASubscriptionSignInIsNotTreatedAsAnApiKey()
    {
        File.WriteAllText(
            Path.Combine(_claudeDir, ".credentials.json"),
            """{"claudeAiOauth":{"accessToken":"sk-ant-oat01-should-never-be-used","refreshToken":"x"}}""");

        var scan = Locator().Scan();

        Assert.Null(scan.Key);
        Assert.True(scan.ClaudeInstalled);
        Assert.True(scan.SubscriptionLoginOnly);
        Assert.Contains("not an Anthropic API key", scan.Note);
    }

    [Fact]
    public void NoClaudeDirectoryIsReportedAsNotInstalled()
    {
        Directory.Delete(_claudeDir, recursive: true);

        var scan = Locator().Scan();

        Assert.Null(scan.Key);
        Assert.False(scan.ClaudeInstalled);
    }

    [Fact]
    public void AMalformedSettingsFileIsIgnoredRatherThanThrowing()
    {
        File.WriteAllText(Path.Combine(_claudeDir, "settings.json"), "{ this is not json");

        var scan = Locator().Scan();

        Assert.Null(scan.Key);
        Assert.True(scan.ClaudeInstalled);
    }

    /// <summary>
    /// A helper that prints a sentence has failed, however exit code 0 it was. Only one opaque
    /// token is a key, so anything with a space in it is refused rather than sent to a provider.
    /// </summary>
    [Theory]
    [InlineData("not a key at all")]
    [InlineData("short")]
    [InlineData("")]
    public void SettingsValuesThatCannotBeAKeyAreRefused(string value)
    {
        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = value } });

        Assert.Null(Locator().Scan().Key);
    }

    [Fact]
    public void TheApiKeyHelperIsRunOnlyWhenItIsAllowed()
    {
        var command = OperatingSystem.IsWindows()
            ? "echo sk-ant-from-helper-0004"
            : "printf 'sk-ant-from-helper-0004\\n'";
        WriteSettings("settings.json", new { apiKeyHelper = command });

        Assert.Null(Locator().Scan(allowHelperCommand: false).Key);

        var allowed = Locator().Scan(allowHelperCommand: true);
        Assert.Equal(LocalClaudeKeyLocator.SourceClaudeHelper, allowed.Key?.Source);
        Assert.Equal("sk-ant-from-helper-0004", allowed.Key?.ApiKey);
    }

    [Fact]
    public void AFailingApiKeyHelperLeavesTheOperatorWithAnEmptyResultRatherThanAnError()
    {
        WriteSettings("settings.json", new { apiKeyHelper = "exit 7" });

        var scan = Locator().Scan();

        Assert.Null(scan.Key);
        Assert.True(scan.ClaudeInstalled);
    }

    [Fact]
    public void TheScanIsCachedUntilItIsForcedToRefresh()
    {
        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-first-0005" } });

        var locator = Locator();
        Assert.Equal("sk-ant-first-0005", locator.Scan().Key?.ApiKey);

        WriteSettings("settings.json", new { env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-ant-second-0005" } });

        Assert.Equal("sk-ant-first-0005", locator.Scan().Key?.ApiKey);
        Assert.Equal("sk-ant-second-0005", locator.Scan(forceRefresh: true).Key?.ApiKey);
    }
}
