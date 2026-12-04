using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Enums;

/// <summary>
/// Identifies the origin system or intake mechanism for a migration run.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceKind
{
    SsrsRest = 0,
    SsrsSoap = 1,
    LocalRdlFolder = 2,
    CrystalFolder = 3,
    CrystalUpload = 4,
    PowerPointUpload = 5,
    WordUpload = 6
}
