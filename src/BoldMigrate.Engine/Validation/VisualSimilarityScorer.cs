namespace BoldMigrate.Engine.Validation;

/// <summary>The deterministic, server-side visual score for one report's pair of render snapshots.</summary>
/// <param name="Similarity">Percentage, 0 to 100. The F1 of the two images' ink.</param>
/// <param name="Drift">The largest vertical offset alignment had to absorb, in pixels.</param>
/// <param name="SourceFound">Share of the source render's ink found in the Bold Reports render.</param>
/// <param name="DestinationFound">Share of the Bold Reports render's ink found in the source render.</param>
/// <param name="DiffPath">Absolute path of the written diff PNG, or null when none was written.</param>
public readonly record struct VisualSimilarityScore(
    decimal Similarity,
    int Drift,
    double SourceFound,
    double DestinationFound,
    string? DiffPath);

/// <summary>
/// Scores a report's two render snapshots against each other with <see cref="InkImageComparer"/> and writes the
/// red/blue/grey diff PNG beside them.
///
/// This replaces the browser-side RGB pixel diff, which had no alignment at all: a few pixels of vertical offset
/// between two different rendering engines read as a catastrophic failure there, while a genuinely wrong number
/// blended in. Comparing ink with a dilation radius absorbs anti-aliasing and font-rasterising differences, and
/// strip alignment absorbs the row-height rounding drift that makes a page creep downwards.
///
/// Scoring is advisory: it never decides a report's outcome, so every failure returns null rather than throwing.
/// </summary>
public static class VisualSimilarityScorer
{
    /// <summary>Lowest dilation radius; 0 would make the comparison a bare pixel diff again.</summary>
    private const int MinRadius = 1;

    /// <summary>Highest dilation radius. Beyond this, separate glyphs start matching each other.</summary>
    private const int MaxRadius = 10;

    /// <summary>
    /// Maps the operator-facing Validation.PixelTolerance setting (0 to 10) onto the comparer's dilation radius.
    /// 0 means "no tolerance" in the old pixel-diff sense, which here is the tightest useful radius rather than none.
    /// </summary>
    public static int RadiusForTolerance(int pixelTolerance) =>
        pixelTolerance <= 0 ? MinRadius : Math.Clamp(pixelTolerance, MinRadius, MaxRadius);

    /// <summary>
    /// Compares the two PNGs and writes <c>{reportId}-diff.png</c> next to them.
    /// </summary>
    /// <param name="sourcePngPath">The source render (SSRS, PBIRS or the Crystal preview).</param>
    /// <param name="destinationPngPath">The Bold Reports render.</param>
    /// <param name="diffPngPath">Where to write the diff PNG, or null to skip writing one.</param>
    /// <param name="pixelTolerance">Validation.PixelTolerance, 0 to 10.</param>
    /// <returns>The score, or null when either snapshot is missing or the comparison could not be made.</returns>
    public static VisualSimilarityScore? Score(
        string sourcePngPath,
        string destinationPngPath,
        string? diffPngPath,
        int pixelTolerance)
    {
        try
        {
            if (!File.Exists(sourcePngPath) || !File.Exists(destinationPngPath))
            {
                return null;
            }

            // The source is first, so the diff paints content the migrated report lost in red and content it
            // gained in blue — the way an operator reads the two sides.
            var comparison = InkImageComparer.Compare(
                sourcePngPath,
                destinationPngPath,
                diffPngPath,
                RadiusForTolerance(pixelTolerance),
                alignStrips: true);

            var similarity = Math.Clamp((decimal)comparison.Score * 100m, 0m, 100m);

            return new VisualSimilarityScore(
                Math.Round(similarity, 1),
                comparison.Drift,
                comparison.FirstFound,
                comparison.SecondFound,
                diffPngPath != null && File.Exists(diffPngPath) ? diffPngPath : null);
        }
        catch (Exception)
        {
            // Never let a scoring failure change a report's outcome: an unmeasured score stays null,
            // which the UI shows as "not measured" rather than as a bad result.
            return null;
        }
    }
}
