using System.Text.Json.Serialization;

namespace BoldMigrate.Core.Enums;

/// <summary>
/// Native file or definition format of a discovered catalog item.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceItemFormat
{
    Unknown = 0,
    Rdl = 1,
    Rpt = 2,
    Rds = 3,
    Rsds = 4,
    Rsd = 5,
    Resource = 6,
    Pptx = 7,
    Docx = 8
}
