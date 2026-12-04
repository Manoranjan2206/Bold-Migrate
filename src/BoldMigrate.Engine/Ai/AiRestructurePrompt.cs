using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// The schema, system prompt and context for restructuring a converted report's RDL.
///
/// The model is asked for edits, not for a new RDL. A rewritten report is unreviewable — nobody can
/// tell which of its thousand lines the model meant to change — and a long one comes back cut off.
/// An edit aimed at a named element can be applied with a parser, checked, rolled back on its own,
/// and shown to the operator one line at a time.
/// </summary>
public static class AiRestructurePrompt
{
    public const string ToolName = "rdl_restructure_plan";

    public const string ToolDescription =
        "Record the edits that bring a converted RDL report closer to its source.";

    public static readonly AiOutputSchema Schema = new(ToolName, ToolDescription, Canonical);

    public static JsonObject Canonical()
    {
        var edit = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["operation"] = AiVerdictSchema.Enum("string", RdlEditApplier.Operations, "What the edit does."),
                ["itemName"] = AiVerdictSchema.Str("The Name attribute of the element the edit starts from. Empty for setCode."),
                ["childPath"] = AiVerdictSchema.Str(
                    "Slash-separated child element names below the item, [n] for the nth (1-based). Empty when not needed."),
                ["property"] = AiVerdictSchema.Str("For setStyle, the Style property, e.g. Format or Border/Style. Otherwise empty."),
                ["value"] = AiVerdictSchema.Str("The new text for setValue, setStyle and setCode. Otherwise empty."),
                ["xml"] = AiVerdictSchema.Str("For replaceElement, the complete replacement element. Otherwise empty."),
                ["finding"] = AiVerdictSchema.Str("The construct of the finding this edit addresses, exactly as listed."),
                ["reason"] = AiVerdictSchema.Str("One sentence: what this edit fixes.")
            },
            ["required"] = AiVerdictSchema.Arr("operation", "itemName", "childPath", "property", "value", "xml", "finding", "reason"),
            ["additionalProperties"] = false
        };

        var unresolved = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["finding"] = AiVerdictSchema.Str("The construct of the finding, exactly as listed."),
                ["reason"] = AiVerdictSchema.Str("One sentence: why RDL cannot express it, or what the operator must decide.")
            },
            ["required"] = AiVerdictSchema.Arr("finding", "reason"),
            ["additionalProperties"] = false
        };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["summary"] = AiVerdictSchema.Str("Two sentences for the operator: what the edits change, and what is left."),
                ["edits"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "The edits, in the order to apply them. Empty when nothing can be improved.",
                    ["items"] = edit
                },
                ["unresolved"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Findings no edit addresses, each with the reason.",
                    ["items"] = unresolved
                }
            },
            ["required"] = AiVerdictSchema.Arr("summary", "edits", "unresolved"),
            ["additionalProperties"] = false
        };
    }

    /// <summary>The built-in restructure procedure in the operator's words, shown beside the plan.</summary>
    public static readonly IReadOnlyList<string> OperatorSteps =
    [
        "Only constructs the converter could not map exactly are sent, with the converted RDL (connection strings withheld) and, when they exist, both renders.",
        "The AI proposes small edits aimed at named elements — set a value or expression, set a style, replace one element, or add custom code — never a rewritten report.",
        "Each edit is applied with an XML parser to a copy and checked: queries and data sources unchanged, no duplicate names, no reference to a field no dataset defines. A failing edit is rolled back on its own.",
        "What RDL cannot express is listed as unresolved instead of approximated.",
        "The result is a candidate. The staged RDL changes only when you accept it, the original is kept, and Revert restores it."
    ];

    public static string System(SourceKind sourceKind) =>
        $"""
        You are an expert in RDL 2016, the Report Definition Language rendered by Bold Reports and
        SQL Server Reporting Services. A converter turned a {SourceName(sourceKind)} into RDL and
        recorded every construct it could not map exactly. Your job is to propose the smallest set
        of precise edits that make the RDL behave and look like the source wherever RDL can
        express it.

        You do not rewrite the report. You return edits, each aimed at one element identified by
        its Name attribute. Every edit is applied with an XML parser and checked, and any edit that
        cannot be applied safely is skipped — so one precise edit is worth more than an ambitious
        one.

        Operations:
        - setValue: set the text of one leaf element. itemName is the Name of the element to start
          from; childPath is the slash-separated child elements below it, with [n] for the nth
          (1-based), for example "Paragraphs/Paragraph/TextRuns/TextRun/Value". Missing elements
          at the end of the path are created.
        - setStyle: set one style property. itemName as above; childPath is the element whose Style
          it is (empty for the item's own Style, or "Paragraphs/Paragraph/TextRuns/TextRun" for
          text formatting); property is a Style child such as Format, Color, BackgroundColor,
          FontWeight, FontSize, TextAlign, VerticalAlign, or Border/Style.
        - replaceElement: replace the whole element named itemName with the element in xml. Keep
          the same element type and the same Name. Write it without a namespace declaration; the
          report's namespace and its rd: prefix are applied for you. Use it only when the
          structure itself must change.
        - setCode: set the report's custom code block (VB.NET functions) to value, for logic an
          expression cannot hold. itemName and childPath are empty. It replaces the whole block, so
          include every existing function you keep.

        Rules you must follow:
        - Expressions are VB.NET and start with "=". Refer to data as Fields!Name.Value,
          Parameters!Name.Value, Globals!PageNumber, ReportItems!Name.Value. Refer only to fields
          that exist in the report's datasets; they are listed below. A Crystal formula field
          becomes an expression, not a new field.
        - Never change a query, a data source or a connection string. Edits that do are rejected.
        - Never rename an element, and never create a name that already exists.
        - Address only the findings listed below. Name the finding each edit addresses, using its
          construct exactly as listed. Do not touch anything a finding does not concern.
        - If RDL cannot express a construct — an animation, a transition, a feature with no RDL
          equivalent — do not approximate it with something misleading. List it under unresolved
          with a one-sentence reason. An honest unresolved entry is better than a wrong edit.
        - Prefer setValue and setStyle over replaceElement. Prefer fewer edits.
        - If both renders are attached, the first is the source and the second is the converted
          report in Bold Reports. Use them to see what the findings mean; do not try to fix
          differences no finding names.
        """;

    public static string SourceName(SourceKind kind) => kind switch
    {
        SourceKind.CrystalFolder or SourceKind.CrystalUpload => "SAP Crystal Reports report",
        SourceKind.WordUpload => "Microsoft Word document",
        SourceKind.PowerPointUpload => "Microsoft PowerPoint deck",
        _ => "source report"
    };

    public const string SourceImageLabel = "Image 1 — the SOURCE as its own application rendered it.";
    public const string MigratedImageLabel = "Image 2 — the CONVERTED report as Bold Reports rendered it.";

    public static string Context(
        CatalogItem report,
        ReportRecord? record,
        SourceKind sourceKind,
        IReadOnlyList<FidelityFinding> findings,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dataSets,
        string outboundRdl)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();

        sb.AppendLine("Report: " + report.Name);
        sb.AppendLine("Converted from: " + SourceName(sourceKind));
        if (record?.ConversionRate is { } rate) sb.AppendLine(inv, $"Conversion rate: {rate:0.#}%");
        if (record?.MappingRate is { } mapping) sb.AppendLine(inv, $"Mapping rate: {mapping:0.#}%");

        sb.AppendLine();
        sb.AppendLine(inv, $"Findings the converter could not map exactly ({findings.Count}):");
        foreach (var f in findings)
        {
            sb.Append("- [").Append(f.Status).Append("] ").Append(f.Construct);
            if (!string.IsNullOrWhiteSpace(f.Detail)) sb.Append(" — ").Append(f.Detail);
            if (!string.IsNullOrWhiteSpace(f.Path)) sb.Append(" (at ").Append(f.Path).Append(')');
            if (!string.IsNullOrWhiteSpace(f.SourceExcerpt)) sb.Append(" — source: ").Append(Flatten(f.SourceExcerpt, 300));
            sb.AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine("Datasets and the fields they define:");
        if (dataSets.Count == 0) sb.AppendLine("- (none)");
        foreach (var (name, fields) in dataSets)
        {
            sb.Append("- ").Append(name).Append(": ").AppendLine(fields.Count == 0 ? "(no fields)" : string.Join(", ", fields));
        }

        sb.AppendLine();
        sb.AppendLine("The converted RDL, connection strings withheld:");
        sb.AppendLine(outboundRdl);
        sb.AppendLine();
        sb.AppendLine("Give your plan now, using the required structure.");
        return sb.ToString();
    }

    /// <summary>Reads the model's plan defensively, as the verdict parser does.</summary>
    public static bool TryParsePlan(
        string? json,
        out string summary,
        out List<RdlEdit> edits,
        out List<(string Finding, string Reason)> unresolved,
        out string? error)
    {
        summary = string.Empty;
        edits = [];
        unresolved = [];
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The provider returned an empty plan.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The plan was not a JSON object.";
                return false;
            }

            summary = Text(root, "summary");

            if (root.TryGetProperty("edits", out var editArray) && editArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in editArray.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var operation = Text(e, "operation");
                    // Unknown operations are kept so the operator sees what was proposed and why it was skipped.
                    operation = RdlEditApplier.Operations.FirstOrDefault(o => string.Equals(o, operation.Trim(), StringComparison.OrdinalIgnoreCase)) ?? operation;
                    edits.Add(new RdlEdit(
                        operation,
                        Text(e, "itemName").Trim(),
                        Text(e, "childPath").Trim(),
                        Text(e, "property").Trim(),
                        Text(e, "value"),
                        Text(e, "xml"),
                        Text(e, "finding"),
                        Text(e, "reason")));
                }
            }

            if (root.TryGetProperty("unresolved", out var unresolvedArray) && unresolvedArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var u in unresolvedArray.EnumerateArray())
                {
                    if (u.ValueKind != JsonValueKind.Object) continue;
                    unresolved.Add((Text(u, "finding"), Text(u, "reason")));
                }
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = "The plan was not valid JSON: " + ex.Message;
            return false;
        }
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Flatten(string text, int max)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..max] + "…";
    }
}
