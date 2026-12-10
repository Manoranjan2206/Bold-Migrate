using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.Data;
using BoldMigrate.Infrastructure.Staging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldMigrate.Engine.Tests.Ai;

public sealed class AiAutoFixLoopTests : IDisposable
{
    private readonly string _root;

    public AiAutoFixLoopTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "boldmigrate-autofix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Temp cleanup on Windows can be delayed by SQLite handle release.
        }
    }

    private sealed class SequenceHttpHandler(params string[] responseBodies) : HttpMessageHandler
    {
        private readonly Queue<string> _responses = new(responseBodies);
        public List<string> SentBodies { get; } = [];
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var sent = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            SentBodies.Add(sent);

            var payload = _responses.Count > 0
                ? _responses.Dequeue()
                : responseBodies.LastOrDefault() ?? AnthropicReply(new JsonObject
                {
                    ["summary"] = "Fallback edit.",
                    ["edits"] = new JsonArray(),
                    ["unresolved"] = new JsonArray()
                });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubVerificationGate(
        Func<int, byte[], IReadOnlyDictionary<string, string>?, RdlVerificationResult> onVerify,
        IReadOnlyList<RdlParameterPrompt>? missingParams = null) : IRdlVerificationGate
    {
        public int VerifyCalls { get; private set; }
        public List<byte[]> VerifiedCandidates { get; } = [];

        public IReadOnlyList<RdlParameterPrompt> InspectMissingParameters(
            byte[] rdlBytes,
            IReadOnlyDictionary<string, string>? suppliedParameters)
        {
            if (suppliedParameters != null && suppliedParameters.Count > 0)
            {
                return [];
            }
            return missingParams ?? RdlEditApplier.ExtractRequiredParameters(rdlBytes);
        }

        public Task<RdlVerificationResult> VerifyAsync(
            MigrationRun run,
            CatalogItem report,
            byte[] candidateRdl,
            IReadOnlyDictionary<string, string>? parameters,
            bool executeReport,
            CancellationToken ct)
        {
            VerifyCalls++;
            VerifiedCandidates.Add(candidateRdl);
            return Task.FromResult(onVerify(VerifyCalls, candidateRdl, parameters));
        }

        public Task<(bool Success, byte[]? PngBytes, string? Error)> RenderSampleLayoutPngAsync(
            MigrationRun run,
            CatalogItem report,
            byte[]? rdlOverride,
            CancellationToken ct) =>
            Task.FromResult<(bool, byte[]?, string?)>((false, null, "Not needed in unit test."));
    }

    private static string AnthropicReply(JsonObject planJson)
    {
        var envelope = new JsonObject
        {
            ["id"] = "msg_test",
            ["type"] = "message",
            ["role"] = "assistant",
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = "tool_1",
                    ["name"] = AiRestructurePrompt.ToolName,
                    ["input"] = planJson
                }
            },
            ["usage"] = new JsonObject
            {
                ["input_tokens"] = 120,
                ["output_tokens"] = 45
            }
        };
        return envelope.ToJsonString();
    }

    private static JsonObject LayoutPlan(string summary, string itemName, string widthValue) =>
        new()
        {
            ["summary"] = summary,
            ["edits"] = new JsonArray
            {
                new JsonObject
                {
                    ["operation"] = RdlEditApplier.SetLayout,
                    ["itemName"] = itemName,
                    ["childPath"] = "",
                    ["property"] = "Width",
                    ["value"] = widthValue,
                    ["xml"] = "",
                    ["finding"] = "Layout overlap / width",
                    ["reason"] = $"Resize {itemName} to {widthValue}."
                }
            },
            ["unresolved"] = new JsonArray()
        };

    private static AiRdlRestructurer ResolveRestructurer(
        ServiceProvider sp,
        SequenceHttpHandler handler,
        StubVerificationGate gate,
        string stagingRoot,
        string vaultRoot,
        MigrationSettings settings)
    {
        var scope = sp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = new FileSystemStagingStore(stagingRoot);
        var logger = new MigrationLogger(NullLogger.Instance, store);
        var creds = new InMemoryCredentialStore(vaultRoot);
        creds.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.Anthropic, ApiKey = "sk-ant-test-key" });
        var factory = new AiProviderFactory(new StubHttpClientFactory(handler), creds, settings);
        return new AiRdlRestructurer(factory, store, staging, settings, logger, gate);
    }

    [Fact]
    public async Task SelfHealingLoopRetriesVerificationErrorsAndSucceedsWithinThreeAttempts()
    {
        var handler = new SequenceHttpHandler(
            AnthropicReply(LayoutPlan("Attempt 1 resize.", "txtTotal", "1.5in")),
            AnthropicReply(LayoutPlan("Attempt 2 resize.", "txtTotal", "2.2in")),
            AnthropicReply(LayoutPlan("Attempt 3 resize.", "txtTotal", "3.0in")));

        var gate = new StubVerificationGate((call, _, _) => call < 3
            ? new RdlVerificationResult(false, false, false, null, [$"Attempt {call} verification error"], [], [])
            : new RdlVerificationResult(true, true, false, null, [], [], []));

        var dbPath = Path.Combine(_root, "retry.db");
        var stagingRoot = Path.Combine(_root, "staging-retry");
        var vaultRoot = Path.Combine(_root, "vault-retry");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultRoot);

        var settings = new MigrationSettings { StagingRootPath = stagingRoot, AiVisualProvider = AiModels.Anthropic, AiPrivacyStrictMasking = false };
        var sp = new ServiceCollection()
            .AddDbContext<MigrationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"))
            .AddScoped<IMigrationStore, MigrationStoreRepository>()
            .BuildServiceProvider();

        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MigrationDbContext>().Database.EnsureCreatedAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = new FileSystemStagingStore(stagingRoot);

        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "Retry", SourceKind = SourceKind.SsrsRest, Status = RunStatus.Analysed };
        await store.CreateRunAsync(run);
        var rdlPath = Path.Combine(staging.GetRunStagingPath(run.Id), "Sales.rdl");
        Directory.CreateDirectory(Path.GetDirectoryName(rdlPath)!);
        await File.WriteAllBytesAsync(rdlPath, Encoding.UTF8.GetBytes(RdlEditApplierTests.Rdl));
        var report = new CatalogItem { Id = Guid.NewGuid(), RunId = run.Id, ItemType = ItemType.Report, Name = "Sales", SourcePath = "/Sales", StagedFilePath = rdlPath };
        await store.AddCatalogItemsAsync([report]);
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = report.Id, Bucket = ReportBucket.NeedsReview, State = ReportState.Analysed, ConversionRate = 88 });

        var restructurer = ResolveRestructurer(sp, handler, gate, stagingRoot, vaultRoot, settings);
        var plan = await restructurer.RepairAsync(run, report, new AiRepairRequest { IncludeVisuals = false });

        Assert.Equal(AiRdlRestructurer.States.Ready, plan.Status);
        Assert.Equal(3, plan.AttemptsUsed);
        Assert.Equal(3, plan.Attempts.Count);
        Assert.False(plan.Attempts[0].VerificationPassed);
        Assert.False(plan.Attempts[1].VerificationPassed);
        Assert.True(plan.Attempts[2].VerificationPassed);
        Assert.True(plan.VerifiedDom);
        Assert.True(plan.VerifiedRender);
        Assert.False(plan.EscalationReady);

        // Feedback from Attempt 1 must be present in Attempt 2's prompt.
        Assert.Contains("Attempt 1 verification error", handler.SentBodies[1], StringComparison.Ordinal);
        sp.Dispose();
    }

    [Fact]
    public async Task ExhaustingThreeAttemptsGeneratesRedactedSupportEscalationWithZeroSecrets()
    {
        var handler = new SequenceHttpHandler(
            AnthropicReply(LayoutPlan("Try 1.", "txtTotal", "2in")),
            AnthropicReply(LayoutPlan("Try 2.", "txtTotal", "2.5in")),
            AnthropicReply(LayoutPlan("Try 3.", "txtTotal", "3in")));

        var gate = new StubVerificationGate((_, _, _) =>
            new RdlVerificationResult(false, false, false, null, ["ReportWriter failed: runtime expression error"], [], []));

        var rdlWithSecret = RdlEditApplierTests.Rdl.Replace(
            "<DataProvider>SQL</DataProvider>",
            "<DataProvider>SQL</DataProvider><ConnectString>Data Source=prod-sql.internal.local;Initial Catalog=SecretLedger;Password=SuperSecretPassword!99</ConnectString>",
            StringComparison.Ordinal);

        var dbPath = Path.Combine(_root, "esc.db");
        var stagingRoot = Path.Combine(_root, "staging-esc");
        var vaultRoot = Path.Combine(_root, "vault-esc");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultRoot);

        var settings = new MigrationSettings
        {
            StagingRootPath = stagingRoot,
            AiVisualProvider = AiModels.Anthropic,
            AiPrivacyStrictMasking = true,
            AiAutoFixMaxAttempts = 3
        };
        var sp = new ServiceCollection()
            .AddDbContext<MigrationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"))
            .AddScoped<IMigrationStore, MigrationStoreRepository>()
            .BuildServiceProvider();

        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MigrationDbContext>().Database.EnsureCreatedAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = new FileSystemStagingStore(stagingRoot);

        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "Esc", SourceKind = SourceKind.SsrsRest, Status = RunStatus.Analysed };
        await store.CreateRunAsync(run);
        var rdlPath = Path.Combine(staging.GetRunStagingPath(run.Id), "Sales.rdl");
        Directory.CreateDirectory(Path.GetDirectoryName(rdlPath)!);
        await File.WriteAllBytesAsync(rdlPath, Encoding.UTF8.GetBytes(rdlWithSecret));
        var report = new CatalogItem { Id = Guid.NewGuid(), RunId = run.Id, ItemType = ItemType.Report, Name = "Sales", SourcePath = "/Sales", StagedFilePath = rdlPath };
        await store.AddCatalogItemsAsync([report]);
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = report.Id, Bucket = ReportBucket.NeedsReview, State = ReportState.Analysed, BlockReasonCode = "CF-EXPR", ConversionRate = 70 });

        var restructurer = ResolveRestructurer(sp, handler, gate, stagingRoot, vaultRoot, settings);
        var plan = await restructurer.RepairAsync(run, report, new AiRepairRequest { IncludeVisuals = false });

        Assert.Equal(AiRdlRestructurer.States.Failed, plan.Status);
        Assert.Equal(3, plan.AttemptsUsed);
        Assert.True(plan.EscalationReady);

        var esc = await restructurer.GetEscalationAsync(run.Id, report.Id);
        Assert.NotNull(esc);
        Assert.Equal(3, esc!.Attempts.Count);
        Assert.DoesNotContain("SuperSecretPassword!99", esc.OriginalRdlRedacted, StringComparison.Ordinal);
        Assert.DoesNotContain("prod-sql.internal.local", esc.OriginalRdlRedacted, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecretPassword!99", esc.LastCandidateRdlRedacted ?? "", StringComparison.Ordinal);
        Assert.All(handler.SentBodies, s => Assert.DoesNotContain("SuperSecretPassword!99", s, StringComparison.Ordinal));
        sp.Dispose();
    }

    [Fact]
    public async Task QueryChangesHoldForExplicitAcceptWhileSafeLayoutFixAutoAppliesWhenEnabled()
    {
        var queryPlan = new JsonObject
        {
            ["summary"] = "Fix dataset SQL filter.",
            ["edits"] = new JsonArray
            {
                new JsonObject
                {
                    ["operation"] = RdlEditApplier.SetQuery,
                    ["itemName"] = "Sales",
                    ["childPath"] = "",
                    ["property"] = "",
                    ["value"] = "SELECT CustomerName, Amount FROM dbo.Orders WHERE Amount > 0",
                    ["xml"] = "",
                    ["finding"] = "SQL filter error",
                    ["reason"] = "Restrict negative rows."
                }
            },
            ["unresolved"] = new JsonArray()
        };

        var gate = new StubVerificationGate((_, _, _) => new RdlVerificationResult(true, true, false, null, [], [], []));

        var dbPath = Path.Combine(_root, "autoapply.db");
        var stagingRoot = Path.Combine(_root, "staging-auto");
        var vaultRoot = Path.Combine(_root, "vault-auto");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultRoot);

        var settings = new MigrationSettings
        {
            StagingRootPath = stagingRoot,
            AiVisualProvider = AiModels.Anthropic,
            AiPrivacyStrictMasking = false,
            AiAutoFixEnabled = true,
            AiAutoFixAutoApplySafeFixes = true
        };

        var sp = new ServiceCollection()
            .AddDbContext<MigrationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"))
            .AddScoped<IMigrationStore, MigrationStoreRepository>()
            .BuildServiceProvider();

        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MigrationDbContext>().Database.EnsureCreatedAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = new FileSystemStagingStore(stagingRoot);

        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "AutoApply", SourceKind = SourceKind.SsrsRest, Status = RunStatus.Analysed };
        await store.CreateRunAsync(run);

        var rdlQueryPath = Path.Combine(staging.GetRunStagingPath(run.Id), "QueryReport.rdl");
        var rdlLayoutPath = Path.Combine(staging.GetRunStagingPath(run.Id), "LayoutReport.rdl");
        Directory.CreateDirectory(Path.GetDirectoryName(rdlQueryPath)!);
        await File.WriteAllBytesAsync(rdlQueryPath, Encoding.UTF8.GetBytes(RdlEditApplierTests.Rdl));
        await File.WriteAllBytesAsync(rdlLayoutPath, Encoding.UTF8.GetBytes(RdlEditApplierTests.Rdl));

        var rQuery = new CatalogItem { Id = Guid.NewGuid(), RunId = run.Id, ItemType = ItemType.Report, Name = "QueryReport", SourcePath = "/QueryReport", StagedFilePath = rdlQueryPath };
        var rLayout = new CatalogItem { Id = Guid.NewGuid(), RunId = run.Id, ItemType = ItemType.Report, Name = "LayoutReport", SourcePath = "/LayoutReport", StagedFilePath = rdlLayoutPath };
        await store.AddCatalogItemsAsync([rQuery, rLayout]);
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = rQuery.Id, Bucket = ReportBucket.NeedsReview, State = ReportState.Analysed, ConversionRate = 80 });
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = rLayout.Id, Bucket = ReportBucket.NeedsReview, State = ReportState.Analysed, ConversionRate = 90 });

        // 1) Query changes MUST hold in Ready even when AutoApplySafeFixes is true.
        var handlerQuery = new SequenceHttpHandler(AnthropicReply(queryPlan));
        var restQuery = ResolveRestructurer(sp, handlerQuery, gate, stagingRoot, vaultRoot, settings);
        var planQuery = await restQuery.RepairAsync(run, rQuery, new AiRepairRequest { AllowQueryEdits = true, AutoApplySafeFixes = true, IncludeVisuals = false });

        Assert.Equal(AiRdlRestructurer.States.Ready, planQuery.Status);
        Assert.True(planQuery.ContainsQueryChanges);
        Assert.True(planQuery.RequiresExplicitApproval);
        Assert.False(planQuery.AutoApplied);
        Assert.DoesNotContain("WHERE Amount > 0", await File.ReadAllTextAsync(rdlQueryPath), StringComparison.Ordinal);

        // 2) Layout-only verified fix DOES auto-apply when AutoApplySafeFixes is true and retains .original.rdl for Revert.
        var handlerLayout = new SequenceHttpHandler(AnthropicReply(LayoutPlan("Widen total box.", "txtTotal", "3.2in")));
        var restLayout = ResolveRestructurer(sp, handlerLayout, gate, stagingRoot, vaultRoot, settings);
        var planLayout = await restLayout.RepairAsync(run, rLayout, new AiRepairRequest { AllowQueryEdits = false, AutoApplySafeFixes = true, IncludeVisuals = false });

        Assert.Equal(AiRdlRestructurer.States.Accepted, planLayout.Status);
        Assert.True(planLayout.AutoApplied);
        Assert.True(planLayout.HasOriginal);
        Assert.Contains("<Width>3.2in</Width>", await File.ReadAllTextAsync(rdlLayoutPath), StringComparison.Ordinal);
        sp.Dispose();
    }

    [Fact]
    public async Task MissingParametersPauseRepairBeforeContactingProvider()
    {
        var handler = new SequenceHttpHandler(AnthropicReply(LayoutPlan("Unused.", "txtTotal", "2in")));
        var missing = new List<RdlParameterPrompt>
        {
            new("TenantId", "Tenant ID", "String", false, false, false)
        };
        var gate = new StubVerificationGate((_, _, _) => new RdlVerificationResult(true, true, false, null, [], [], []), missing);

        var dbPath = Path.Combine(_root, "params.db");
        var stagingRoot = Path.Combine(_root, "staging-params");
        var vaultRoot = Path.Combine(_root, "vault-params");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vaultRoot);

        var settings = new MigrationSettings { StagingRootPath = stagingRoot, AiVisualProvider = AiModels.Anthropic };
        var sp = new ServiceCollection()
            .AddDbContext<MigrationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"))
            .AddScoped<IMigrationStore, MigrationStoreRepository>()
            .BuildServiceProvider();

        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MigrationDbContext>().Database.EnsureCreatedAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = new FileSystemStagingStore(stagingRoot);

        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "Params", SourceKind = SourceKind.SsrsRest, Status = RunStatus.Analysed };
        await store.CreateRunAsync(run);
        var rdlPath = Path.Combine(staging.GetRunStagingPath(run.Id), "Sales.rdl");
        Directory.CreateDirectory(Path.GetDirectoryName(rdlPath)!);
        await File.WriteAllBytesAsync(rdlPath, Encoding.UTF8.GetBytes(RdlEditApplierTests.Rdl));
        var report = new CatalogItem { Id = Guid.NewGuid(), RunId = run.Id, ItemType = ItemType.Report, Name = "Sales", SourcePath = "/Sales", StagedFilePath = rdlPath };
        await store.AddCatalogItemsAsync([report]);
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = report.Id, Bucket = ReportBucket.NeedsReview, State = ReportState.Analysed, ConversionRate = 85 });

        var restructurer = ResolveRestructurer(sp, handler, gate, stagingRoot, vaultRoot, settings);
        var plan = await restructurer.RepairAsync(run, report, new AiRepairRequest { AllowQueryEdits = true, IncludeVisuals = false });

        Assert.Equal(AiRdlRestructurer.States.NeedsParameters, plan.Status);
        Assert.Equal("TenantId", Assert.Single(plan.MissingParameters).Name);
        Assert.Equal(0, handler.Calls);
        sp.Dispose();
    }
}
