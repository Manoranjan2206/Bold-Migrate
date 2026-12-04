using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Models;

/// <summary>
/// One difference a vision model could point at between the two renders.
/// Serialized into <see cref="AiVisualVerdict.DifferencesJson"/> rather than given its own table:
/// it is never queried across reports, only read back with its parent.
/// </summary>
public class AiVisualDifference
{
    /// <summary>layout-shift, missing-element, extra-element, text-difference, formatting, data-difference or rendering-artifact.</summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "rendering-artifact";

    /// <summary>info, minor, major or critical.</summary>
    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "minor";

    /// <summary>header, page-header, body, page-footer, footer or unknown.</summary>
    [JsonPropertyName("region")]
    public string Region { get; set; } = "unknown";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("sourceText")]
    public string SourceText { get; set; } = string.Empty;

    [JsonPropertyName("migratedText")]
    public string MigratedText { get; set; } = string.Empty;
}

/// <summary>
/// One data item visible in the source render that the model could not find in the migrated one.
/// Serialized into <see cref="AiVisualVerdict.MissingDataJson"/>.
/// </summary>
public class AiMissingData
{
    /// <summary>row, column, value, total, label, chart, image, section, parameter or other.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "other";

    /// <summary>header, page-header, body, page-footer, footer or unknown.</summary>
    [JsonPropertyName("region")]
    public string Region { get; set; } = "unknown";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>The value or label exactly as the source shows it.</summary>
    [JsonPropertyName("sourceText")]
    public string SourceText { get; set; } = string.Empty;
}

/// <summary>
/// A vision model's judgement of whether a migrated report is the same report as its source.
///
/// This is a table of its own rather than columns on <see cref="ValidationResult"/>, because
/// ValidationResults is append-only history of validation passes, whereas a verdict is asked for
/// on demand and re-asked for: one current verdict per report, replaced when the operator re-runs
/// the review. A Crystal run can also want a verdict with no validation row at all.
/// </summary>
public class AiVisualVerdict
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("runId")]
    public Guid RunId { get; set; }

    [JsonPropertyName("catalogItemId")]
    public Guid CatalogItemId { get; set; }

    [JsonPropertyName("providerId")]
    public string ProviderId { get; set; } = string.Empty;

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    /// <summary>Match, MinorDifferences, MajorDifferences, Mismatch or Unusable.</summary>
    [JsonPropertyName("verdict")]
    public string Verdict { get; set; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    /// <summary>The model's own 0&#8211;100 judgement, which is not the deterministic ink score.</summary>
    [JsonPropertyName("similarityScore")]
    public double SimilarityScore { get; set; }

    /// <summary>
    /// The headline: true when every difference is position, pagination, margin or font
    /// rasterisation and nothing about the content differs. This is the answer a raw pixel diff
    /// cannot give, and the reason the feature exists.
    /// </summary>
    [JsonPropertyName("layoutOnly")]
    public bool LayoutOnly { get; set; }

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    /// <summary>accept, review or fix.</summary>
    [JsonPropertyName("recommendedAction")]
    public string RecommendedAction { get; set; } = "review";

    /// <summary>Serialized <see cref="AiVisualDifference"/> array.</summary>
    [JsonPropertyName("differencesJson")]
    public string DifferencesJson { get; set; } = "[]";

    // The similarity breakdown and data inventory. All nullable: a verdict recorded before these
    // existed, or one that failed, has not measured them, and absent must not read as zero.

    /// <summary>The model's 0&#8211;100 judgement of arrangement alone, ignoring what the text says.</summary>
    [JsonPropertyName("layoutSimilarity")]
    public double? LayoutSimilarity { get; set; }

    /// <summary>The model's 0&#8211;100 judgement of how much text, numbers and elements read identically.</summary>
    [JsonPropertyName("contentSimilarity")]
    public double? ContentSimilarity { get; set; }

    /// <summary>Data items the model inventoried in the area both renders show.</summary>
    [JsonPropertyName("sourceDataPoints")]
    public int? SourceDataPoints { get; set; }

    /// <summary>How many of <see cref="SourceDataPoints"/> read identically in the migrated render.</summary>
    [JsonPropertyName("matchedDataPoints")]
    public int? MatchedDataPoints { get; set; }

    /// <summary>True when nothing visible in the source is missing from the migrated render.</summary>
    [JsonPropertyName("dataComplete")]
    public bool? DataComplete { get; set; }

    /// <summary>Serialized <see cref="AiMissingData"/> array, or null when not measured.</summary>
    [JsonPropertyName("missingDataJson")]
    public string? MissingDataJson { get; set; }

    /// <summary>The ink-F1 score shown beside the opinion, so the operator sees both.</summary>
    [JsonPropertyName("deterministicScore")]
    public decimal? DeterministicScore { get; set; }

    [JsonPropertyName("deterministicDrift")]
    public int? DeterministicDrift { get; set; }

    [JsonPropertyName("inputTokens")]
    public int? InputTokens { get; set; }

    [JsonPropertyName("outputTokens")]
    public int? OutputTokens { get; set; }

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; set; }

    /// <summary>Ok or Failed. A failed attempt is stored so the operator sees why without re-running it.</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = "Ok";

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("createdUtc")]
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
