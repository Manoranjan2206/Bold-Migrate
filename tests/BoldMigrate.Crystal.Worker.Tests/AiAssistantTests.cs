using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BoldReports.Convertor.CrystalReportToSSRS.Ai;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// The AI assistant's side of the console without Anthropic: a stand-in assistant (a .cmd that answers with a fixed
    /// response and notes only WHETHER it got the key) takes the place of RptToRdlAi.exe. The key must reach that process
    /// and appear in no file the console writes: request, response, report.html, summary.html, summary.csv.
    /// </summary>
    public sealed class AiAssistantTests : IDisposable
    {
        private const string Key = "sk-ant-example-ai-tests-0000000000000000000000";

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "rpt-to-rdl-ai-" + Guid.NewGuid().ToString("N"));

        public AiAssistantTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, true);

        /// <summary>The stand-in assistant: writes key-seen.txt (yes/no, never the key) and a fixed answer to its third argument.</summary>
        private Settings StandIn()
        {
            string script = Path.Combine(_folder, "assistant.cmd");
            File.WriteAllLines(script, new[]
            {
                "@echo off",
                "if defined ANTHROPIC_API_KEY (echo yes>\"%~dp0key-seen.txt\") else (echo no>\"%~dp0key-seen.txt\")",
                "echo {\"task\":\"%1\",\"ok\":true,\"model\":\"stand-in\",\"inputTokens\":11,\"outputTokens\":22,\"cacheReadTokens\":3," +
                "\"answer\":{\"summary\":\"Stand-in summary.\",\"reports\":[],\"risks\":[\"Stand-in risk.\"],\"recommendations\":[\"Stand-in step.\"]}}>%3",
            });
            Settings settings = Settings.Parse(Array.Empty<string>(), _folder + @"\", true);
            settings.AiAssistant = script;
            settings.AiKey = Key;
            return settings;
        }

        /// <summary>A measured report with AI attempts, fixes and notes, in output\reports\Sample.</summary>
        private JobResult Sample(string output)
        {
            var result = new JobResult { Name = "Sample", Source = @"C:\in\Sample.rpt", Folder = Path.Combine(output, "reports", "Sample"), Verdict = "NEEDS REVIEW" };
            result.RdlFiles.Add(Path.Combine(result.Folder, "4-rdl", "Sample.rdl"));
            result.Mapping.Add(new MappingRow { Report = "(main)", Rdl = "Sample.rdl", Properties = 10, Mapped = 9, NoEquivalent = 1, CodeOk = "yes", BoldCheck = "ok" });
            result.Expressions = new ExpressionReport();
            result.Design = new DesignComparison();
            result.Reasons.Add("1 property has no RDL equivalent");
            result.AiState = "on; 1 AI attempt(s), stopped: the assistant had nothing new to propose; kept: static conversion";
            result.AiUsage = "11 input tokens (3 read from the cache) and 22 output tokens so far (claude-opus-5-5)";
            result.AiNotes.Add("attempt 1: a note of the assistant");
            result.Attempts.Add(new AttemptRecord { Label = "static conversion", Folder = string.Empty, Rate = 0.9, Chosen = true });
            result.Attempts.Add(new AttemptRecord { Label = "AI attempt 1", Folder = "ai-1/", Rate = 0.8, Fixes = 1, Blocker = "preview differs" });
            result.AiFixes.Add(new AiFix { Kind = "formula", Id = "formula|(main)|F", Report = "(main)", Name = "F", Expression = "=1", Attempt = 1, Outcome = "used" });
            return result;
        }

        [Fact]
        public void TheKeyReachesTheAssistantsProcessButNotItsRequestOrResponse()
        {
            Settings settings = StandIn();

            AiAnswer answer = AiClient.Ask(settings, "assess", new Dictionary<string, object> { ["batch"] = "sample" }, _folder, "sample");

            Assert.True(answer.Ok, answer.Error);
            Assert.Equal(("stand-in", 11L, 22L, 3L), (answer.Model, answer.InputTokens, answer.OutputTokens, answer.CacheRead));
            Assert.Equal("yes", File.ReadAllText(Path.Combine(_folder, "key-seen.txt")).Trim());
            string request = File.ReadAllText(Path.Combine(_folder, "sample.request.json"));
            Assert.Contains("\"model\":\"claude-opus-5-5\"", request, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, request, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, File.ReadAllText(Path.Combine(_folder, "sample.response.json")), StringComparison.Ordinal);
        }

        [Fact]
        public void NoFileOfTheBatchHoldsTheKey()
        {
            Settings settings = StandIn();
            string output = Path.Combine(_folder, "out");
            string evidence = Path.Combine(output, WorkFolders.EvidenceFolderName);
            JobResult sample = Sample(evidence);
            Directory.CreateDirectory(sample.Folder);

            // keepEvidence: the working files (assessment request and answer, report.html, summary.csv) go to _evidence.
            Dictionary<string, object> assessment = Program.Assess(settings, new List<JobResult> { sample }, evidence, out string error);
            HtmlReport.WriteReport(sample, Path.Combine(sample.Folder, "report.html"));
            HtmlReport.WriteSummary(new[] { sample }, output, evidence, assessment);

            Assert.Null(error);
            Assert.Contains("Stand-in summary.", File.ReadAllText(Path.Combine(output, "summary.html")), StringComparison.Ordinal);
            Assert.Contains("AI attempt 1", File.ReadAllText(Path.Combine(sample.Folder, "report.html")), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(evidence, "summary.csv")));
            string[] written = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
            Assert.Equal(
                new[] { "ai-assessment.request.json", "ai-assessment.response.json", "report.html", "summary.csv", "summary.html" },
                written.Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            foreach (string file in written)
            {
                byte[] bytes = File.ReadAllBytes(file);
                Assert.DoesNotContain(Key, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
                Assert.DoesNotContain(Key, Encoding.Unicode.GetString(bytes), StringComparison.Ordinal);
            }
        }

        [Fact]
        public void AnAssistantThatCannotStartIsAnErrorAnswerNotAnException()
        {
            Settings settings = StandIn();
            settings.AiAssistant = Path.Combine(_folder, "missing", "RptToRdlAi.exe");

            AiAnswer answer = AiClient.Ask(settings, "assess", new Dictionary<string, object>(), _folder, "missing");

            Assert.False(answer.Ok);
            Assert.StartsWith("the assistant did not start", answer.Error, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, answer.Error, StringComparison.Ordinal);
        }

        [Fact]
        public void TheKeptAttemptHasFewerChecksFailedOutrightThenTheHigherRate()
        {
            JobResult Rated(int mapped, params string[] blockers)
            {
                var r = new JobResult { RdlFiles = { "x.rdl" }, Expressions = new ExpressionReport(), Design = new DesignComparison() };
                r.Mapping.Add(new MappingRow { Properties = 100, Mapped = mapped, Unmapped = 100 - mapped, CodeOk = "yes" });
                r.Blockers.AddRange(blockers);
                return r;
            }

            Assert.True(ReportJob.Compare(Rated(80), Rated(99, "preview differs")) > 0);
            Assert.True(ReportJob.Compare(Rated(99), Rated(98)) > 0);
            Assert.Equal(0, ReportJob.Compare(Rated(95), Rated(95)));
        }
    }
}
