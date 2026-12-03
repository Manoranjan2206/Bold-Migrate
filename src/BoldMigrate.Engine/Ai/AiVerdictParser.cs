using System.Text.Json;
using BoldMigrate.Core.Models;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Turns a schema-pinned JSON verdict into an <see cref="AiVisualVerdict"/>.
///
/// Every provider here is pinned to the schema, so in the normal case this is a straight read.
/// It is written defensively anyway: a model that invents an enum value, omits a field or returns
/// a number as a string should produce a slightly wrong verdict, not an exception that reads to
/// the operator as "the provider is broken". Unknown values normalise to the most conservative
/// reading rather than the most alarming one &#8212; <c>rendering-artifact</c> at <c>minor</c> &#8212;
/// because an invented category is a parsing problem, not evidence about the report.
/// </summary>
public static class AiVerdictParser
{
    public static bool TryParse(string? json, out AiVisualVerdict verdict, out string? error)
    {
        verdict = new AiVisualVerdict();
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The provider returned an empty verdict.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The verdict was not a JSON object.";
                return false;
            }

            verdict.Verdict = Pick(root, "verdict", AiVerdictSchema.Verdicts, "MinorDifferences");
            verdict.RecommendedAction = Pick(root, "recommendedAction", AiVerdictSchema.Actions, "review");
            verdict.Confidence = Math.Clamp(Number(root, "confidence", 0.5), 0, 1);
            verdict.SimilarityScore = Math.Clamp(Number(root, "similarityScore", 0), 0, 100);
            verdict.LayoutOnly = Boolean(root, "layoutOnly");
            verdict.Summary = Text(root, "summary");

            var differences = new List<AiVisualDifference>();
            if (root.TryGetProperty("differences", out var diffs) && diffs.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in diffs.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    differences.Add(new AiVisualDifference
                    {
                        Category = Pick(item, "category", AiVerdictSchema.Categories, "rendering-artifact"),
                        Severity = Pick(item, "severity", AiVerdictSchema.Severities, "minor"),
                        Region = Pick(item, "region", AiVerdictSchema.Regions, "unknown"),
                        Description = Text(item, "description"),
                        SourceText = Text(item, "sourceText"),
                        MigratedText = Text(item, "migratedText")
                    });
                }
            }

            // A model that says "layout only" and then lists a missing element or a changed number
            // has contradicted itself. The differences are the specific claim, so they win.
            if (verdict.LayoutOnly && differences.Any(IsContentDifference))
            {
                verdict.LayoutOnly = false;
            }

            verdict.DifferencesJson = JsonSerializer.Serialize(differences);
            return true;
        }
        catch (JsonException ex)
        {
            error = "The verdict was not valid JSON: " + ex.Message;
            return false;
        }
    }

    public static IReadOnlyList<AiVisualDifference> ReadDifferences(string? differencesJson)
    {
        if (string.IsNullOrWhiteSpace(differencesJson)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<AiVisualDifference>>(differencesJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool IsContentDifference(AiVisualDifference d) =>
        d.Category is "missing-element" or "extra-element" or "text-difference" or "data-difference";

    private static string Pick(JsonElement parent, string name, IReadOnlyList<string> allowed, string fallback)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return fallback;

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text)) return fallback;

        return allowed.FirstOrDefault(a => string.Equals(a, text.Trim(), StringComparison.OrdinalIgnoreCase)) ?? fallback;
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool Boolean(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false
        };
    }

    private static double Number(JsonElement parent, string name, double fallback)
    {
        if (!parent.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDouble(out var number) ? number : fallback,
            JsonValueKind.String => double.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
            _ => fallback
        };
    }
}
