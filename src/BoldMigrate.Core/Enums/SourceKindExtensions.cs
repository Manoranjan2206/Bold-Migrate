namespace BoldMigrate.Core.Enums;

/// <summary>
/// Classification helpers for <see cref="SourceKind"/>. Keeps every "is there a live SSRS server
/// behind this run?" decision in one place instead of repeating source-kind lists across layers.
/// </summary>
public static class SourceKindExtensions
{
    /// <summary>True for SAP Crystal Reports (.rpt) intakes, folder or upload.</summary>
    public static bool IsCrystal(this SourceKind kind) =>
        kind is SourceKind.CrystalFolder or SourceKind.CrystalUpload;

    /// <summary>True for Microsoft Office document intakes (Word and PowerPoint uploads).</summary>
    public static bool IsOffice(this SourceKind kind) =>
        kind is SourceKind.WordUpload or SourceKind.PowerPointUpload;

    /// <summary>
    /// True when report definitions are produced by a Bold Migrate converter rather than read from
    /// a report server. Such runs have no source server to render against, and no SSRS URLs to shim.
    /// </summary>
    public static bool IsConverted(this SourceKind kind) => kind.IsCrystal() || kind.IsOffice();
}
