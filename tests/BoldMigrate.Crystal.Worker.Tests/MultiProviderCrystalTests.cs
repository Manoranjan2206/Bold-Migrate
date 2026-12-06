using System;
using System.Collections.Generic;
using System.IO;
using BoldReports.Convertor.CrystalReportToSSRS.Ai;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    public sealed class MultiProviderCrystalTests : IDisposable
    {
        private readonly string _tempDir;

        public MultiProviderCrystalTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "boldmigrate-multiprovider-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [Fact]
        public void ResolveAiCredentialsReadsOpenAiAndGeminiFromEnv()
        {
            var prevProvider = Environment.GetEnvironmentVariable("AI_PROVIDER");
            var prevKey = Environment.GetEnvironmentVariable("AI_API_KEY");
            try
            {
                Environment.SetEnvironmentVariable("AI_PROVIDER", "openai");
                Environment.SetEnvironmentVariable("AI_API_KEY", "sk-test-openai-value");

                var settings = new Settings { AiProvider = "openai", AiModel = "gpt-4o" };
                var res = KeyStore.ResolveAiCredentials(settings, null, null);
                Assert.NotNull(res);
                Assert.Equal("sk-test-openai-value", res.Value.key);
                Assert.Contains("openai", res.Value.source, StringComparison.OrdinalIgnoreCase);

                Environment.SetEnvironmentVariable("AI_PROVIDER", "gemini");
                Environment.SetEnvironmentVariable("AI_API_KEY", "AIzaTestGeminiKeyValue123456");
                var gem = KeyStore.ResolveAiCredentials(new Settings { AiProvider = "gemini" }, null, null);
                Assert.NotNull(gem);
                Assert.Equal("AIzaTestGeminiKeyValue123456", gem.Value.key);
            }
            finally
            {
                Environment.SetEnvironmentVariable("AI_PROVIDER", prevProvider);
                Environment.SetEnvironmentVariable("AI_API_KEY", prevKey);
            }
        }

        [Fact]
        public void CrystalSecretRedactorScrubsAllProviderKeys()
        {
            var sample = "AI_API_KEY=sk-proj-secret1234567890abcdef OPENAI_API_KEY=sk-1234567890abcdefghij key2=AIzaSyTest1234567890abcdefghij token=sk-ant-api03-secret123456";
            var redacted = CrystalSecretRedactor.RedactSecrets(sample);

            Assert.DoesNotContain("sk-proj-secret", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-1234567890", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("AIzaSyTest", redacted, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-ant-api03", redacted, StringComparison.Ordinal);
        }

        [Fact]
        public void AiClientPassesProviderEnvVariablesWithoutWritingKeyToRequestJson()
        {
            var scriptPath = Path.Combine(_tempDir, "mock-ai.cmd");
            File.WriteAllText(scriptPath,
                "@echo off\r\n" +
                "if not \"%AI_PROVIDER%\"==\"openai\" exit /b 11\r\n" +
                "if not \"%AI_API_KEY%\"==\"sk-openai-mock-secret\" exit /b 12\r\n" +
                "if not \"%AI_MODEL%\"==\"gpt-4o\" exit /b 13\r\n" +
                "echo {\"ok\":true,\"model\":\"gpt-4o\",\"inputTokens\":10,\"outputTokens\":5,\"answer\":{\"results\":[],\"properties\":[],\"fixes\":[],\"edits\":[],\"notes\":\"\"}} > \"%~3\"\r\n");

            var settings = new Settings
            {
                AiAssistant = scriptPath,
                AiProvider = "openai",
                AiModel = "gpt-4o",
                AiKey = "sk-openai-mock-secret",
                AiSeconds = 60
            };

            var req = new Dictionary<string, object> { ["report"] = "TestRpt" };
            var answer = AiClient.Ask(settings, "fix", req, _tempDir, "test");

            Assert.True(answer.Ok, answer.Error);
            Assert.Equal("gpt-4o", answer.Model);

            var requestJson = File.ReadAllText(Path.Combine(_tempDir, "test.request.json"));
            Assert.DoesNotContain("sk-openai-mock-secret", requestJson, StringComparison.Ordinal);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }
    }
}
