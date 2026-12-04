using System.Diagnostics;
using System.Text.Json;
using BoldMigrate.Engine.Logging;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Finds an Anthropic API key that a Claude installation on this machine has already been given,
/// so an operator who has one does not paste it a second time.
///
/// <para><b>What this deliberately does not do.</b> Claude Code and the Claude desktop app sign in
/// with an OAuth token held in <c>~/.claude/.credentials.json</c>. That token authenticates a
/// Claude.ai subscription, not the Anthropic API — it is not an API key, api.anthropic.com will not
/// take it, and using it as one would be a misuse of the sign-in. This class never opens that file;
/// it only notes whether it exists, so the UI can say why nothing was picked up instead of leaving
/// the operator wondering.</para>
///
/// <para>The three places a real key does live are the ones read here: the
/// <c>ANTHROPIC_API_KEY</c> environment variable, <c>env.ANTHROPIC_API_KEY</c> in the operator's
/// own <c>~/.claude/settings.json</c>, and the <c>apiKeyHelper</c> command those settings may name,
/// whose documented job is to print an API key on stdout.</para>
///
/// <para>Only the user-scope settings files are read. A <c>.claude/settings.json</c> inside a
/// repository being worked on is not — a project file is not the operator's own configuration, and
/// <c>apiKeyHelper</c> runs a command.</para>
/// </summary>
public sealed class LocalClaudeKeyLocator
{
    public const string EnvironmentVariableName = "ANTHROPIC_API_KEY";

    /// <summary>Where a discovered key came from. Values are a public contract with the UI.</summary>
    public const string SourceEnvironment = "environment";
    public const string SourceClaudeSettings = "claude-settings";
    public const string SourceClaudeHelper = "claude-apikeyhelper";

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(15);

    private readonly ILogger<LocalClaudeKeyLocator>? _logger;
    private readonly object _gate = new();
    private readonly Func<string> _homeDirectory;

    private LocalClaudeScan? _cached;
    private DateTimeOffset _cachedAtUtc;

    public LocalClaudeKeyLocator(ILogger<LocalClaudeKeyLocator>? logger = null, Func<string>? homeDirectory = null)
    {
        _logger = logger;
        _homeDirectory = homeDirectory ?? DefaultHomeDirectory;
    }

    /// <summary>A key found on this machine, and the non-secret description of where.</summary>
    /// <param name="ApiKey">The key. Never logged, never put in a response body.</param>
    /// <param name="Source">One of the <c>Source*</c> constants.</param>
    /// <param name="Detail">A path or command name an operator can act on. Safe to display.</param>
    public sealed record LocalClaudeKey(string ApiKey, string Source, string Detail);

    /// <param name="Key">The key found, or null.</param>
    /// <param name="ClaudeInstalled">Whether a <c>~/.claude</c> directory exists at all.</param>
    /// <param name="SubscriptionLoginOnly">
    /// True when Claude is signed in but no API key was found — the case where the honest answer is
    /// "that sign-in is not an API key", not "nothing is installed".
    /// </param>
    /// <param name="Note">One sentence for the operator. Never contains a secret.</param>
    public sealed record LocalClaudeScan(
        LocalClaudeKey? Key,
        bool ClaudeInstalled,
        bool SubscriptionLoginOnly,
        string? Note);

    /// <summary>
    /// Scans, at most once every five minutes. <paramref name="allowHelperCommand"/> is the
    /// operator's switch for running <c>apiKeyHelper</c>; with it off, the files are still read.
    /// </summary>
    public LocalClaudeScan Scan(bool allowHelperCommand = true, bool forceRefresh = false)
    {
        lock (_gate)
        {
            if (!forceRefresh
                && _cached != null
                && DateTimeOffset.UtcNow - _cachedAtUtc < CacheLifetime)
            {
                return _cached;
            }

            var scan = ScanUncached(allowHelperCommand);
            _cached = scan;
            _cachedAtUtc = DateTimeOffset.UtcNow;
            return scan;
        }
    }

    /// <summary>The key alone, or null. Convenience for the provider fallback chain.</summary>
    public string? FindKey(bool allowHelperCommand = true) => Scan(allowHelperCommand).Key?.ApiKey;

    private LocalClaudeScan ScanUncached(bool allowHelperCommand)
    {
        var home = _homeDirectory();
        var claudeDir = string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, ".claude");
        var installed = claudeDir != null && Directory.Exists(claudeDir);

        var envKey = Sanitise(Environment.GetEnvironmentVariable(EnvironmentVariableName));
        if (envKey != null)
        {
            return Found(new LocalClaudeKey(envKey, SourceEnvironment, $"{EnvironmentVariableName} environment variable"), installed);
        }

        var settingsFiles = claudeDir == null
            ? Array.Empty<string>()
            : new[]
            {
                Path.Combine(claudeDir, "settings.local.json"),
                Path.Combine(claudeDir, "settings.json")
            };

        string? helperCommand = null;

        foreach (var file in settingsFiles)
        {
            var parsed = ReadSettings(file);
            if (parsed == null) continue;

            if (parsed.Value.EnvKey != null)
            {
                return Found(new LocalClaudeKey(parsed.Value.EnvKey, SourceClaudeSettings, file), installed);
            }

            helperCommand ??= parsed.Value.ApiKeyHelper;
        }

        if (helperCommand != null && allowHelperCommand)
        {
            var helperKey = RunApiKeyHelper(helperCommand);
            if (helperKey != null)
            {
                return Found(new LocalClaudeKey(helperKey, SourceClaudeHelper, "apiKeyHelper from ~/.claude/settings.json"), installed);
            }
        }

        var signedIn = claudeDir != null && File.Exists(Path.Combine(claudeDir, ".credentials.json"));

        var note = !installed
            ? "No Claude installation was found on this machine."
            : signedIn
                ? "Claude is installed and signed in here, but that sign-in is a Claude subscription token, not an Anthropic API key — it cannot be used to call the API. Add an API key below, or set ANTHROPIC_API_KEY."
                : "Claude is installed here but has no API key configured. Set ANTHROPIC_API_KEY, or add it under \"env\" in ~/.claude/settings.json.";

        return new LocalClaudeScan(null, installed, signedIn, note);
    }

    private LocalClaudeScan Found(LocalClaudeKey key, bool installed)
    {
        _logger?.LogInformation(
            "Picked up an Anthropic API key from {Source} ({Detail}). The key itself is never logged or returned.",
            key.Source,
            key.Detail);

        return new LocalClaudeScan(key, installed, false, $"Using the API key already configured at {key.Detail}.");
    }

    private (string? EnvKey, string? ApiKeyHelper)? ReadSettings(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            // Settings files are small; anything larger is not one, and is not worth parsing.
            var info = new FileInfo(path);
            if (info.Length > 1_000_000) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            string? envKey = null;
            if (doc.RootElement.TryGetProperty("env", out var env)
                && env.ValueKind == JsonValueKind.Object
                && env.TryGetProperty(EnvironmentVariableName, out var envValue)
                && envValue.ValueKind == JsonValueKind.String)
            {
                envKey = Sanitise(envValue.GetString());
            }

            string? helper = null;
            if (doc.RootElement.TryGetProperty("apiKeyHelper", out var helperValue)
                && helperValue.ValueKind == JsonValueKind.String)
            {
                var raw = helperValue.GetString();
                if (!string.IsNullOrWhiteSpace(raw)) helper = raw.Trim();
            }

            return (envKey, helper);
        }
        catch (Exception ex)
        {
            // A malformed or unreadable settings file is not an error worth surfacing: the
            // operator can still paste a key. The path is safe to log; nothing else from it is.
            _logger?.LogDebug("Could not read Claude settings at {Path}: {Reason}", path, Redactor.RedactSecrets(ex.Message));
            return null;
        }
    }

    /// <summary>
    /// Runs the operator's own <c>apiKeyHelper</c> and takes the first line of stdout. Output is
    /// never logged: printing an API key is the whole purpose of the command.
    /// </summary>
    private string? RunApiKeyHelper(string command)
    {
        try
        {
            var isWindows = OperatingSystem.IsWindows();
            var psi = new ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "/bin/sh",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = _homeDirectory()
            };
            psi.ArgumentList.Add(isWindows ? "/c" : "-c");
            psi.ArgumentList.Add(command);

            using var process = Process.Start(psi);
            if (process == null) return null;

            var stdout = process.StandardOutput.ReadToEnd();
            // Drained so the child cannot block on a full stderr pipe. Never read back.
            _ = process.StandardError.ReadToEnd();

            if (!process.WaitForExit((int)HelperTimeout.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                _logger?.LogWarning("The Claude apiKeyHelper command did not finish within {Seconds}s; ignoring it.", HelperTimeout.TotalSeconds);
                return null;
            }

            if (process.ExitCode != 0)
            {
                _logger?.LogWarning("The Claude apiKeyHelper command exited with code {Code}; ignoring it.", process.ExitCode);
                return null;
            }

            var firstLine = stdout
                .Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0);

            return Sanitise(firstLine);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Could not run the Claude apiKeyHelper command: {Reason}", Redactor.RedactSecrets(ex.Message));
            return null;
        }
    }

    /// <summary>
    /// A key is one opaque token. Anything with whitespace or control characters in it is a
    /// message, a prompt or an error — not something to send to a provider as a credential.
    /// </summary>
    private static string? Sanitise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var trimmed = value.Trim();
        if (trimmed.Length < 16 || trimmed.Length > 500) return null;
        if (trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;

        return trimmed;
    }

    private static string DefaultHomeDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home)) return home;

        return Environment.GetEnvironmentVariable("HOME")
               ?? Environment.GetEnvironmentVariable("USERPROFILE")
               ?? string.Empty;
    }
}
