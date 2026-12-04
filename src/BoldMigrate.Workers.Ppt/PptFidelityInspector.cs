using BoldMigrate.Workers.Office;
using Syncfusion.Presentation;

namespace BoldMigrate.Workers.Ppt;

/// <summary>
/// Walks a PowerPoint presentation and records one fidelity ledger finding per distinct source
/// construct, describing how faithfully that construct survives the conversion to RDL 2016.
/// </summary>
internal static class PptFidelityInspector
{
    private const string ArticleUrl =
        "https://help.boldreports.com/enterprise-reporting/administrator-guide/migration/powerpoint-to-rdl/";

    /// <summary>
    /// Maps a Syncfusion Presentation slide-item type name onto a fidelity status plus the
    /// explanation shown in Step 2.
    /// </summary>
    private static readonly Dictionary<string, (string Status, string Detail)> Classification =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["AutoShape"] = (OfficeMapStatus.Mapped,
                "Shapes and their text become positioned RDL rectangles and text boxes."),
            ["Shape"] = (OfficeMapStatus.Mapped,
                "Shapes and their text become positioned RDL rectangles and text boxes."),
            ["Placeholder"] = (OfficeMapStatus.Mapped,
                "Layout placeholders become positioned RDL text boxes."),
            ["Picture"] = (OfficeMapStatus.Mapped,
                "Pictures become embedded RDL images."),
            ["Table"] = (OfficeMapStatus.Mapped,
                "Slide tables become RDL tablixes backed by an embedded data source."),
            ["Chart"] = (OfficeMapStatus.Approximated,
                "Charts are carried over as a rendered static image; the underlying series data is not re-bound."),
            ["SmartArt"] = (OfficeMapStatus.Approximated,
                "SmartArt diagrams are flattened into a static image."),
            ["SmartArtShape"] = (OfficeMapStatus.Approximated,
                "SmartArt diagrams are flattened into a static image."),
            ["GroupShape"] = (OfficeMapStatus.Approximated,
                "Grouped shapes are flattened into individual RDL report items."),
            ["Connector"] = (OfficeMapStatus.Approximated,
                "Connectors are approximated with RDL lines; elbow and curved routing is straightened."),
            ["ConnectorShape"] = (OfficeMapStatus.Approximated,
                "Connectors are approximated with RDL lines; elbow and curved routing is straightened."),
            ["OleObject"] = (OfficeMapStatus.NoEquivalent,
                "Embedded OLE objects cannot be re-created in RDL; re-author the content in the report."),
            ["Video"] = (OfficeMapStatus.NoEquivalent,
                "Embedded video has no RDL equivalent and is dropped."),
            ["Audio"] = (OfficeMapStatus.NoEquivalent,
                "Embedded audio has no RDL equivalent and is dropped."),
            ["Media"] = (OfficeMapStatus.NoEquivalent,
                "Embedded media has no RDL equivalent and is dropped.")
        };

    internal static void Inspect(IPresentation presentation, OfficeWorkerContext context)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var slideCount = 0;
        var notesCount = 0;
        var transitionCount = 0;

        foreach (ISlide slide in presentation.Slides)
        {
            slideCount++;
            CountShapes(slide.Shapes, counts);

            try
            {
                if (slide.SlideTransition is { } transition && transition.TransitionEffect != TransitionEffect.None)
                {
                    transitionCount++;
                }
            }
            catch
            {
                // Transition metadata is optional; an unreadable value must not fail inspection.
            }

            try
            {
                if (slide.NotesSlide is { } notes && notes.Shapes.Count > 0)
                {
                    notesCount++;
                }
            }
            catch
            {
                // Notes are optional; an unreadable notes slide must not fail inspection.
            }
        }

        if (slideCount > 0)
        {
            context.AddFinding("Slide", OfficeMapStatus.Mapped, "Presentation",
                $"{slideCount} slide(s) became RDL report sections sized to the slide dimensions.",
                ArticleUrl);
        }

        if (notesCount > 0)
        {
            context.AddFinding("Speaker Notes", OfficeMapStatus.NotApplicable, "Presentation",
                $"{notesCount} slide(s) carry speaker notes, which are authoring metadata and are intentionally not migrated.",
                ArticleUrl);
        }

        if (transitionCount > 0)
        {
            context.AddFinding("Slide Transition", OfficeMapStatus.NoEquivalent, "Presentation",
                $"{transitionCount} slide(s) use a transition effect. Transitions and animations have no RDL equivalent; only the final slide state is converted.",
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
                "Presentation",
                $"{count} occurrence(s). {mapping.Detail}",
                ArticleUrl);
        }
    }

    private static void CountShapes(IShapes? shapes, Dictionary<string, int> counts)
    {
        if (shapes == null)
        {
            return;
        }

        foreach (IShape shape in shapes)
        {
            var name = shape.SlideItemType.ToString();
            if (Classification.ContainsKey(name))
            {
                counts[name] = counts.TryGetValue(name, out var existing) ? existing + 1 : 1;
            }

            if (shape is IGroupShape group)
            {
                CountShapes(group.Shapes, counts);
            }
        }
    }
}
