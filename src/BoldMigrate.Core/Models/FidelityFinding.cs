using System.Text.Json.Serialization;
using BoldMigrate.Core.Enums;

namespace BoldMigrate.Core.Models;

/// <summary>
/// Records a single construct-level fidelity finding emitted while converting a non-RDL source report.
/// </summary>
public class FidelityFinding
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("runId")]
    public Guid RunId { get; set; }

    [JsonPropertyName("catalogItemId")]
    public Guid CatalogItemId { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("construct")]
    public string Construct { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public MapStatus Status { get; set; } = MapStatus.Unmapped;

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("articleUrl")]
    public string? ArticleUrl { get; set; }

    [JsonPropertyName("sourceExcerpt")]
    public string? SourceExcerpt { get; set; }
}
