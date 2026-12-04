using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// The keys file beside the converter, <c>.env</c>: JSON, <c>{ "licenseKey": "...", "isOfflineKey": false }</c>, with the
    /// optional <c>"anthropicApiKey"</c> and <c>"databaseLogons"</c> (read by <c>Program.ReadEnvConfiguration</c>). A .env in
    /// the earlier format, one <c>NAME=value</c> per line (<c>#</c> comments, an optional <c>export </c> prefix and quotes), is
    /// still read (<see cref="Parse"/>). The repository keeps the template <c>console/.env.example</c> (no keys); a build
    /// writes it as <c>.env</c> only where there is no <c>.env</c> yet, so the output folder holds one keys file and the
    /// user's keys survive every build. The <c>NAME</c> constants below are also the environment variables the converter
    /// reads (BOLD_LICENSE_KEY) and hands the validated key to its tools with.
    /// </summary>
    internal static class EnvFile
    {
        /// <summary>The keys file the converter reads.</summary>
        public const string Name = ".env";

        /// <summary>The license key's property in the JSON keys file.</summary>
        public const string JsonLicenseKey = "licenseKey";

        /// <summary>The offline flag's property in the JSON keys file (true for an offline license key).</summary>
        public const string JsonOffline = "isOfflineKey";

        /// <summary>The Anthropic API key's property in the JSON keys file (optional).</summary>
        public const string JsonAnthropicKey = "anthropicApiKey";

        /// <summary>The keys file as the user writes it (shown in messages).</summary>
        public const string JsonTemplate = "{ \"licenseKey\": \"<your key>\", \"isOfflineKey\": false }";


        /// <summary>The Bold Reports license key (required).</summary>
        public const string LicenseKey = "BOLD_LICENSE_KEY";

        /// <summary>true (or 1) for an offline license key.</summary>
        public const string LicenseOffline = "BOLD_LICENSE_OFFLINE";

        /// <summary>The Anthropic API key of the AI assistant (optional).</summary>
        public const string AnthropicKey = "ANTHROPIC_API_KEY";

        /// <summary>The database logons the previews read live data with: a JSON array on one line.</summary>
        public const string DatabaseLogons = "DATABASE_LOGONS";

        /// <summary>The values of <paramref name="file"/> (names in any case; a later line wins).</summary>
        public static Dictionary<string, string> Read(string file) => Parse(File.ReadAllText(file, Encoding.UTF8));

        /// <summary>The values of the text of a keys file. A line that is not <c>NAME=value</c> is left out.</summary>
        internal static Dictionary<string, string> Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }
                if (line.StartsWith("export ", StringComparison.Ordinal))
                {
                    line = line.Substring(7).TrimStart();
                }
                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }
                string name = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[value.Length - 1] == value[0])
                {
                    value = value.Substring(1, value.Length - 2);
                }
                else
                {
                    // An unquoted value ends at a comment that follows a space.
                    int comment = value.IndexOf(" #", StringComparison.Ordinal);
                    if (comment >= 0)
                    {
                        value = value.Substring(0, comment).TrimEnd();
                    }
                }
                values[name] = value;
            }
            return values;
        }

        /// <summary>The value of <paramref name="name"/>, trimmed, or null when it is missing or empty.</summary>
        public static string Value(this Dictionary<string, string> values, string name) =>
            values != null && values.TryGetValue(name, out string value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        /// <summary>Whether a value reads as true (true, yes, 1).</summary>
        public static bool IsTrue(string value) =>
            value != null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1");

        /// <summary>
        /// Whether the licence should be validated offline. An absent BOLD_LICENSE_OFFLINE means yes,
        /// matching how the environment variable itself has always been read (anything but "0").
        /// This matters for speed: online validation is a network round-trip on <em>every</em> launch of
        /// BoldRender.exe, and one report's expression bisection can launch it dozens of times. An
        /// operator who writes a .env holding only BOLD_LICENSE_KEY used to pay all of them.
        /// </summary>
        public static bool IsOfflineValidation(string value) =>
            value == null ||
            !(value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
              value.Equals("no", StringComparison.OrdinalIgnoreCase) ||
              value == "0");
    }
}
