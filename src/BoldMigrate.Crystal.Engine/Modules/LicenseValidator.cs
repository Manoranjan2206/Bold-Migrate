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

        internal sealed class LicenseProbeResult
        {
            public bool Configured { get; set; }
            public string Source { get; set; } = "none";
            public bool Valid { get; set; }
            public string ErrorCode { get; set; }
            public string StateLabel { get; set; } = string.Empty;
            public string Message { get; set; } = string.Empty;
            public string Remedy { get; set; } = string.Empty;
            public bool LegacyNotice { get; set; }
            public string LicenseFilePath { get; set; }
            public string AiKey { get; set; }
        }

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
        /// (Dependencies\tools) through this process's environment: they refuse to run without it.
        /// Throws <see cref="CrystalConversionAbortException"/> when missing, unreadable, or invalid.
        /// </summary>
        internal static void InitializeLicense()
        {
            Section("Configuration");
            LicenseProbeResult probe = ProbeAndRegisterLicense(hintWarning: message => Hint(message, ConsoleColor.Yellow));
            if (!probe.Valid)
            {
                Status(Mark.Fail, "Bold Reports license", probe.StateLabel, ConsoleColor.Red);
                if (!string.IsNullOrEmpty(probe.Remedy))
                {
                    Hint(probe.Remedy, ConsoleColor.DarkGray);
                }
                throw new CrystalConversionAbortException(probe.ErrorCode ?? "LIC-001", probe.Message);
            }

            Status(Mark.Ok, "Bold Reports license", "Valid", ConsoleColor.Green);
            if (probe.LegacyNotice)
            {
                Hint("Read from " + LegacyLicenseFileName + ", which the next version will not read. Move your keys to the " + EnvFile.Name +
                     " file beside the converter.", ConsoleColor.Yellow);
            }
        }

        internal static LicenseProbeResult ProbeAndRegisterLicense(Action<string> hintWarning = null)
        {
            string home = AppDomain.CurrentDomain.BaseDirectory;
            LicenseConfiguration configuration = null;
            string source = null, reading = null, sourceLabel = "none";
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
                    sourceLabel = EnvFile.Name;
                    if (logonsError != null)
                    {
                        hintWarning?.Invoke(logonsError);
                    }
                }
                if (string.IsNullOrWhiteSpace(configuration?.LicenseKey) && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvFile.LicenseKey)))
                {
                    configuration = configuration ?? new LicenseConfiguration();
                    configuration.LicenseKey = Environment.GetEnvironmentVariable(EnvFile.LicenseKey);
                    configuration.IsOfflineKey = configuration.IsOfflineKey || EnvFile.IsTrue(Environment.GetEnvironmentVariable(EnvFile.LicenseOffline));
                    if (sourceLabel == "none")
                    {
                        sourceLabel = EnvFile.LicenseKey;
                    }
                }
                if (string.IsNullOrWhiteSpace(configuration?.LicenseKey) && old != null)
                {
                    string envAiKey = configuration?.AnthropicApiKey;
                    reading = LegacyLicenseFileName;
                    configuration = ReadLicenseConfiguration(File.ReadAllText(old, Encoding.UTF8)) ?? new LicenseConfiguration();
                    configuration.AnthropicApiKey = string.IsNullOrWhiteSpace(configuration.AnthropicApiKey) ? envAiKey : configuration.AnthropicApiKey;
                    source = old;
                    sourceLabel = LegacyLicenseFileName;
                    legacy = true;
                }
            }
            catch (JsonException ex)
            {
                string where = ex is JsonReaderException reader ? " at line " + reader.LineNumber + ", position " + reader.LinePosition
                    : ex is JsonSerializationException serialization ? " at line " + serialization.LineNumber + ", position " + serialization.LinePosition : string.Empty;
                string message = (reading ?? EnvFile.Name) + " is not valid JSON" + where + ".";
                string fix = "Enter your Bold Reports License Key in Step 1 (Crystal Setup & DB Logons) or set " + EnvFile.LicenseKey +
                             " (optional CLI fallback: fix " + EnvFile.Name + " beside the worker).";
                return new LicenseProbeResult
                {
                    Configured = true,
                    Source = sourceLabel,
                    Valid = false,
                    ErrorCode = "LIC-UNREADABLE",
                    StateLabel = "Unreadable",
                    Message = message,
                    Remedy = fix,
                    LicenseFilePath = source,
                };
            }
            catch (Exception ex)
            {
                string msg = "The keys file could not be read: " + CrystalSecretRedactor.RedactSecrets(ex.Message);
                return new LicenseProbeResult
                {
                    Configured = source != null,
                    Source = sourceLabel,
                    Valid = false,
                    ErrorCode = "LIC-UNREADABLE",
                    StateLabel = "Unreadable",
                    Message = msg,
                    Remedy = msg,
                    LicenseFilePath = source,
                };
            }

            string licenseToken = configuration?.LicenseKey?.Trim();
            if (string.IsNullOrWhiteSpace(licenseToken))
            {
                string fix = "Enter your Bold Reports License Key in Step 1 (Crystal Setup & DB Logons) or set the " +
                             EnvFile.LicenseKey + " environment variable (optional CLI fallback: " + EnvFile.Name + " beside the worker).";
                return new LicenseProbeResult
                {
                    Configured = false,
                    Source = "none",
                    Valid = false,
                    ErrorCode = "LIC-NOT-FOUND",
                    StateLabel = "Not found",
                    Message = "The Bold Reports license key was not found.",
                    Remedy = fix,
                    LicenseFilePath = source,
                    AiKey = configuration?.AnthropicApiKey?.Trim(),
                };
            }

            try
            {
                bool offline = configuration.IsOfflineKey;
                Bold.Licensing.BoldLicenseProvider.RegisterLicense(licenseToken, offline);
                if (!Bold.Licensing.BoldLicenseProvider.ValidateLicense(Bold.Licensing.BoldPlatform.BoldReports, out string message))
                {
                    string safeValidationMessage = CrystalSecretRedactor.RedactSecrets(message);
                    string fix = "Bold Reports does not accept the key: " + safeValidationMessage +
                                 " Check the Bold Reports License Key" + (offline ? " and Offline Key setting" : string.Empty) +
                                 " in Step 1 (Crystal Setup & DB Logons) or " + EnvFile.LicenseKey + " (optional CLI fallback: " + EnvFile.Name + ").";
                    return new LicenseProbeResult
                    {
                        Configured = true,
                        Source = sourceLabel,
                        Valid = false,
                        ErrorCode = "LIC-001",
                        StateLabel = "Not accepted",
                        Message = "The Bold Reports license is not valid: " + safeValidationMessage,
                        Remedy = fix,
                        LicenseFilePath = source,
                        AiKey = configuration?.AnthropicApiKey?.Trim(),
                    };
                }

                Environment.SetEnvironmentVariable(EnvFile.LicenseKey, licenseToken);
                Environment.SetEnvironmentVariable(EnvFile.LicenseOffline, offline ? "1" : "0");
                if (configuration.DatabaseLogonsJson != null)
                {
                    Environment.SetEnvironmentVariable("RPTTORDL_DB_LOGONS", configuration.DatabaseLogonsJson);
                }

                licenseFile = source;
                licenseAiKey = configuration.AnthropicApiKey?.Trim();

                return new LicenseProbeResult
                {
                    Configured = true,
                    Source = sourceLabel,
                    Valid = true,
                    StateLabel = "Valid",
                    Message = "Bold Reports license is valid.",
                    LegacyNotice = legacy,
                    LicenseFilePath = source,
                    AiKey = licenseAiKey,
                };
            }
            catch (Exception ex)
            {
                string safeEx = CrystalSecretRedactor.RedactSecrets(ex.Message);
                return new LicenseProbeResult
                {
                    Configured = true,
                    Source = sourceLabel,
                    Valid = false,
                    ErrorCode = "LIC-001",
                    StateLabel = "Not accepted",
                    Message = "License validation failed: " + safeEx,
                    Remedy = "Check the Bold Reports License Key in Step 1 (Crystal Setup & DB Logons) or " +
                             EnvFile.LicenseKey + " (optional CLI fallback: " + EnvFile.Name + ").",
                    LicenseFilePath = source,
                    AiKey = configuration?.AnthropicApiKey?.Trim(),
                };
            }
        }
    }
}
