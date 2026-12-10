using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BoldMigrate.Core;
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

/// <summary>
/// The restructure flow end to end against a stubbed provider: a real SQLite store, a real staging
/// folder, the real Anthropic client talking to a handler. What is pinned is the operator's
/// contract — a candidate until accepted, the original kept, a failure that changes nothing, and
/// a connection string that never leaves the machine.
/// </summary>
public sealed class AiRdlRestructurerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BoldMigrate_AiRestructure_" + Guid.NewGuid().ToString("N"));

    public AiRdlRestructurerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class ProviderStub : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        public int Calls { get; private set; }
        public string? LastBody { get; private set; }

        public ProviderStub(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _body = body;
            _status = status;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class StubHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private const string Plan =
        """
        {"summary":"Formats the total as currency. The animation has no RDL equivalent.",
         "edits":[
           {"operation":"setStyle","itemName":"txtTotal","childPath":"","property":"Format","value":"C2","xml":"",
            "finding":"Currency format","reason":"Crystal showed the total as currency."},
           {"operation":"setValue","itemName":"Sales","childPath":"Query/CommandText","property":"","value":"SELECT 1","xml":"",
            "finding":"Currency format","reason":"An edit the applier must refuse."}],
         "unresolved":[{"finding":"Animation","reason":"RDL has no animation."}]}
        """;

    private static string AnthropicReply(string plan) =>
        new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "tool_use",
                ["name"] = AiRestructurePrompt.ToolName,
                ["input"] = JsonNode.Parse(plan)
            }),
            ["usage"] = new JsonObject { ["input_tokens"] = 4000, ["output_tokens"] = 300 }
        }.ToJsonString();

    private sealed record Harness(ServiceProvider Services, ProviderStub Provider) : IDisposable
    {
        public AiRdlRestructurer Restructurer(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<AiRdlRestructurer>();
        public void Dispose() => Services.Dispose();
    }

    private Harness Build(ProviderStub provider, bool withKey = true)
    {
        var stagingRoot = Path.Combine(_root, "staging");
        var vault = Path.Combine(_root, "vault_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(vault);

        var settings = new MigrationSettings { StagingRootPath = stagingRoot, AiVisualProvider = AiModels.Anthropic };
        var credentials = new InMemoryCredentialStore(vault);
        if (withKey)
        {
            credentials.SetAiProviderCredentials(new AiProviderCredentialSet { ProviderId = AiModels.Anthropic, ApiKey = "sk-ant-test-key" });
        }

        var dbPath = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".db");
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddDbContext<MigrationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
        services.AddScoped<IMigrationStore, MigrationStoreRepository>();
        services.AddSingleton<IStagingStore>(new FileSystemStagingStore(stagingRoot));
        services.AddSingleton<ICredentialStore>(credentials);
        services.AddSingleton<IHttpClientFactory>(new StubHttpFactory(provider));
        services.AddScoped(sp => new AiProviderFactory(
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ICredentialStore>(), settings));
        services.AddScoped(sp => new MigrationLogger(
            NullLogger<MigrationLogger>.Instance, sp.GetRequiredService<IMigrationStore>(), sp.GetRequiredService<IServiceScopeFactory>()));
        services.AddScoped<AiRdlRestructurer>();
        services.AddScoped<AiVisualValidator>();

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<MigrationDbContext>().Database.EnsureCreated();
        return new Harness(sp, provider);
    }

    private static async Task<(MigrationRun Run, CatalogItem Report)> SeedAsync(
        Harness h, SourceKind kind = SourceKind.CrystalFolder, double? rate = 82.5, MapStatus findingStatus = MapStatus.Approximated, string name = "Sales")
    {
        using var scope = h.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var staging = scope.ServiceProvider.GetRequiredService<IStagingStore>();

        var run = new MigrationRun { Id = Guid.NewGuid(), Name = "Restructure", SourceKind = kind, Status = RunStatus.Draft };
        await store.CreateRunAsync(run);

        var dir = Path.Combine(staging.GetRunStagingPath(run.Id), "reports");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".rdl");
        await File.WriteAllBytesAsync(path, RdlEditApplierTests.Bytes);

        var report = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = run.Id,
            Name = name,
            SourcePath = "/" + name + ".rpt",
            ItemType = ItemType.Report,
            StagedFilePath = path,
            DestinationItemId = "dest-" + name
        };
        await store.AddCatalogItemsAsync([report]);
        await store.AddReportRecordAsync(new ReportRecord { CatalogItemId = report.Id, ConversionRate = rate });
        await store.AddFidelityFindingsAsync(
        [
            new FidelityFinding { RunId = run.Id, CatalogItemId = report.Id, Construct = "Currency format", Status = findingStatus, Path = "txtTotal", Detail = "Kept as a plain number." },
            new FidelityFinding { RunId = run.Id, CatalogItemId = report.Id, Construct = "Title", Status = MapStatus.Mapped, Path = "txtTitle" }
        ]);
        return (run, report);
    }

    [Fact]
    public async Task ARestructureIsACandidateUntilAcceptedAndRevertRestoresTheConvertersRdl()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (run, report) = await SeedAsync(h);
        var original = await File.ReadAllBytesAsync(report.StagedFilePath!);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();

        var plan = await restructurer.RestructureAsync(run, report);

        Assert.Equal(AiRdlRestructurer.States.Ready, plan.Status);
        Assert.Equal(1, plan.Applied);
        Assert.Equal(1, plan.Skipped);
        Assert.Single(plan.Unresolved);
        Assert.Equal(1, h.Provider.Calls);

        // Nothing published has changed yet.
        Assert.Equal(original, await File.ReadAllBytesAsync(report.StagedFilePath!));
        var candidate = await File.ReadAllTextAsync(restructurer.CandidatePath(run.Id, report.Id));
        Assert.Contains("<Format>C2</Format>", candidate, StringComparison.Ordinal);
        Assert.Contains("SELECT CustomerName, Amount FROM Orders", candidate, StringComparison.Ordinal);
        Assert.Null((await store.GetReportRecordAsync(report.Id))!.LocalEditUtc);

        var accepted = await restructurer.AcceptAsync(run, report);
        Assert.True(accepted.Ok);
        Assert.Contains("<Format>C2</Format>", await File.ReadAllTextAsync(report.StagedFilePath!), StringComparison.Ordinal);

        var record = await store.GetReportRecordAsync(report.Id);
        Assert.NotNull(record!.LocalEditUtc);
        Assert.True(record.LocalEditPendingUpload);

        var stored = await restructurer.GetPlanAsync(run.Id, report.Id);
        Assert.Equal(AiRdlRestructurer.States.Accepted, stored!.Status);
        Assert.True(stored.HasOriginal);

        // An accepted report is neither re-sent in bulk nor re-edited on top of the AI's own edits.
        Assert.DoesNotContain(report.Id, await restructurer.SelectBelowFullAsync(run.Id));
        var again = await restructurer.RestructureAsync(run, report);
        Assert.Equal(AiRdlRestructurer.States.Failed, again.Status);
        Assert.Equal(1, h.Provider.Calls);

        var reverted = await restructurer.RevertAsync(run, report);
        Assert.True(reverted.Ok);
        Assert.Equal(original, await File.ReadAllBytesAsync(report.StagedFilePath!));
        Assert.Equal(AiRdlRestructurer.States.Reverted, (await restructurer.GetPlanAsync(run.Id, report.Id))!.Status);
    }

    [Fact]
    public async Task TheRequestCarriesTheFindingsAndTheRdlButNeverTheConnectionString()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (run, report) = await SeedAsync(h);

        using var scope = h.Services.CreateScope();
        await h.Restructurer(scope).RestructureAsync(run, report);

        var sent = h.Provider.LastBody!;
        Assert.DoesNotContain(RdlEditApplierTests.Secret, sent, StringComparison.Ordinal);
        Assert.Contains("Currency format", sent, StringComparison.Ordinal);
        Assert.Contains("txtTotal", sent, StringComparison.Ordinal);
        Assert.Contains(AiRestructurePrompt.ToolName, sent, StringComparison.Ordinal);
        // A mapped construct is not the model's business.
        Assert.DoesNotContain("[Mapped] Title", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProviderFailureChangesNothingAndSaysWhy()
    {
        using var h = Build(new ProviderStub("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", HttpStatusCode.ServiceUnavailable));
        var (run, report) = await SeedAsync(h);
        var original = await File.ReadAllBytesAsync(report.StagedFilePath!);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);
        var plan = await restructurer.RestructureAsync(run, report);

        Assert.Equal(AiRdlRestructurer.States.Failed, plan.Status);
        Assert.False(string.IsNullOrEmpty(plan.ErrorCode));
        Assert.False(File.Exists(restructurer.CandidatePath(run.Id, report.Id)));
        Assert.Equal(original, await File.ReadAllBytesAsync(report.StagedFilePath!));
        Assert.Equal(AiRdlRestructurer.States.Failed, (await restructurer.GetPlanAsync(run.Id, report.Id))!.Status);
        Assert.False((await restructurer.AcceptAsync(run, report)).Ok);
    }

    [Fact]
    public async Task AnSsrsRunWithIssuesIsRepairedWhileACleanSsrsReportSkipsProvider()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (issueRun, issueReport) = await SeedAsync(h, SourceKind.SsrsRest);
        var (cleanRun, cleanReport) = await SeedAsync(h, SourceKind.SsrsRest, rate: 100, findingStatus: MapStatus.Mapped);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);

        var repaired = await restructurer.RestructureAsync(issueRun, issueReport);
        Assert.Equal(AiRdlRestructurer.States.Ready, repaired.Status);
        Assert.Equal(1, h.Provider.Calls);

        var refusedClean = await restructurer.RestructureAsync(cleanRun, cleanReport);
        Assert.Equal(AiRdlRestructurer.States.NoChanges, refusedClean.Status);
        Assert.Equal(1, h.Provider.Calls);
    }

    [Fact]
    public async Task AReportThatMappedExactlyNeedsNoCall()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (run, report) = await SeedAsync(h, rate: 100, findingStatus: MapStatus.Mapped);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);

        Assert.DoesNotContain(report.Id, await restructurer.SelectBelowFullAsync(run.Id));
        var plan = await restructurer.RestructureAsync(run, report);

        Assert.Equal(AiRdlRestructurer.States.NoChanges, plan.Status);
        Assert.Equal(0, h.Provider.Calls);
    }

    [Fact]
    public async Task WithNoKeyTheBulkRestructureStopsAtTheFirstReportAndLeavesNothingBehind()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)), withKey: false);
        var (run, first) = await SeedAsync(h);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);
        var eligible = await restructurer.SelectBelowFullAsync(run.Id);
        Assert.Contains(first.Id, eligible);

        await restructurer.RestructureManyAsync(run.Id, eligible);

        Assert.Equal(0, h.Provider.Calls);
        Assert.Empty(await restructurer.GetPlansAsync(run.Id));
        Assert.False(AiRdlRestructurer.IsBulkRunning(run.Id));
    }

    [Fact]
    public async Task TheBulkRestructureWorksThroughEveryReportBelowFull()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (run, report) = await SeedAsync(h);

        using var scope = h.Services.CreateScope();
        var restructurer = h.Restructurer(scope);

        Assert.True(AiRdlRestructurer.TryBeginBulk(run.Id));
        Assert.False(AiRdlRestructurer.TryBeginBulk(run.Id));
        await restructurer.RestructureManyAsync(run.Id, [report.Id], begun: true);

        Assert.False(AiRdlRestructurer.IsBulkRunning(run.Id));
        var plans = await restructurer.GetPlansAsync(run.Id);
        Assert.Equal(AiRdlRestructurer.States.Ready, Assert.Single(plans).Status);
    }

    [Fact]
    public async Task LargeEmbeddedImagePayloadsDoNotBlockRestructure()
    {
        using var h = Build(new ProviderStub(AnthropicReply(Plan)));
        var (run, report) = await SeedAsync(h, SourceKind.CrystalUpload);

        // Make raw RDL > 256 KB solely due to base64 <ImageData>; outbound text strips it so restructure succeeds.
        var bigImage = new string('B', 300_000);
        var withImage = RdlEditApplierTests.Rdl.Replace(
            "<ReportSections>",
            $"<EmbeddedImages><EmbeddedImage Name=\"Logo\"><MIMEType>image/png</MIMEType><ImageData>{bigImage}</ImageData></EmbeddedImage></EmbeddedImages><ReportSections>",
            StringComparison.Ordinal);
        await File.WriteAllBytesAsync(report.StagedFilePath!, Encoding.UTF8.GetBytes(withImage));

        using var scope = h.Services.CreateScope();
        var plan = await h.Restructurer(scope).RestructureAsync(run, report);
        Assert.Equal(AiRdlRestructurer.States.Ready, plan.Status);
        Assert.DoesNotContain(bigImage[..128], h.Provider.LastBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VisualValidatorJudgesCrystalDesignAndPreviewPairsWhenImagesExist()
    {
        var verdictReply = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "tool_use",
                ["name"] = AiVerdictSchema.ToolName,
                ["input"] = JsonNode.Parse("""{"verdict":"MinorDifferences","confidence":0.9,"similarityScore":94,"layoutOnly":true,"summary":"Shifted slightly.","recommendedAction":"accept","differences":[]}""")
            }),
            ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["output_tokens"] = 120 }
        }.ToJsonString();

        using var h = Build(new ProviderStub(verdictReply));
        var (run, report) = await SeedAsync(h, SourceKind.CrystalUpload);

        using var scope = h.Services.CreateScope();
        var staging = scope.ServiceProvider.GetRequiredService<IStagingStore>();
        var store = scope.ServiceProvider.GetRequiredService<IMigrationStore>();
        var runDir = staging.GetRunStagingPath(run.Id);
        var workDir = Path.Combine(runDir, "work", report.Id.ToString("N"));
        Directory.CreateDirectory(workDir);

        byte[] CreatePng()
        {
            using var bmp = new SkiaSharp.SKBitmap(20, 20);
            bmp.Erase(SkiaSharp.SKColors.White);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
        var pngBytes = CreatePng();
        var crystalDesignRel = Path.Combine("work", report.Id.ToString("N"), "1-crystal-design.png");
        var boldDesignerRel = Path.Combine("work", report.Id.ToString("N"), "7-bold-designer.png");
        var crystalPreviewRel = Path.Combine("work", report.Id.ToString("N"), "2-crystal-preview.png");
        var boldPreviewRel = Path.Combine("work", report.Id.ToString("N"), "8-bold-preview.png");
        await File.WriteAllBytesAsync(Path.Combine(runDir, crystalDesignRel), pngBytes);
        await File.WriteAllBytesAsync(Path.Combine(runDir, boldDesignerRel), pngBytes);
        await File.WriteAllBytesAsync(Path.Combine(runDir, crystalPreviewRel), pngBytes);
        await File.WriteAllBytesAsync(Path.Combine(runDir, boldPreviewRel), pngBytes);

        await store.AddConversionArtifactsAsync(
        [
            new ConversionArtifact { Id = Guid.NewGuid(), RunId = run.Id, CatalogItemId = report.Id, Kind = "CrystalDesignPng", RelativePath = crystalDesignRel.Replace('\\', '/'), SizeBytes = pngBytes.Length },
            new ConversionArtifact { Id = Guid.NewGuid(), RunId = run.Id, CatalogItemId = report.Id, Kind = "BoldDesignerPng", RelativePath = boldDesignerRel.Replace('\\', '/'), SizeBytes = pngBytes.Length },
            new ConversionArtifact { Id = Guid.NewGuid(), RunId = run.Id, CatalogItemId = report.Id, Kind = "CrystalPreviewPng", RelativePath = crystalPreviewRel.Replace('\\', '/'), SizeBytes = pngBytes.Length },
            new ConversionArtifact { Id = Guid.NewGuid(), RunId = run.Id, CatalogItemId = report.Id, Kind = "BoldPreviewPng", RelativePath = boldPreviewRel.Replace('\\', '/'), SizeBytes = pngBytes.Length }
        ]);

        var validator = scope.ServiceProvider.GetRequiredService<AiVisualValidator>();

        var designOutcome = await validator.JudgeAsync(run, report, CancellationToken.None, "bold-designer");
        Assert.True(designOutcome.Available);
        Assert.NotNull(designOutcome.Verdict);
        Assert.Equal("MinorDifferences", designOutcome.Verdict!.Verdict);
        Assert.Contains("design structure from SAP Crystal Reports", h.Provider.LastBody!, StringComparison.Ordinal);

        var previewOutcome = await validator.JudgeAsync(run, report, CancellationToken.None, "crystal-preview");
        Assert.True(previewOutcome.Available);
        Assert.NotNull(previewOutcome.Verdict);
        Assert.Contains("SAP Crystal Reports rendered it", h.Provider.LastBody!, StringComparison.Ordinal);
    }
}

public class AiRestructurePromptTests
{
    [Fact]
    public void ThePlanSchemaSurvivesEveryProviderDialect()
    {
        var strict = AiVerdictSchema.ToOpenAiStrict(AiRestructurePrompt.Canonical());
        AssertStrict(strict);

        var gemini = AiVerdictSchema.ToGemini(AiRestructurePrompt.Canonical());
        Assert.Equal("OBJECT", gemini["type"]!.GetValue<string>());
        Assert.Equal("ARRAY", gemini["properties"]!["edits"]!["type"]!.GetValue<string>());

        static void AssertStrict(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array) AssertStrict(item);
                return;
            }
            if (node is not JsonObject obj) return;

            if (obj["type"]?.GetValue<string>() == "object")
            {
                Assert.False(obj["additionalProperties"]!.GetValue<bool>());
                var properties = obj["properties"]!.AsObject().Select(p => p.Key).OrderBy(x => x);
                var required = obj["required"]!.AsArray().Select(r => r!.GetValue<string>()).OrderBy(x => x);
                Assert.Equal(properties, required);
            }
            foreach (var child in obj) AssertStrict(child.Value);
        }
    }

    [Fact]
    public void ThePlanIsReadDefensively()
    {
        const string json =
            """
            {"summary":"Two edits.","edits":[
              {"operation":"SETSTYLE","itemName":" txtTotal ","childPath":"","property":"Format","value":"C2","xml":"","finding":"f","reason":"r"},
              {"operation":"teleport","itemName":"x"},
              "not an object"],
             "unresolved":[{"finding":"Animation","reason":"None in RDL."}]}
            """;

        Assert.True(AiRestructurePrompt.TryParsePlan(json, out var summary, out var edits, out var unresolved, out var error));
        Assert.Null(error);
        Assert.Equal("Two edits.", summary);
        Assert.Equal(2, edits.Count);
        Assert.Equal(RdlEditApplier.SetStyle, edits[0].Operation);
        Assert.Equal("txtTotal", edits[0].ItemName);
        // An invented operation is kept, so the operator sees what was proposed and why it was skipped.
        Assert.Equal("teleport", edits[1].Operation);
        Assert.Single(unresolved);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("[]")]
    public void AnUnreadablePlanIsReportedNotGuessedAt(string? json)
    {
        Assert.False(AiRestructurePrompt.TryParsePlan(json, out _, out _, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TheInstructionNamesTheRulesTheApplierEnforces()
    {
        var system = AiRestructurePrompt.System(SourceKind.CrystalFolder);

        Assert.Contains("SAP Crystal Reports", system, StringComparison.Ordinal);
        Assert.Contains("Never change a query, a data source or a connection string", system, StringComparison.Ordinal);
        foreach (var op in RdlEditApplier.Operations) Assert.Contains(op, system, StringComparison.Ordinal);
        Assert.NotEmpty(AiRestructurePrompt.OperatorSteps);
        Assert.Contains("PowerPoint", AiRestructurePrompt.System(SourceKind.PowerPointUpload), StringComparison.Ordinal);
    }
}
