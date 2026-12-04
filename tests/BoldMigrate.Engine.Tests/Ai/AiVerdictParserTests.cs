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
                         "description":"Table shifted down.","sourceText":"","migratedText":""}]}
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
}
