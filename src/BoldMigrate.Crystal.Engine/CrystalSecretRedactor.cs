using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Redacts credentials, connection-string passwords, bearer/auth tokens, Bold license keys,
    /// Anthropic keys, and database logon secrets before emitting logs or HTML reports.
    /// </summary>
    public static class CrystalSecretRedactor
    {
        private static readonly Regex PasswordKeyRegex = new Regex(
            @"(?<=(?:Password|Pwd|User\s*ID|Uid|AccountKey|SharedAccessKey|ClientSecret|AccessToken|ApiKey|BOLD_LICENSE_KEY|ANTHROPIC_API_KEY|OPENAI_API_KEY|GEMINI_API_KEY|AZURE_OPENAI_API_KEY|AI_API_KEY|RPTTORDL_DB_LOGONS|DATABASE_LOGONS)\s*=\s*)(?:""[^""]*""|'[^']*'|[^;\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BearerTokenRegex = new Regex(
            @"(Bearer\s+)([A-Za-z0-9\-_]{4})([A-Za-z0-9\-_\.]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AuthHeaderRegex = new Regex(
            @"(?<=(Authorization\s*:\s*)(Bearer|Basic|Negotiate|NTLM)\s+)([^\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex JsonSecretRegex = new Regex(
            @"(?<=""(?:password|pwd|secret|token|bearerToken|serviceAuthorizationToken|access_token|licenseKey|anthropicApiKey|apiKey|databaseLogons|databaseLogonsJson)""\s*:\s*"")(?>(\\.|[^""\\])+)(?="")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex EscapedJsonSecretRegex = new Regex(
            @"(?<=\\""(?:password|pwd|secret|token|bearerToken|serviceAuthorizationToken|access_token|licenseKey|anthropicApiKey|apiKey|databaseLogons|databaseLogonsJson)\\""\s*:\s*\\"")([^""\\]+)(?=\\"")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex XmlPasswordRegex = new Regex(
            @"(?<=<PassWord>)([^<]+)(?=</PassWord>)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ProviderKeyRegex = new Regex(
            @"\b(?:sk-ant-[A-Za-z0-9\-_]{8,}|sk-(?:proj-)?[A-Za-z0-9\-_]{16,}|AIza[A-Za-z0-9\-_]{20,})\b",
            RegexOptions.Compiled);

        public static string RedactSecrets(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string result = PasswordKeyRegex.Replace(text, "[redacted]");
            result = BearerTokenRegex.Replace(result, m => m.Groups[1].Value + m.Groups[2].Value + "[redacted]");
            result = AuthHeaderRegex.Replace(result, "[redacted]");
            result = JsonSecretRegex.Replace(result, "[redacted]");
            result = EscapedJsonSecretRegex.Replace(result, "[redacted]");
            result = XmlPasswordRegex.Replace(result, "[redacted]");
            result = ProviderKeyRegex.Replace(result, "[redacted]");
            return result;
        }
    }
}
