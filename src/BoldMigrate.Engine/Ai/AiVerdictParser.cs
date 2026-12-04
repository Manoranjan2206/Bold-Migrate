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

            verdict.LayoutSimilarity = OptionalNumber(root, "layoutSimilarity") is { } layout ? Math.Clamp(layout, 0, 100) : null;
            verdict.ContentSimilarity = OptionalNumber(root, "contentSimilarity") is { } content ? Math.Clamp(content, 0, 100) : null;

            var sourcePoints = OptionalNumber(root, "sourceDataPoints") is { } sp ? (int?)Math.Max(0, (int)Math.Round(sp)) : null;
            var matchedPoints = OptionalNumber(root, "matchedDataPoints") is { } mp ? (int?)Math.Max(0, (int)Math.Round(mp)) : null;
            // "Found 52 of 50" is a counting slip, not evidence of extra data; cap it.
            if (sourcePoints.HasValue && matchedPoints > sourcePoints) matchedPoints = sourcePoints;
            verdict.SourceDataPoints = sourcePoints;
            verdict.MatchedDataPoints = matchedPoints;

            List<AiMissingData>? missing = null;
            if (root.TryGetProperty("missingData", out var missingArray) && missingArray.ValueKind == JsonValueKind.Array)
            {
                missing = [];
                foreach (var item in missingArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    missing.Add(new AiMissingData
                    {
                        Kind = Pick(item, "kind", AiVerdictSchema.MissingKinds, "other"),
                        Region = Pick(item, "region", AiVerdictSchema.Regions, "unknown"),
                        Description = Text(item, "description"),
                        SourceText = Text(item, "sourceText")
                    });
                }
            }

            verdict.DataComplete = root.TryGetProperty("dataComplete", out _) ? Boolean(root, "dataComplete") : null;

            // The list is the specific claim. A model that names missing data has said the data is
            // incomplete, whatever its boolean says — and one that names none but counted fewer
            // matches than items has found a gap it could not name, which is still a gap.
            if (missing is { Count: > 0 }) verdict.DataComplete = false;
            else if (verdict.DataComplete == true && sourcePoints.HasValue && matchedPoints < sourcePoints) verdict.DataComplete = false;

            verdict.MissingDataJson = missing == null ? null : JsonSerializer.Serialize(missing);

            // A model that says "layout only" and then lists a missing element or a changed number
            // has contradicted itself. The differences are the specific claim, so they win.
            if (verdict.LayoutOnly && (differences.Any(IsContentDifference) || missing is { Count: > 0 }))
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

    /// <summary>The missing-data list, or null when the verdict never measured it.</summary>
    public static IReadOnlyList<AiMissingData>? ReadMissingData(string? missingDataJson)
    {
        if (missingDataJson == null) return null;
        if (string.IsNullOrWhiteSpace(missingDataJson)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<AiMissingData>>(missingDataJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static double? OptionalNumber(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDouble(out var number) ? number : null,
            JsonValueKind.String => double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
            _ => null
        };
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
