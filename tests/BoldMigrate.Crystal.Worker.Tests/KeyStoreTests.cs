using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// Where the AI assistant's Anthropic API key comes from (KeyStore.Ai): ANTHROPIC_API_KEY in .env (or "anthropicApiKey" of the old BoldLicense.txt), else
    /// ANTHROPIC_API_KEY, else the key saved for the Windows user. A fake environment, license file and store: no real
    /// key, no network, nothing written outside a temp folder.
    /// </summary>
    public class KeyStoreTests
    {
        private const string FileKey = "sk-ant-example-file-000000000000000000000000";
        private const string EnvKey = "sk-ant-example-env-0000000000000000000000000";
        private const string SavedKey = "sk-ant-example-saved-00000000000000000000000";
        private const string LicensePath = @"C:\Converter\.env";

        private static Func<string, string> FakeEnvironment(string key) =>
            name => name == "ANTHROPIC_API_KEY" ? key : null;

        [Fact]
        public void TheLicenseFileKeyComesFirst()
        {
            (string key, string source)? found = KeyStore.Ai(FileKey, LicensePath, FakeEnvironment(EnvKey), () => SavedKey);

            Assert.Equal(FileKey, found?.key);
            Assert.Equal("the .env file", found?.source);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void WithoutAFileKeyTheEnvironmentComesBeforeTheSavedKey(string fileKey)
        {
            (string key, string source)? found = KeyStore.Ai(fileKey, LicensePath, FakeEnvironment(" " + EnvKey + " "), () => SavedKey);

            Assert.Equal(EnvKey, found?.key);
            Assert.Equal("the environment variable ANTHROPIC_API_KEY", found?.source);
        }

        [Fact]
        public void TheSavedKeyComesLast()
        {
            (string key, string source)? found = KeyStore.Ai(null, LicensePath, FakeEnvironment("  "), () => SavedKey);

            Assert.Equal(SavedKey, found?.key);
            Assert.Equal("saved for this Windows user", found?.source);
        }

        [Fact]
        public void NoKeyAnywhereIsNoAiAssistant()
        {
            Assert.Null(KeyStore.Ai(null, LicensePath, FakeEnvironment(null), () => null));
        }

        [Fact]
        public void TheSourceNeverHoldsTheKey()
        {
            foreach ((string file, string env, string saved) in new[] { (FileKey, EnvKey, SavedKey), (null, EnvKey, SavedKey), (null, null, SavedKey) })
            {
                (string key, string source)? found = KeyStore.Ai(file, LicensePath, FakeEnvironment(env), () => saved);

                Assert.DoesNotContain(found.Value.key, found.Value.source, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void AnthropicApiKeyIsReadFromTheLicenseFileInAnyCase()
        {
            string json = "{ \"licenseKey\": \"bold\", \"isOfflineKey\": false, \"AnthropicApiKey\": \"" + FileKey + "\" }";

            Assert.Equal(FileKey, Program.ReadLicenseConfiguration(json).AnthropicApiKey);
            Assert.Null(Program.ReadLicenseConfiguration("{ \"licenseKey\": \"bold\" }").AnthropicApiKey);
        }

        [Fact]
        public void TheTrackedKeysTemplateHoldsNoKeys()
        {
            string tracked = File.ReadAllText(RepoPath.Combine("src", "BoldMigrate.Workers.Crystal", "env.template.json"));
            Program.LicenseConfiguration template = Program.ReadEnvConfiguration(tracked, out string logonsError);

            Assert.StartsWith("{", tracked.TrimStart(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, template.LicenseKey);
            Assert.Null(template.AnthropicApiKey);
            Assert.Null(template.DatabaseLogonsJson);
            Assert.Null(logonsError);
            Assert.False(template.IsOfflineKey);
            Assert.False(File.Exists(RepoPath.Combine("src", "BoldMigrate.Workers.Crystal", "BoldLicense.txt")) && IsTracked("src/BoldMigrate.Workers.Crystal/BoldLicense.txt"));
        }

        /// <summary>Whether git tracks the file (false where git is not available).</summary>
        private static bool IsTracked(string path)
        {
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo("git", "ls-files --error-unmatch \"" + path + "\"")
                {
                    WorkingDirectory = RepoPath.Combine(),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var git = System.Diagnostics.Process.Start(info))
                {
                    git.StandardOutput.ReadToEnd();
                    git.StandardError.ReadToEnd();
                    git.WaitForExit();
                    return git.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        [Fact]
        public void TheEnvFileIsJsonWithTheLicenseKeyAndTheOfflineFlag()
        {
            string text = "\uFEFF{\r\n  \"licenseKey\": \"bold-example\",\r\n  \"isOfflineKey\": true,\r\n  \"anthropicApiKey\": \"" + FileKey + "\",\r\n" +
                          "  \"databaseLogons\": [{\"server\":\"S\",\"database\":\"D\",\"user\":\"u\",\"password\":\"p#1\"}]\r\n}\r\n";

            Program.LicenseConfiguration keys = Program.ReadEnvConfiguration(text, out string logonsError);

            Assert.Equal("bold-example", keys.LicenseKey);
            Assert.True(keys.IsOfflineKey);
            Assert.Equal(FileKey, keys.AnthropicApiKey);
            Assert.Equal("[{\"server\":\"S\",\"database\":\"D\",\"user\":\"u\",\"password\":\"p#1\"}]", keys.DatabaseLogonsJson);
            Assert.Null(logonsError);

            Program.LicenseConfiguration minimal = Program.ReadEnvConfiguration("{ \"licenseKey\": \"k\", \"isOfflineKey\": false }", out _);
            Assert.Equal("k", minimal.LicenseKey);
            Assert.False(minimal.IsOfflineKey);
            Assert.Null(minimal.AnthropicApiKey);
            Assert.ThrowsAny<Exception>(() => Program.ReadEnvConfiguration("{ \"licenseKey\": \"k\", \"isOfflineKey\": }", out _));
        }

        /// <summary>A .env in the earlier NAME=value format is still read.</summary>
        [Fact]
        public void TheEnvFileGivesTheKeysByName()
        {
            string text = "# keys\r\n" +
                          "BOLD_LICENSE_KEY = \"bold-example\"\r\n" +
                          "export BOLD_LICENSE_OFFLINE=TRUE\r\n" +
                          "anthropic_api_key=" + FileKey + "  # the AI assistant\r\n" +
                          "DATABASE_LOGONS=[{\"server\":\"S\",\"database\":\"D\",\"user\":\"u\",\"password\":\"p#1\"}]\r\n" +
                          "not a line\r\n";

            Program.LicenseConfiguration keys = Program.ReadEnvConfiguration(text, out string logonsError);

            Assert.Equal("bold-example", keys.LicenseKey);
            Assert.True(keys.IsOfflineKey);
            Assert.Equal(FileKey, keys.AnthropicApiKey);
            Assert.Equal("[{\"server\":\"S\",\"database\":\"D\",\"user\":\"u\",\"password\":\"p#1\"}]", keys.DatabaseLogonsJson);
            Assert.Null(logonsError);
        }

        [Fact]
        public void LogonsThatAreNotAJsonArrayAreLeftOutWithoutShowingThem()
        {
            Program.LicenseConfiguration keys = Program.ReadEnvConfiguration("BOLD_LICENSE_KEY=k\nDATABASE_LOGONS={secret-password", out string logonsError);

            Assert.Null(keys.DatabaseLogonsJson);
            Assert.NotNull(logonsError);
            Assert.DoesNotContain("secret-password", logonsError, StringComparison.Ordinal);
        }

        [Fact]
        public void ASkippedKeyIsRememberedUntilTheKeyIsCleared()
        {
            string folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-keystore-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(folder, "keys.dat");
            try
            {
                Assert.Null(KeyStore.Read(file, "ai-skipped"));
                KeyStore.Write(file, "ai-skipped", "1");
                Assert.Equal("1", KeyStore.Read(file, "ai-skipped"));
                KeyStore.Write(file, "ai-skipped", null);
                Assert.Null(KeyStore.Read(file, "ai-skipped"));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }

        [Fact]
        public void TheSavedKeyIsEncryptedForTheUserAndCanBeRemoved()
        {
            string folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-keystore-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(folder, "keys.dat");
            try
            {
                KeyStore.Write(file, "ai", SavedKey);

                Assert.Equal(SavedKey, KeyStore.Read(file, "ai"));
                byte[] stored = File.ReadAllBytes(file);
                foreach (Encoding encoding in new[] { Encoding.UTF8, Encoding.Unicode })
                {
                    Assert.DoesNotContain(SavedKey, encoding.GetString(stored), StringComparison.Ordinal);
                }

                KeyStore.Write(file, "ai", null);
                Assert.Null(KeyStore.Read(file, "ai"));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void ADamagedStoreReadsAsNoKey()
        {
            string folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-keystore-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(folder, "keys.dat");
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllBytes(file, new List<byte> { 1, 2, 3, 4 }.ToArray());

                Assert.Null(KeyStore.Read(file, "ai"));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
