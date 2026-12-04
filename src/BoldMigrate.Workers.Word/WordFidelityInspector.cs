using BoldMigrate.Workers.Office;
using Syncfusion.DocIO.DLS;

namespace BoldMigrate.Workers.Word;

/// <summary>
/// Walks a Word document and records one fidelity ledger finding per distinct source construct,
/// describing how faithfully that construct survives the conversion to RDL 2016.
/// </summary>
internal static class WordFidelityInspector
{
    private const string ArticleUrl =
        "https://help.boldreports.com/enterprise-reporting/administrator-guide/migration/word-to-rdl/";

    /// <summary>
    /// Maps a DocIO entity type name onto a fidelity status plus the explanation shown in Step 2.
    /// Entity types not listed here are structural (paragraphs, runs, rows, cells) and are rolled up
    /// into their parent construct rather than reported separately.
    /// </summary>
    private static readonly Dictionary<string, (string Status, string Detail)> Classification =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Table"] = (OfficeMapStatus.Mapped,
                "Word tables become RDL rectangles and text boxes with the original cell layout."),
            ["Picture"] = (OfficeMapStatus.Mapped,
                "Inline and floating pictures become embedded RDL images."),
            ["TextBox"] = (OfficeMapStatus.Mapped,
                "Text boxes become positioned RDL text boxes."),
            ["Hyperlink"] = (OfficeMapStatus.Mapped,
                "Hyperlinks become RDL text box actions."),
            ["AutoShape"] = (OfficeMapStatus.Approximated,
                "Auto shapes are approximated with RDL rectangles and lines; custom geometry is flattened."),
            ["Shape"] = (OfficeMapStatus.Approximated,
                "Drawing shapes are approximated with RDL rectangles and lines; custom geometry is flattened."),
            ["GroupShape"] = (OfficeMapStatus.Approximated,
                "Grouped shapes are flattened into individual RDL report items."),
            ["Chart"] = (OfficeMapStatus.Approximated,
                "Charts are carried over as a rendered static image; the underlying series data is not re-bound."),
            ["Field"] = (OfficeMapStatus.Approximated,
                "Word fields are converted to their last evaluated text rather than a live RDL expression."),
            ["TextFormField"] = (OfficeMapStatus.NoEquivalent,
                "Form fields have no RDL equivalent; only their current value is carried over."),
            ["CheckBox"] = (OfficeMapStatus.NoEquivalent,
                "Check box form fields have no RDL equivalent; only their current value is carried over."),
            ["DropDownFormField"] = (OfficeMapStatus.NoEquivalent,
                "Drop-down form fields have no RDL equivalent; only their current value is carried over."),
            ["OleObject"] = (OfficeMapStatus.NoEquivalent,
                "Embedded OLE objects cannot be re-created in RDL; re-author the content in the report."),
            ["Footnote"] = (OfficeMapStatus.NoEquivalent,
                "Footnotes and endnotes have no RDL equivalent and are dropped."),
            ["WMath"] = (OfficeMapStatus.NoEquivalent,
                "Office Math equations have no RDL equivalent; re-create them as an image or text."),
            ["Comment"] = (OfficeMapStatus.NotApplicable,
                "Review comments are authoring metadata and are intentionally not migrated."),
            ["BookmarkStart"] = (OfficeMapStatus.NotApplicable,
                "Bookmarks are authoring metadata and are intentionally not migrated.")
        };

    internal static void Inspect(WordDocument document, OfficeWorkerContext context)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sectionCount = 0;
        var headerFooterCount = 0;

        foreach (WSection section in document.Sections)
        {
            sectionCount++;
            CountEntities(section.Body, counts);

            foreach (var hf in EnumerateHeaderFooters(section))
            {
                if (hf == null || hf.ChildEntities.Count == 0)
                {
                    continue;
                }

                headerFooterCount++;
                CountEntities(hf, counts);
            }
        }

        if (sectionCount > 0)
        {
            context.AddFinding("Section", OfficeMapStatus.Mapped, "Document",
                $"{sectionCount} Word section(s) became RDL report sections with the original page size and margins.",
                ArticleUrl);
        }

        if (headerFooterCount > 0)
        {
            context.AddFinding("Header / Footer", OfficeMapStatus.Mapped, "Document",
                $"{headerFooterCount} header/footer region(s) became RDL page header and footer bands.",
                ArticleUrl);
        }

        foreach (var (construct, count) in counts.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!Classification.TryGetValue(construct, out var mapping))
            {
                continue;
            }

            context.AddFinding(
                construct,
                mapping.Status,
                "Document",
                $"{count} occurrence(s). {mapping.Detail}",
                ArticleUrl);
        }
    }

    private static IEnumerable<WTextBody?> EnumerateHeaderFooters(WSection section)
    {
        var hf = section.HeadersFooters;
        yield return hf.Header;
        yield return hf.Footer;
        yield return hf.FirstPageHeader;
        yield return hf.FirstPageFooter;
        yield return hf.EvenHeader;
        yield return hf.EvenFooter;
        yield return hf.OddHeader;
        yield return hf.OddFooter;
    }

    private static void CountEntities(ICompositeEntity? composite, Dictionary<string, int> counts)
    {
        if (composite == null)
        {
            return;
        }

        foreach (var child in composite.ChildEntities)
        {
            if (child is not IEntity entity)
            {
                continue;
            }

            var name = entity.EntityType.ToString();
            if (Classification.ContainsKey(name))
            {
                counts[name] = counts.TryGetValue(name, out var existing) ? existing + 1 : 1;
            }

            if (entity is ICompositeEntity nested)
            {
                CountEntities(nested, counts);
            }
        }
    }
}
