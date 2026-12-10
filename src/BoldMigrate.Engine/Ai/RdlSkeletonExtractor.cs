using System.Text;
using System.Xml.Linq;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Builds a compact structural skeleton + targeted XML slices for enterprise RDL documents whose
/// full serialized XML exceeds <see cref="AiRdlRestructurer.MaxRdlBytes"/>.
///
/// Instead of rejecting large reports outright, this gives the AI model:
/// 1) Full DataSources (withheld), DataSets (queries + fields), ReportParameters, Page setup, and Code.
/// 2) A compact layout tree of every named item (type, parent, Top/Left/Width/Height).
/// 3) Full XML of the specific items/sections referenced by findings, errors, or the operator prompt.
/// </summary>
public static class RdlSkeletonExtractor
{
    private static readonly HashSet<string> ReportItemTypes = new(StringComparer.Ordinal)
    {
        "Textbox", "Tablix", "Chart", "GaugePanel", "Map", "Image", "Line", "Rectangle", "Subreport", "CustomReportItem"
    };

    public static string ExtractFocusedContext(
        string fullMaskedRdl,
        IEnumerable<string> focusNamesOrPaths,
        int maxBytes = AiRdlRestructurer.MaxRdlBytes)
    {
        if (Encoding.UTF8.GetByteCount(fullMaskedRdl) <= maxBytes)
        {
            return fullMaskedRdl;
        }

        var doc = RdlEditApplier.Load(Encoding.UTF8.GetBytes(fullMaskedRdl), out _);
        if (doc?.Root == null)
        {
            return fullMaskedRdl[..Math.Min(fullMaskedRdl.Length, maxBytes / 2)];
        }

        var root = doc.Root;
        var focusTokens = focusNamesOrPaths
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("<!-- Compact RDL Skeleton (full document exceeded single-prompt budget; targeted items included in full below) -->");
        sb.Append('<').Append(root.Name.LocalName)
          .Append(" xmlns=\"").Append(root.Name.NamespaceName).AppendLine("\">");

        // Always include non-body metadata (DataSources, DataSets, ReportParameters, Code, Page)
        foreach (var child in root.Elements())
        {
            var local = child.Name.LocalName;
            if (local is "DataSources" or "DataSets" or "ReportParameters" or "Code" or "Variables")
            {
                var block = child.ToString(SaveOptions.DisableFormatting);
                var reserve = Math.Min(32_000, maxBytes / 2);
                if (sb.Length + block.Length < maxBytes - reserve)
                {
                    sb.AppendLine(block);
                }
            }
        }

        // Emit page geometry + compact item index
        sb.AppendLine("<ReportLayoutSummary>");
        var sectionIdx = 0;
        foreach (var section in root.Descendants().Where(e => e.Name.LocalName == "ReportSection"))
        {
            sectionIdx++;
            var width = ChildText(section, "Width") ?? "?";
            var bodyHeight = ChildText(section.Elements().FirstOrDefault(e => e.Name.LocalName == "Body"), "Height") ?? "?";
            var page = section.Elements().FirstOrDefault(e => e.Name.LocalName == "Page");
            var pageW = ChildText(page, "PageWidth") ?? "?";
            var pageH = ChildText(page, "PageHeight") ?? "?";
            var margins = $"{ChildText(page, "LeftMargin") ?? "?"}/{ChildText(page, "RightMargin") ?? "?"}/{ChildText(page, "TopMargin") ?? "?"}/{ChildText(page, "BottomMargin") ?? "?"}";
            sb.AppendLine($"  <Section index=\"{sectionIdx}\" Width=\"{width}\" BodyHeight=\"{bodyHeight}\" Page=\"{pageW}x{pageH}\" MarginsLRTB=\"{margins}\">");

            foreach (var item in section.Descendants().Where(e => ReportItemTypes.Contains(e.Name.LocalName)))
            {
                var name = (string?)item.Attribute("Name") ?? "(unnamed)";
                var parent = item.Ancestors().FirstOrDefault(a => a.Attribute("Name") != null)?.Attribute("Name")?.Value ?? "Body";
                var top = ChildText(item, "Top") ?? "0";
                var left = ChildText(item, "Left") ?? "0";
                var w = ChildText(item, "Width") ?? "?";
                var h = ChildText(item, "Height") ?? "?";
                sb.AppendLine($"    <Item type=\"{item.Name.LocalName}\" Name=\"{name}\" parent=\"{parent}\" Top=\"{top}\" Left=\"{left}\" Width=\"{w}\" Height=\"{h}\" />");
            }

            sb.AppendLine("  </Section>");
        }
        sb.AppendLine("</ReportLayoutSummary>");

        // Include full XML for focused items (or first N report items if no specific focus matched)
        var focusedElements = root.Descendants()
            .Where(e => ReportItemTypes.Contains(e.Name.LocalName))
            .Where(e =>
            {
                var name = (string?)e.Attribute("Name") ?? string.Empty;
                return focusTokens.Any(tok =>
                    (!string.IsNullOrEmpty(name) && tok.Contains(name, StringComparison.OrdinalIgnoreCase))
                    || tok.Contains(e.Name.LocalName, StringComparison.OrdinalIgnoreCase));
            })
            .Take(25)
            .ToList();

        if (focusedElements.Count == 0)
        {
            focusedElements = root.Descendants()
                .Where(e => e.Name.LocalName is "Tablix" or "Chart" or "GaugePanel" or "Subreport" or "Textbox")
                .Take(20)
                .ToList();
        }

        sb.AppendLine("<FocusedReportItems>");
        foreach (var item in focusedElements)
        {
            var xml = item.ToString(SaveOptions.DisableFormatting);
            if (Encoding.UTF8.GetByteCount(sb.ToString()) + Encoding.UTF8.GetByteCount(xml) >= maxBytes - 4096)
            {
                break;
            }
            sb.AppendLine(xml);
        }
        sb.AppendLine("</FocusedReportItems>");
        sb.AppendLine("</Report>");

        return sb.ToString();
    }

    private static string? ChildText(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value?.Trim();
}
