namespace BoldMigrate.Workers.Office;

/// <summary>
/// Fidelity ledger status strings. These mirror <c>BoldMigrate.Core.Enums.MapStatus</c> exactly;
/// the host parses them back into that enum.
/// </summary>
internal static class OfficeMapStatus
{
    public const string Mapped = "Mapped";
    public const string Approximated = "Approximated";
    public const string NoEquivalent = "NoEquivalent";
    public const string Unmapped = "Unmapped";
    public const string NotApplicable = "NotApplicable";
}

/// <summary>
/// Error codes the Office converter workers can report. These mirror the OFC-* entries in
/// <c>BoldMigrate.Core.ErrorCatalogue</c> and must never be reused for another meaning.
/// </summary>
internal static class OfficeErrorCodes
{
    public const string UnreadableSource = "OFC-001";
    public const string NoOutput = "OFC-002";
    public const string WorkerFault = "OFC-003";
}
