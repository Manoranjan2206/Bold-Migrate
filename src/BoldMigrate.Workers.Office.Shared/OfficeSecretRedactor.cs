using System.Text.RegularExpressions;

namespace BoldMigrate.Workers.Office;

/// <summary>
/// Redacts connection-string credentials and tokens before the Office converter workers
/// write anything to stdout, stderr, or a protocol event.
/// </summary>
internal static class OfficeSecretRedactor
{
    private static readonly Regex PasswordKeyRegex = new(
        @"(?<=(?:Password|Pwd|User\s*ID|Uid|AccountKey|SharedAccessKey|ClientSecret|AccessToken|ApiKey|BOLD_LICENSE_KEY)\s*=\s*)(?:""[^""]*""|'[^']*'|[^;\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BearerTokenRegex = new(
        @"(Bearer\s+)([A-Za-z0-9\-_]{4})([A-Za-z0-9\-_\.]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex JsonSecretRegex = new(
        @"(?<=""(?:password|pwd|secret|token|bearerToken|access_token|licenseKey|connectionString)""\s*:\s*"")(?>(\\.|[^""\\])+)(?="")",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string RedactSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = PasswordKeyRegex.Replace(text, "[redacted]");
        result = BearerTokenRegex.Replace(result, m => m.Groups[1].Value + m.Groups[2].Value + "[redacted]");
        result = JsonSecretRegex.Replace(result, "[redacted]");
        return result;
    }
}
