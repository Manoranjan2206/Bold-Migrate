using System.Text.Json;
using BoldMigrate.Engine.Ai;
using Xunit;

namespace BoldMigrate.Engine.Tests.Ai;

/// <summary>
/// The parser is the last thing between a model's answer and what an operator reads, so it is
/// written to degrade rather than throw. These tests pin that: a malformed field produces a
/// slightly conservative verdict, never an exception that reads as "the provider is broken".
/// </summary>
public class AiVerdictParserTests
{
    private const string Good =
        """
        {"verdict":"MinorDifferences","confidence":0.82,"similarityScore":91,"layoutOnly":true,
         "summary":"The table sits 12 px lower.","recommendedAction":"accept",
         "differences":[{"category":"layout-shift","severity":"minor","region":"body",
                         "description":"Table shifted down.","sourceText":"","migratedText":""}],
         "layoutSimilarity":86,"contentSimilarity":100,"sourceDataPoints":24,"matchedDataPoints":24,
         "dataComplete":true,"missingData":[]}
        """;

    [Fact]
    public void AWellFormedVerdictIsReadStraightThrough()
    {
        Assert.True(AiVerdictParser.TryParse(Good, out var verdict, out var error));

        Assert.Null(error);
        Assert.Equal("MinorDifferences", verdict.Verdict);
        Assert.Equal("accept", verdict.RecommendedAction);
        Assert.True(verdict.LayoutOnly);
        Assert.Equal(0.82, verdict.Confidence, 3);
        Assert.Equal(91, verdict.SimilarityScore);

        var differences = AiVerdictParser.ReadDifferences(verdict.DifferencesJson);
        Assert.Single(differences);
        Assert.Equal("layout-shift", differences[0].Category);
    }

    [Fact]
    public void LayoutOnlyIsOverruledWhenTheModelAlsoListsAContentDifference()
    {
        // A model that claims "layout only" and then reports a missing chart has contradicted
        // itself. The specific claim is the one an operator can check, so it wins.
        const string contradictory =
            """
            {"verdict":"MinorDifferences","confidence":0.9,"similarityScore":80,"layoutOnly":true,
             "summary":"Mostly the same.","recommendedAction":"review",
             "differences":[{"category":"missing-element","severity":"major","region":"body",
                             "description":"The revenue chart is absent.","sourceText":"","migratedText":""}]}
            """;

        Assert.True(AiVerdictParser.TryParse(contradictory, out var verdict, out _));
        Assert.False(verdict.LayoutOnly);
    }

    [Fact]
    public void LayoutOnlySurvivesAListOfPurelyCosmeticDifferences()
    {
        const string cosmetic =
            """
            {"verdict":"Match","confidence":0.95,"similarityScore":97,"layoutOnly":true,
             "summary":"Same report.","recommendedAction":"accept",
             "differences":[{"category":"rendering-artifact","severity":"info","region":"body",
                             "description":"Slightly different anti-aliasing.","sourceText":"","migratedText":""}]}
            """;

        Assert.True(AiVerdictParser.TryParse(cosmetic, out var verdict, out _));
        Assert.True(verdict.LayoutOnly);
    }

    [Fact]
    public void AnInventedCategoryBecomesTheConservativeOneRatherThanThrowing()
    {
        const string invented =
            """
            {"verdict":"SlightlyOff","confidence":2,"similarityScore":-5,"layoutOnly":"yes",
             "summary":"","recommendedAction":"escalate",
             "differences":[{"category":"colour-shift","severity":"catastrophic","region":"middle",
                             "description":"Header is blue.","sourceText":"","migratedText":""}]}
            """;

        Assert.True(AiVerdictParser.TryParse(invented, out var verdict, out _));

        Assert.Equal("MinorDifferences", verdict.Verdict);     // unknown verdict → the mild default
        Assert.Equal("review", verdict.RecommendedAction);     // unknown action → ask a human
        Assert.Equal(1, verdict.Confidence);                   // clamped into 0..1
        Assert.Equal(0, verdict.SimilarityScore);              // clamped into 0..100
        // "yes" is not a boolean. Unreadable means "do not claim it is layout only", which sends
        // the operator to look rather than quietly waving the report through.
        Assert.False(verdict.LayoutOnly);

        var differences = AiVerdictParser.ReadDifferences(verdict.DifferencesJson);
        Assert.Equal("rendering-artifact", differences[0].Category);
        Assert.Equal("minor", differences[0].Severity);
        Assert.Equal("unknown", differences[0].Region);
    }

    [Fact]
    public void MissingFieldsFallBackInsteadOfFailing()
    {
        Assert.True(AiVerdictParser.TryParse("""{"summary":"Looks fine."}""", out var verdict, out _));

        Assert.Equal("MinorDifferences", verdict.Verdict);
        Assert.Equal("Looks fine.", verdict.Summary);
        Assert.Equal("[]", verdict.DifferencesJson);
        Assert.False(verdict.LayoutOnly);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    public void UnusableInputIsReportedRatherThanGuessedAt(string? json)
    {
        Assert.False(AiVerdictParser.TryParse(json, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ReadDifferencesNeverThrowsOnARuinedColumn()
    {
        Assert.Empty(AiVerdictParser.ReadDifferences("{ this is not an array"));
        Assert.Empty(AiVerdictParser.ReadDifferences(null));
    }

    [Fact]
    public void TheParsedShapeMatchesTheSchemaTheProvidersPin()
    {
        // If the schema ever grows a field the parser does not read, this catches it before an
        // operator sees a verdict with a silently missing column.
        var schema = AiVerdictSchema.Canonical();
        var properties = schema["properties"]!.AsObject().Select(p => p.Key).ToList();

        Assert.True(AiVerdictParser.TryParse(Good, out var verdict, out _));

        foreach (var name in properties)
        {
            var read = name switch
            {
                "verdict" => !string.IsNullOrEmpty(verdict.Verdict),
                "confidence" => verdict.Confidence > 0,
                "similarityScore" => verdict.SimilarityScore > 0,
                "layoutOnly" => true,
                "summary" => !string.IsNullOrEmpty(verdict.Summary),
                "recommendedAction" => !string.IsNullOrEmpty(verdict.RecommendedAction),
                "differences" => verdict.DifferencesJson != "[]",
                "layoutSimilarity" => verdict.LayoutSimilarity == 86,
                "contentSimilarity" => verdict.ContentSimilarity == 100,
                "sourceDataPoints" => verdict.SourceDataPoints == 24,
                "matchedDataPoints" => verdict.MatchedDataPoints == 24,
                "dataComplete" => verdict.DataComplete == true,
                "missingData" => verdict.MissingDataJson == "[]",
                _ => false
            };
            Assert.True(read, $"The schema declares '{name}' but the parser does not surface it.");
        }
    }

    [Fact]
    public void DifferencesSerializeWithTheNamesTheUiReads()
    {
        Assert.True(AiVerdictParser.TryParse(Good, out var verdict, out _));

        using var doc = JsonDocument.Parse(verdict.DifferencesJson);
        var first = doc.RootElement[0];

        foreach (var name in new[] { "category", "severity", "region", "description", "sourceText", "migratedText" })
        {
            Assert.True(first.TryGetProperty(name, out _), $"Missing '{name}' in the serialized difference.");
        }
    }

    [Fact]
    public void MissingDataIsReadAndForcesTheVerdictToSayTheDataIsIncomplete()
    {
        // The model said "complete" and then named a missing total. The named item is the claim an
        // operator can check, so it wins, and "layout only" cannot stand beside it.
        const string json =
            """
            {"verdict":"MinorDifferences","confidence":0.8,"similarityScore":84,"layoutOnly":true,
             "summary":"The grand total is gone.","recommendedAction":"review","differences":[],
             "layoutSimilarity":95,"contentSimilarity":88,"sourceDataPoints":40,"matchedDataPoints":39,
             "dataComplete":true,
             "missingData":[{"kind":"total","region":"footer","description":"Grand total row is absent.","sourceText":"$12,400.00"},
                            {"kind":"invented","region":"nowhere","description":"Odd.","sourceText":""}]}
            """;

        Assert.True(AiVerdictParser.TryParse(json, out var verdict, out _));

        Assert.False(verdict.DataComplete);
        Assert.False(verdict.LayoutOnly);

        var missing = AiVerdictParser.ReadMissingData(verdict.MissingDataJson)!;
        Assert.Equal(2, missing.Count);
        Assert.Equal("total", missing[0].Kind);
        Assert.Equal("footer", missing[0].Region);
        Assert.Equal("$12,400.00", missing[0].SourceText);
        // Values outside the schema's enums fall back rather than reach the UI as typed.
        Assert.Equal("other", missing[1].Kind);
        Assert.Equal("unknown", missing[1].Region);

        using var doc = JsonDocument.Parse(verdict.MissingDataJson!);
        foreach (var name in new[] { "kind", "region", "description", "sourceText" })
        {
            Assert.True(doc.RootElement[0].TryGetProperty(name, out _), $"Missing '{name}' in the serialized item.");
        }
    }

    [Fact]
    public void FewerMatchesThanItemsIsAGapEvenWhenNoItemIsNamed()
    {
        const string json =
            """
            {"verdict":"MinorDifferences","summary":"Close.","sourceDataPoints":30,"matchedDataPoints":27,
             "dataComplete":true,"missingData":[]}
            """;

        Assert.True(AiVerdictParser.TryParse(json, out var verdict, out _));
        Assert.False(verdict.DataComplete);
    }

    [Fact]
    public void ScoresAreClampedAndAnOvercountIsCappedAtTheSourceCount()
    {
        const string json =
            """
            {"verdict":"Match","summary":"Same.","layoutSimilarity":140,"contentSimilarity":-3,
             "sourceDataPoints":50,"matchedDataPoints":52,"dataComplete":true,"missingData":[]}
            """;

        Assert.True(AiVerdictParser.TryParse(json, out var verdict, out _));
        Assert.Equal(100, verdict.LayoutSimilarity);
        Assert.Equal(0, verdict.ContentSimilarity);
        Assert.Equal(50, verdict.MatchedDataPoints);
        Assert.True(verdict.DataComplete);
    }

    [Fact]
    public void AVerdictWithoutTheInventoryLeavesItAbsentRatherThanClaimingCompleteness()
    {
        // Evidence is measured or absent, never a default: an older verdict, or a model that skipped
        // the inventory, says nothing about missing data.
        Assert.True(AiVerdictParser.TryParse("""{"verdict":"Match","summary":"Same."}""", out var verdict, out _));

        Assert.Null(verdict.DataComplete);
        Assert.Null(verdict.MissingDataJson);
        Assert.Null(verdict.SourceDataPoints);
        Assert.Null(verdict.LayoutSimilarity);
        Assert.Null(AiVerdictParser.ReadMissingData(null));
    }

    [Fact]
    public void TheOperatorInstructionAndTheModelInstructionDescribeTheSameProcedure()
    {
        var system = AiVisualPrompt.System();

        Assert.NotEmpty(AiVisualPrompt.OperatorSteps);
        foreach (var field in new[] { "sourceDataPoints", "matchedDataPoints", "missingData", "dataComplete", "layoutSimilarity", "contentSimilarity" })
        {
            Assert.Contains(field, system, StringComparison.Ordinal);
        }
    }
}
