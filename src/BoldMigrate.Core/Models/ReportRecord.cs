using System.Text.Json.Serialization;
using BoldMigrate.Core.Enums;

namespace BoldMigrate.Core.Models;

/// <summary>
/// Extends a CatalogItem of type Report with migration analysis, classification, and execution state.
/// </summary>
public class ReportRecord
{
    [JsonPropertyName("catalogItemId")]
    public Guid CatalogItemId { get; set; }

    [JsonPropertyName("bucket")]
    public ReportBucket Bucket { get; set; } = ReportBucket.Clean;

    [JsonPropertyName("blockReasonCode")]
    public string? BlockReasonCode { get; set; }

    [JsonPropertyName("state")]
    public ReportState State { get; set; } = ReportState.Discovered;

    [JsonPropertyName("rdlSchemaVersion")]
    public string? RdlSchemaVersion { get; set; }

    /// <summary>
    /// JSON array of source data source references found and destination rebound identifiers.
    /// </summary>
    [JsonPropertyName("dataSourceRefs")]
    public string? DataSourceRefs { get; set; }

    /// <summary>
    /// JSON array of source shared dataset references and destination mapping decisions.
    /// </summary>
    [JsonPropertyName("dataSetRefs")]
    public string? DataSetRefs { get; set; }

    [JsonPropertyName("parameterCount")]
    public int ParameterCount { get; set; }

    /// <summary>
    /// Comma-separated list of informational feature tags detected during static analysis (e.g. Subreport, Chart, Gauge).
    /// </summary>
    [JsonPropertyName("featureTags")]
    public string? FeatureTags { get; set; }

    [JsonPropertyName("uploadAttempts")]
    public int UploadAttempts { get; set; }

    [JsonPropertyName("idempotencyKey")]
    public string? IdempotencyKey { get; set; }

    [JsonPropertyName("excludedReason")]
    public string? ExcludedReason { get; set; }

    /// <summary>
    /// When the staged definition was last saved from the local Report Designer (Step 4).
    /// A locally edited report is never re-staged from the source server.
    /// </summary>
    [JsonPropertyName("localEditUtc")]
    public DateTime? LocalEditUtc { get; set; }

    /// <summary>
    /// True when a local edit has not yet been sent to Bold Reports Server.
    /// </summary>
    [JsonPropertyName("localEditPendingUpload")]
    public bool LocalEditPendingUpload { get; set; }

    [JsonPropertyName("conversionOutcome")]
    public string? ConversionOutcome { get; set; }

    [JsonPropertyName("conversionVerdict")]
    public string? ConversionVerdict { get; set; }

    [JsonPropertyName("conversionRate")]
    public double? ConversionRate { get; set; }

    [JsonPropertyName("mappingRate")]
    public double? MappingRate { get; set; }

    [JsonPropertyName("expressionRate")]
    public double? ExpressionRate { get; set; }

    [JsonPropertyName("designRate")]
    public double? DesignRate { get; set; }

    [JsonPropertyName("previewRate")]
    public double? PreviewRate { get; set; }

    [JsonPropertyName("conversionSummary")]
    public string? ConversionSummary { get; set; }

    /// <summary>
    /// Wall-clock milliseconds the Crystal worker spent converting this report. The worker has always
    /// measured this; it used to be discarded on the way in, which left no way to tell a slow estate
    /// from a slow report, or to show that a speed change actually helped.
    /// </summary>
    [JsonPropertyName("conversionDurationMs")]
    public long? ConversionDurationMs { get; set; }

    [JsonPropertyName("fidelityMapped")]
    public int FidelityMapped { get; set; }

    [JsonPropertyName("fidelityApproximated")]
    public int FidelityApproximated { get; set; }

    [JsonPropertyName("fidelityNoEquivalent")]
    public int FidelityNoEquivalent { get; set; }

    [JsonPropertyName("fidelityUnmapped")]
    public int FidelityUnmapped { get; set; }

    [JsonPropertyName("fidelityNotApplicable")]
    public int FidelityNotApplicable { get; set; }

    [JsonIgnore]
    public CatalogItem? CatalogItem { get; set; }
}
