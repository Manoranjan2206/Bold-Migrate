using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Enums;

/// <summary>
/// Fidelity status recorded for a source construct during conversion.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MapStatus
{
    Unmapped = 0,
    Mapped = 1,
    Approximated = 2,
    NoEquivalent = 3,
    NotApplicable = 4
}
