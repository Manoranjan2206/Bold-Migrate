using System.Globalization;
using System.Text;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// The system prompt and context block for a visual review.
///
/// The system prompt names the misleading-pixel-diff problem outright, because that is the whole
/// reason the feature exists: the Bold Reports image is a snapshot of a scrolling web viewer, not
/// a paginated page, so a uniform offset, a different page break or different font rasterisation
/// is routine and is not a regression. A model that is not told this will dutifully report every
/// one of them, and the verdict becomes as useless as the diff it replaces.
/// </summary>
public static class AiVisualPrompt
{
    /// <summary>Known findings beyond this are a wall of text the model stops reading.</summary>
    private const int MaxFindings = 15;

    public static string System() =>
        """
        You compare two rendered images of the same business report: one from the system it is
        migrating off, one from Bold Reports after migration. Your job is to answer one question
        for an operator: is this the same report, or did migration change it?

        The two images come from different rendering engines, and the Bold Reports image is a
        screenshot of a scrolling web viewer rather than a paginated page. The following are
        EXPECTED and are NOT regressions. Classify them as layout-shift or rendering-artifact at
        info or minor severity, and never let them drive the verdict:
        - The whole content shifted up, down, left or right, or sits at different margins.
        - Different page breaks, different page size, or one image showing more or less of the
          report than the other because it scrolls.
        - Slightly different font rasterisation, anti-aliasing, letter spacing or line height.
        - Different surrounding chrome, scrollbars, toolbars or background.
        - Slightly different column widths or row heights where the same content still reads.

        These DO matter. Report them specifically:
        - An element present on one side and absent on the other: a chart, image, table, column,
          logo, header or footer.
        - Text or numbers that READ differently, including totals that disagree.
        - Formatting that changes meaning: lost currency symbols, wrong decimal places, dates in a
          different format, lost conditional colouring.
        - Broken images, placeholder boxes, "#Error", "#N/A" or an error banner.
        - Content that is cut off, overlapping or unreadable in one image but not the other.

        How to compare. Follow these steps in order:
        1. Work out which part of the report BOTH images show. Compare only inside that shared
           area. Content that one image shows and the other does not, because it was cut off or
           the viewer scrolled, is NOT missing data; say so in the summary instead.
        2. Inventory the source inside that area: every column header, row label, data value,
           total and subtotal, chart, image, title and parameter caption. That count is
           sourceDataPoints. Count a repeated label once per place it appears.
        3. Find each one in the Bold Reports image. It matches only if it reads identically: the
           same digits, sign, decimal places, currency symbol and date format. That count is
           matchedDataPoints.
        4. Every item you could not find at all goes in missingData, with its text exactly as the
           source shows it. An item that IS present but reads differently is not missing: list it
           in differences as a text-difference or data-difference.
        5. Score layoutSimilarity on arrangement alone and contentSimilarity on what reads the
           same, then give the overall similarityScore, weighing content above layout. A report
           with every number right in a shifted layout is far more similar than one in a perfect
           layout with a wrong total.
        6. Set dataComplete true only when missingData is empty and matchedDataPoints equals
           sourceDataPoints.

        Rules you must follow:
        - Never report a difference you cannot point at in the images. If you are unsure, do not
          list it. A short, correct list is worth far more than a long, speculative one.
        - Do not re-report a difference that the known findings below already describe as an
          intentional, documented approximation.
        - Set layoutOnly true only when EVERY difference you found is position, pagination,
          margins or rasterisation, and nothing about the content differs.
        - If either image is blank, cropped to nothing, or shows an error instead of a report, use
          the verdict Unusable and say which image. Do not invent differences to fill the answer.
        - Judge only what the images show. The numbers you are given are context, not the answer.
        """;

    /// <summary>
    /// The built-in comparison procedure in the operator's words, shown in the compare view so
    /// the numbers can be read knowing how they were produced. Mirrors the numbered steps in
    /// <see cref="System"/>; a test keeps the two in step.
    /// </summary>
    public static readonly IReadOnlyList<string> OperatorSteps =
    [
        "Find the part of the report both images show, and compare only there — content cut off or scrolled out of one image is not counted as missing.",
        "Inventory every column header, row label, value, total, chart, image, title and parameter caption in the source.",
        "Look for each one in the Bold Reports render. It matches only if it reads identically: digits, sign, decimals, currency and date format.",
        "List anything not found at all as missing data. Something present but reading differently is a difference, not missing.",
        "Score layout and content separately, then overall, weighing content above layout.",
        "Call the data complete only when nothing is missing and every inventoried item matched."
    ];

    public static string SourceLabel(SourceKind kind, bool isDesignPair = false) =>
        isDesignPair
            ? (kind is SourceKind.CrystalFolder or SourceKind.CrystalUpload
                ? "Image 1 of 3 — the SOURCE report design structure from SAP Crystal Reports."
                : "Image 1 of 3 — the SOURCE report design layout.")
            : (kind is SourceKind.CrystalFolder or SourceKind.CrystalUpload
                ? "Image 1 of 3 — the SOURCE report as SAP Crystal Reports rendered it."
                : "Image 1 of 3 — the SOURCE report as SQL Server Reporting Services rendered it.");

    public const string MigratedLabel =
        "Image 2 of 3 — the MIGRATED report as Bold Reports rendered it.";

    public static string MigratedLabelFor(bool isDesignPair) =>
        isDesignPair
            ? "Image 2 of 3 — the MIGRATED report design structure in Bold Reports."
            : MigratedLabel;

    public const string DiffLabel =
        "Image 3 of 3 — a deterministic ink diff of the two above, after alignment. "
        + "Red is ink only in the source, blue is ink only in Bold Reports, grey is ink in both. "
        + "Use it to find where to look; it cannot tell you whether a difference matters.";

    /// <summary>
    /// The context block sent after the images: what the report is, what the deterministic pass
    /// measured, and which differences are already known and intentional.
    /// </summary>
    public static string Context(
        CatalogItem report,
        SourceKind sourceKind,
        ValidationResult? validation,
        VisualFacts facts,
        IReadOnlyList<FidelityFinding> knownFindings,
        bool diffAttached,
        bool isDesignPair = false)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        if (isDesignPair)
        {
            sb.AppendLine("Comparison pair: structural / design view (Crystal design vs Bold Reports designer).");
        }

        sb.AppendLine("Report: " + report.Name);
        if (!string.IsNullOrWhiteSpace(report.SourcePath)) sb.AppendLine("Path: " + report.SourcePath);
        sb.AppendLine("Source system: " + (sourceKind is SourceKind.CrystalFolder or SourceKind.CrystalUpload
            ? "SAP Crystal Reports"
            : "SQL Server Reporting Services / Power BI Report Server"));

        if (!diffAttached)
        {
            sb.AppendLine("No ink diff image is attached for this report; judge from the two renders alone.");
        }

        sb.AppendLine();
        sb.AppendLine("Deterministic measurements (context only — they do not decide the verdict):");

        if (facts.Similarity.HasValue)
        {
            sb.AppendLine(inv, $"- Ink match after alignment: {facts.Similarity.Value.ToString("0.0", inv)}%");
            sb.AppendLine(inv, $"- Source ink found in the Bold Reports render: {(facts.SourceFound * 100).ToString("0.0", inv)}%");
            sb.AppendLine(inv, $"- Bold Reports ink found in the source render: {(facts.DestinationFound * 100).ToString("0.0", inv)}%");
            sb.AppendLine(inv, $"- Vertical drift alignment absorbed: {facts.Drift} px");
        }
        else
        {
            sb.AppendLine("- Not measured for this report.");
        }

        if (facts.SourceSize is { Width: > 0 }) sb.AppendLine(inv, $"- Source image: {facts.SourceSize.Value.Width}x{facts.SourceSize.Value.Height} px");
        if (facts.MigratedSize is { Width: > 0 }) sb.AppendLine(inv, $"- Bold Reports image: {facts.MigratedSize.Value.Width}x{facts.MigratedSize.Value.Height} px");

        if (validation != null)
        {
            sb.AppendLine();
            sb.AppendLine("Validation pass:");
            sb.AppendLine("- Render status: " + (validation.RenderStatus ?? "unknown"));
            if (validation.SourcePageCount.HasValue || validation.DestinationPageCount.HasValue)
            {
                sb.AppendLine(inv,
                    $"- Page counts: source {validation.SourcePageCount?.ToString(inv) ?? "?"}, Bold Reports {validation.DestinationPageCount?.ToString(inv) ?? "?"}");
            }
            if (!string.IsNullOrWhiteSpace(validation.ErrorMessage))
            {
                sb.AppendLine("- Reported problem: " + validation.ErrorMessage);
            }
        }

        var notable = knownFindings.Where(f => f.Status != MapStatus.Mapped).Take(MaxFindings).ToList();
        if (notable.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Known conversion findings — these are already recorded, so do not report them again as new regressions:");
            foreach (var f in notable)
            {
                sb.AppendLine($"- {f.Construct} ({f.Status}): {f.Detail ?? "no detail"}");
            }

            var hidden = knownFindings.Count(f => f.Status != MapStatus.Mapped) - notable.Count;
            if (hidden > 0) sb.AppendLine(inv, $"- …and {hidden} more of the same kind.");
        }

        sb.AppendLine();
        sb.AppendLine("Give your verdict now, using the required structure.");

        return sb.ToString();
    }

    /// <summary>The deterministic numbers handed to the model alongside the images.</summary>
    public readonly record struct VisualFacts(
        decimal? Similarity,
        int Drift,
        double SourceFound,
        double DestinationFound,
        (int Width, int Height)? SourceSize,
        (int Width, int Height)? MigratedSize);
}
