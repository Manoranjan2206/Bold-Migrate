using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Enums;

/// <summary>
/// Capabilities supported by a given <see cref="Interfaces.ISourceCatalog"/> implementation.
/// </summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceCapabilities
{
    None = 0,
    CanListFolders = 1,
    CanReadParameters = 2,
    CanReadPolicies = 4,
    CanListSubscriptions = 8,
    CanRenderSource = 16,
    CanReportModifiedUtc = 32
}
