using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BoldReports.Convertor.CrystalReportToSSRS.ConsoleUi;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Handles application license loading and validation.
    /// </summary>
    partial class Program
    {
        /// <summary>
        /// The keys the converter runs with: the Bold Reports license key, whether it is an offline key, the optional
        /// database logons and the optional Anthropic API key.
        /// </summary>
        internal sealed class LicenseConfiguration
        {
            /// <summary>
            /// Gets or sets the BoldReports license key.
            /// </summary>
            [JsonProperty("licenseKey")]
            public string LicenseKey { get; set; }

            /// <summary>
            /// Gets or sets whether the license key is an offline key.
            /// </summary>
            [JsonProperty("isOfflineKey")]
            public bool IsOfflineKey { get; set; }

            /// <summary>
            /// Gets or sets the optional database logons the previews read live data with
            /// ([{"server", "database", "user", "password"}]); Crystal never stores passwords.
            /// </summary>
            [JsonProperty("databaseLogons")]
            public JArray DatabaseLogons { get; set; }

            /// <summary>The database logons as one line of JSON, or null when there are none.</summary>
            [JsonIgnore]
            internal string DatabaseLogonsJson => DatabaseLogons?.Count > 0 ? DatabaseLogons.ToString(Formatting.None) : null;

            /// <summary>
            /// Gets or sets the optional Anthropic API key that turns the AI assistant on (never printed or logged).
            /// </summary>
            [JsonProperty("anthropicApiKey")]
            public string AnthropicApiKey { get; set; }
        }

        /// <summary>The old keys file (JSON), still read for this release when there is no .env.</summary>
        internal const string LegacyLicenseFileName = "BoldLicense.txt";

        /// <summary>The keys file read at startup (.env, or the old BoldLicense.txt), or null: the keys came from the environment.</summary>
        private static string licenseFile;

        /// <summary>Its Anthropic API key, or null; KeyStore.Ai puts it before the environment and the saved key.</summary>
        private static string licenseAiKey;

        /// <summary>The text of the old BoldLicense.txt as its settings (property names in any case).</summary>
        internal static LicenseConfiguration ReadLicenseConfiguration(string json) => JsonConvert.DeserializeObject<LicenseConfiguration>(json);

        /// <summary>
        /// The keys of a .env file: JSON, <c>{ "licenseKey": "...", "isOfflineKey": false }</c>, with the optional
        /// <c>"anthropicApiKey"</c> and <c>"databaseLogons"</c> (a JSON array). A .env written as <c>NAME=value</c> lines (the
        /// earlier format) is still read; there DATABASE_LOGONS must be a JSON array, and <paramref name="logonsError"/> says
        /// when it is not (the logons are then left out). Invalid JSON throws a <see cref="JsonException"/>.
        /// </summary>
        internal static LicenseConfiguration ReadEnvConfiguration(string text, out string logonsError)
        {
            logonsError = null;
            if ((text ?? string.Empty).TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("{", StringComparison.Ordinal))
            {
                return ReadLicenseConfiguration(text.TrimStart('\uFEFF')) ?? new LicenseConfiguration();
            }
            var values = EnvFile.Parse(text);
            var configuration = new LicenseConfiguration
            {
                LicenseKey = values.Value(EnvFile.LicenseKey),
                IsOfflineKey = EnvFile.IsTrue(values.Value(EnvFile.LicenseOffline)),
                AnthropicApiKey = values.Value(EnvFile.AnthropicKey),
            };
            string logons = values.Value(EnvFile.DatabaseLogons);
            if (logons != null)
            {
                try
                {
                    configuration.DatabaseLogons = JArray.Parse(logons);
                }
                catch (JsonException)
                {
                    // The parser's message can quote the text, and so a password: only the name is shown.
                    logonsError = EnvFile.DatabaseLogons + " is not a JSON array on one line; the previews read without database logons.";
                }
            }
            return configuration;
        }

        /// <summary>
        /// Loads the Bold Reports license, registers and validates it, and hands the validated key to the tools
        /// (Dependencies\tools) through this process's environment: they refuse to run without it. The keys come from
        /// .env beside the converter (or in Dependencies\), else from the BOLD_LICENSE_KEY environment variable, else from
        /// the old BoldLicense.txt (read for this release, with a notice). Prints the setup block's license line.
        /// </summary>
        private static void InitializeLicense()
        {
            string home = AppDomain.CurrentDomain.BaseDirectory;
            Section("Configuration");
            LicenseConfiguration configuration = null;
            string source = null, reading = null;
            bool legacy = false;
            try
            {
                string env = new[] { Path.Combine(home, EnvFile.Name), Path.Combine(home, "Dependencies", EnvFile.Name) }.FirstOrDefault(File.Exists);
                string old = new[] { Path.Combine(home, LegacyLicenseFileName), Path.Combine(home, "Dependencies", LegacyLicenseFileName) }.FirstOrDefault(File.Exists);
                if (env != null)
                {
                    reading = EnvFile.Name;
                    configuration = ReadEnvConfiguration(File.ReadAllText(env, Encoding.UTF8), out string logonsError);
                    source = env;
                    if (logonsError != null)
                    {
                        Hint(logonsError, ConsoleColor.Yellow);
                    }
                }
                if (string.IsNullOrWhiteSpace(configuration?.LicenseKey) && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvFile.LicenseKey)))
                {
                    configuration = configuration ?? new LicenseConfiguration();
                    configuration.LicenseKey = Environment.GetEnvironmentVariable(EnvFile.LicenseKey);
                    configuration.IsOfflineKey = configuration.IsOfflineKey || EnvFile.IsTrue(Environment.GetEnvironmentVariable(EnvFile.LicenseOffline));
                }
                if (string.IsNullOrWhiteSpace(configuration?.LicenseKey) && old != null)
                {
                    // A .env without the license key still gives its Anthropic API key.
                    string envAiKey = configuration?.AnthropicApiKey;
                    reading = LegacyLicenseFileName;
                    configuration = ReadLicenseConfiguration(File.ReadAllText(old, Encoding.UTF8)) ?? new LicenseConfiguration();
                    configuration.AnthropicApiKey = string.IsNullOrWhiteSpace(configuration.AnthropicApiKey) ? envAiKey : configuration.AnthropicApiKey;
                    source = old;
                    legacy = true;
                }
            }
            catch (JsonException ex)
            {
                // The parser's message can quote a value of the file ("Could not convert string to boolean: <value>"), and
                // so a key: only where it failed is shown.
                string where = ex is JsonReaderException reader ? " at line " + reader.LineNumber + ", position " + reader.LinePosition
                    : ex is JsonSerializationException serialization ? " at line " + serialization.LineNumber + ", position " + serialization.LinePosition : string.Empty;
                LicenseFailed("Unreadable", (reading ?? EnvFile.Name) + " is not valid JSON" + where + ". Write the " + EnvFile.Name +
                                            " file beside the converter as " + EnvFile.JsonTemplate + ".");
            }
            catch (Exception ex)
            {
                LicenseFailed("Unreadable", "The keys file could not be read: " + ex.Message);
            }

            string licenseToken = configuration?.LicenseKey?.Trim();
            if (string.IsNullOrWhiteSpace(licenseToken))
            {
                LicenseFailed("Not found", "Add your key as \"" + EnvFile.JsonLicenseKey + "\" in the " + EnvFile.Name + " file beside the converter (" +
                                           EnvFile.JsonTemplate + "), then run the converter again.");
            }

            try
            {
                bool offline = configuration.IsOfflineKey;
                Bold.Licensing.BoldLicenseProvider.RegisterLicense(licenseToken, offline);
                if (!Bold.Licensing.BoldLicenseProvider.ValidateLicense(Bold.Licensing.BoldPlatform.BoldReports, out string message))
                {
                    LicenseFailed("Not accepted", "Bold Reports does not accept the key: " + message + " Check \"" + EnvFile.JsonLicenseKey + "\"" +
                                                  (offline ? " and \"" + EnvFile.JsonOffline + "\"" : string.Empty) + " in " + EnvFile.Name + ".");
                }

                // The tools read the key, and the previews the database logons, from their environment (never the command line).
                Environment.SetEnvironmentVariable(EnvFile.LicenseKey, licenseToken);
                Environment.SetEnvironmentVariable(EnvFile.LicenseOffline, offline ? "1" : "0");
                if (configuration.DatabaseLogonsJson != null)
                {
                    Environment.SetEnvironmentVariable("RPTTORDL_DB_LOGONS", configuration.DatabaseLogonsJson);
                }
                // Not put in the environment: only the AI assistant's process gets it (ReportJob, AiClient).
                licenseFile = source;
                licenseAiKey = configuration.AnthropicApiKey?.Trim();
            }
            catch (Exception ex)
            {
                LicenseFailed("Not accepted", "License validation failed: " + ex.Message);
            }

            Status(Mark.Ok, "Bold Reports license", "Valid", ConsoleColor.Green);
            if (legacy)
            {
                Hint("Read from " + LegacyLicenseFileName + ", which the next version will not read. Move your keys to the " + EnvFile.Name +
                     " file beside the converter.", ConsoleColor.Yellow);
            }
        }

        /// <summary>The license line as failed, how to fix it, and the end of the run.</summary>
        private static void LicenseFailed(string state, string fix)
        {
            Status(Mark.Fail, "Bold Reports license", state, ConsoleColor.Red);
            Hint(fix, ConsoleColor.DarkGray);
            Terminate(1);
        }
    }
}
