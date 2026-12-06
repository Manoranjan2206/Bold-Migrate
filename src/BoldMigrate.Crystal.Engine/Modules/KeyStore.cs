using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// The Anthropic API key of the AI assistant (optional; the Bold Reports license key is LicenseValidator's). It comes
    /// from ANTHROPIC_API_KEY in the .env file beside the program (or "anthropicApiKey" of the old BoldLicense.txt), else
    /// from the ANTHROPIC_API_KEY environment variable, else from the key saved for the current Windows user
    /// (DPAPI-encrypted, %APPDATA%\CrystalReportToSSRSConverter\keys.dat). Adopted from RptToRdl Studio's KeyStore. The key
    /// is never printed or logged; only the assistant's process receives it, in its environment. The store also keeps
    /// whether the user skipped the key when the console asked for it, so it is asked for once.
    /// </summary>
    internal static class KeyStore
    {
        public const string AiVariable = "ANTHROPIC_API_KEY";

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CrystalReportToSSRSConverter.keys.v1");

        /// <summary>The saved keys of this Windows user.</summary>
        internal static string SavedFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CrystalReportToSSRSConverter", "keys.dat");

        /// <summary>The Anthropic API key and where it comes from (never the key itself, nor a path, in the source), or null: no AI assistant.</summary>
        /// <param name="fileKey">The key of the keys file (.env, or the old BoldLicense.txt), or null.</param>
        /// <param name="licenseFile">The path of that file (its name is the source text).</param>
        public static (string key, string source)? Ai(string fileKey, string licenseFile) =>
            Ai(fileKey, licenseFile, Environment.GetEnvironmentVariable, () => Read(SavedFile, "ai"));

        /// <summary>The precedence on its own: the keys file, then the environment, then the saved key.</summary>
        internal static (string key, string source)? Ai(string fileKey, string licenseFile, Func<string, string> environment, Func<string> saved)
        {
            if (!string.IsNullOrWhiteSpace(fileKey))
            {
                return (fileKey.Trim(), "the " + (string.IsNullOrEmpty(licenseFile) ? "keys" : Path.GetFileName(licenseFile)) + " file");
            }
            if (environment(AiVariable) is string env && env.Trim().Length > 0)
            {
                return (env.Trim(), "the environment variable " + AiVariable);
            }
            return saved() is string key && key.Trim().Length > 0 ? (key.Trim(), "saved for this Windows user") : ((string, string)?)null;
        }

        public static void SaveAi(string key) => Write(SavedFile, "ai", key.Trim());

        /// <summary>
        /// Resolves the API key for the active AI provider (<see cref="Settings.AiProvider"/>):
        /// checks explicit <c>AI_API_KEY</c>, then provider-specific variables (<c>OPENAI_API_KEY</c>,
        /// <c>GEMINI_API_KEY</c>, <c>AZURE_OPENAI_API_KEY</c>, <c>ANTHROPIC_API_KEY</c>), or falls back
        /// to <see cref="Ai(string, string)"/> when using Anthropic.
        /// </summary>
        internal static (string key, string source)? ResolveAiCredentials(Settings settings, string fileKey, string licenseFile)
        {
            string envProvider = Environment.GetEnvironmentVariable("AI_PROVIDER");
            string provider = !string.IsNullOrWhiteSpace(envProvider)
                ? envProvider.Trim().ToLowerInvariant()
                : (settings?.AiProvider ?? "anthropic").Trim().ToLowerInvariant();
            if (provider == "azure" || provider == "azureopenai") provider = "azure-openai";
            if (provider == "google") provider = "gemini";

            string envGeneric = Environment.GetEnvironmentVariable("AI_API_KEY");
            if (!string.IsNullOrWhiteSpace(envGeneric))
            {
                return (envGeneric.Trim(), "AI_API_KEY (" + provider + ")");
            }

            if (provider == "openai")
            {
                string k = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
                return string.IsNullOrWhiteSpace(k) ? ((string, string)?)null : (k.Trim(), "OPENAI_API_KEY");
            }
            if (provider == "gemini")
            {
                string k = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
                return string.IsNullOrWhiteSpace(k) ? ((string, string)?)null : (k.Trim(), "GEMINI_API_KEY");
            }
            if (provider == "azure-openai")
            {
                string k = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY");
                return string.IsNullOrWhiteSpace(k) ? ((string, string)?)null : (k.Trim(), "AZURE_OPENAI_API_KEY");
            }

            return Ai(fileKey, licenseFile);
        }

        /// <summary>Removes the saved key and the skip, so the console asks for a key again.</summary>
        public static void ClearAi()
        {
            Write(SavedFile, "ai", null);
            Write(SavedFile, "ai-skipped", null);
        }

        /// <summary>Whether the user skipped the key when the console asked for it (it is then not asked for again).</summary>
        public static bool AiSkipped => Read(SavedFile, "ai-skipped") == "1";

        /// <summary>Notes that the user skipped the key.</summary>
        public static void SkipAi() => Write(SavedFile, "ai-skipped", "1");

        /// <summary>Reads a key from the console without echoing it (a star per character).</summary>
        public static string ReadSecret(string prompt)
        {
            Console.Write(prompt);
            if (Console.IsInputRedirected)
            {
                return (Console.ReadLine() ?? string.Empty).Trim();
            }
            var text = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter)
                {
                    break;
                }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (text.Length > 0)
                    {
                        text.Length--;
                        Console.Write("\b \b");
                    }
                    continue;
                }
                if (!char.IsControl(key.KeyChar))
                {
                    text.Append(key.KeyChar);
                    Console.Write('*');
                }
            }
            Console.WriteLine();
            return text.ToString().Trim();
        }

        static Dictionary<string, string> Load(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
                    return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(plain)) ?? new Dictionary<string, string>();
                }
            }
            catch (Exception)
            {
                // Another user's or a damaged file: treated as empty.
            }
            return new Dictionary<string, string>();
        }

        internal static string Read(string file, string name) => Load(file).TryGetValue(name, out string value) && !string.IsNullOrEmpty(value) ? value : null;

        internal static void Write(string file, string name, string value)
        {
            Dictionary<string, string> keys = Load(file);
            if (value == null)
            {
                keys.Remove(name);
            }
            else
            {
                keys[name] = value;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            byte[] plain = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(keys));
            File.WriteAllBytes(file, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
    }
}
