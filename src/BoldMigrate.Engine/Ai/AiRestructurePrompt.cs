using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// The schema, system prompt and context for repairing, restructuring, and layout-optimizing
/// RDL 2016 reports across all migration sources (SSRS, Local RDL, Crystal, Word, PowerPoint).
/// </summary>
public static class AiRestructurePrompt
{
    public const string ToolName = "rdl_restructure_plan";

    public const string ToolDescription =
        "Record the targeted RDL 2016 repair edits that fix errors, compatibility gaps, or layout issues.";

    public static readonly AiOutputSchema Schema = new(ToolName, ToolDescription, Canonical);

    public static JsonObject Canonical()
    {
        var edit = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["operation"] = AiVerdictSchema.Enum("string", RdlEditApplier.Operations, "What the edit does."),
                ["itemName"] = AiVerdictSchema.Str("The Name attribute of the element the edit starts from (or ReportSection/Page/Body/DataSet Name; empty for setCode)."),
                ["childPath"] = AiVerdictSchema.Str(
                    "Slash-separated child element names below the item, [n] for the nth (1-based). Empty when not needed."),
                ["property"] = AiVerdictSchema.Str("For setStyle/setLayout, the property path, e.g. Format, Border/Style, Width, PageWidth, RepeatOnNewPage. Otherwise empty."),
                ["value"] = AiVerdictSchema.Str("The new text for setValue, setStyle, setLayout, setCode, and setQuery. Otherwise empty."),
                ["xml"] = AiVerdictSchema.Str("For replaceElement, insertElement, or setFields, the XML element fragment. Otherwise empty."),
                ["finding"] = AiVerdictSchema.Str("The construct, error, or layout issue this edit addresses."),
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
                ["finding"] = AiVerdictSchema.Str("The construct or error that cannot be fixed automatically."),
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
                ["summary"] = AiVerdictSchema.Str("Two sentences for the operator: what the edits fix, and what remains."),
                ["edits"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "The edits, in the order to apply them. Empty when nothing can be improved.",
                    ["items"] = edit
                },
                ["unresolved"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Findings or errors no edit addresses, each with the reason.",
                    ["items"] = unresolved
                }
            },
            ["required"] = AiVerdictSchema.Arr("summary", "edits", "unresolved"),
            ["additionalProperties"] = false
        };
    }

    /// <summary>The built-in repair procedure in the operator's words, shown beside the plan.</summary>
    public static readonly IReadOnlyList<string> OperatorSteps =
    [
        "Database credentials and connection strings are always stripped; sensitive identifiers and text literals are reversibly masked before leaving Windows and remapped back locally.",
        "The AI proposes targeted XML edits — value/expression, style, layout geometry, element replace/insert/remove, custom code, or gated query fixes — never rewriting the whole report blindly.",
        "Each edit is applied with a safe XML parser and verified against Bold Reports RDL DOM and local report execution (up to 3 self-healing attempts).",
        "If all 3 attempts fail to produce a verified fix, a redacted diagnostic package with the full 3-attempt Q&A transcript is prepared for 1-click Support escalation.",
        "Any query/field change always requires explicit user approval; safe layout/expression fixes keep the original RDL for 1-click Revert."
    ];

    public static string System(SourceKind sourceKind, bool allowQueryEdits = false, bool singleImageLayoutAudit = false)
    {
        var queryRule = allowQueryEdits
            ? "- Never touch a DataSource, ConnectionProperties, ConnectString, or DataSourceName. You MAY use setQuery (on a DataSet Name) and setFields ONLY to fix a broken SQL CommandText or mismatched Fields list while preserving the original query's intent and read-only SELECT semantics (no INSERT/UPDATE/DELETE/DROP/ALTER)."
            : "- Never change a query, a data source or a connection string. Edits that do (including setQuery/setFields) are rejected.";

        // What Bold Reports itself offers and where it differs from SSRS. Without this the model proposes SSRS-only
        // constructs that render as an error, or "tidies away" the very items and properties the converter wrote.
        var productNotes = """

        Bold Reports specifics (this is the renderer, not SSRS — these matter):
        - Custom report items are real items, not unsupported extensions. <CustomReportItem><Type>barcode</Type>
          is the 1D barcode and matrixbarcode the 2D one, both from BoldReports.CRI.Barcode, configured through
          CustomProperties: BarcodeValue (an expression, "=" and all), BarcodeType, DisplayBarcodeText. BarcodeType
          is one of UPCBARCODE, EAN-13, EAN-8, CODE11, CODE39, CODE39EXTENDED, CODE39 MOD 43, CODABAR, CODE93,
          INTERLEAVED 2 OF 5, STANDARD 2 OF 5, CODE128, CODE128A, CODE128B, CODE128C, PHARMACODE, GS1-128 for
          barcode, and QRBARCODE, PDF417, DATAMATRIX for matrixbarcode. Never replace one of these with an image,
          a textbox, or a barcode font: the font is what Bold Reports replaces, not what it needs.
        - Leave every CustomProperty whose Name begins with "RptToRdl." exactly as it is. The converter writes them
          and the fidelity comparison reads them; they are not stray metadata to tidy up, and removing one loses
          evidence rather than fixing anything.
        - Measured engine limits, found against real reports — work around them, do not propose an edit that relies
          on them being fixed: a long TablixMember/Visibility/Hidden expression containing Mid() fails to render,
          reporting a field the report does not define, because the engine decomposes the expression into a
          synthetic field. Removing the Mid() calls is what fixes it; wrapping the same slicing in the Code block
          or rewriting it as Right(Left(...)) does not. Prefer a simpler visibility condition, or move the slicing
          into the dataset.
        """;

        var layoutGuidance = singleImageLayoutAudit
            ? "\n- Single-image synthetic layout audit mode: the attached Bold Reports render uses synthetic dummy data to protect production privacy. Focus exclusively on layout overlaps, clipped headers/columns, horizontal page overflows, broken charts, borders, alignment, and #Error indicators — never treat synthetic text values as data bugs."
            : string.Empty;

        return $"""
        You are an expert in RDL 2016, the Report Definition Language rendered by Bold Reports and
        SQL Server Reporting Services. This report comes from {SourceName(sourceKind)}.
        Your job is to propose the smallest set of precise edits that fix rendering/validation errors,
        unsupported features, query/field mismatches (when enabled), and layout issues so the report
        runs and looks clean in Bold Reports.

        You do not rewrite the report from scratch. You return targeted edits aimed at named
        elements. Every edit is parsed, unmasked, applied, checked against Bold Reports RDL DOM, and
        verified (up to 3 attempts), so exact edits beat speculative ones.

        Operations:
        - setValue: set the text of one leaf element. itemName is the Name of the element (or Body/Page);
          childPath is slash-separated child elements below it with [n] for 1-based index (e.g.,
          "Paragraphs/Paragraph/TextRuns/TextRun/Value").
        - setStyle: set one style property. itemName as above; childPath is optional sub-element
          (e.g. "Paragraphs/Paragraph/TextRuns/TextRun"); property is a Style child such as Format,
          Color, BackgroundColor, FontFamily, FontWeight, FontSize, TextAlign, VerticalAlign, or Border/Style.
        - setLayout: adjust position, size, margins, or pagination without touching content. itemName
          can be a named item or "Page" / "Body"; property is one of Top, Left, Width, Height,
          PageWidth, PageHeight, LeftMargin, RightMargin, TopMargin, BottomMargin, InteractiveWidth,
          InteractiveHeight, ConsumeContainerWhitespace, CanGrow, CanShrink, KeepTogether, ZIndex,
          RepeatOnNewPage, FixedData, KeepWithGroup, PageBreak/BreakLocation, Visibility/Hidden.
        - replaceElement: replace the whole element named itemName with xml. Keep the same element
          type and Name, written without xmlns declarations (the report namespace and rd: prefix are applied).
        - insertElement: insert a new child element xml inside container itemName (+ optional childPath,
          e.g. Body / ReportItems). Ensure any new Name attribute is unique.
        - removeElement: remove a redundant or invalid non-structural child element identified by itemName (+ optional childPath).
        - setCode: set the report's custom VB.NET Code block to value. Replaces the whole block, so
          keep existing functions needed by the report.
        - setQuery: (only when Query Repair is enabled) update CommandText of DataSet named itemName
          to a safe read-only SQL query in value.
        - setFields: (only when Query Repair is enabled) replace the <Fields>...</Fields> element of
          DataSet named itemName using xml.

        Rules you must follow:
        - Expressions are VB.NET and start with "=". Refer to data as Fields!Name.Value,
          Parameters!Name.Value, Globals!PageNumber, ReportItems!Name.Value. Refer only to fields
          defined by the report's datasets (or updated via setFields when enabled).
        {queryRule}
        - Never rename an existing element or create a duplicate Name attribute.
        - Preserve any privacy mask tokens (such as __FLD_01__, __PRM_01__, __LIT_01__, __SQLSTR_01__)
          verbatim when referencing masked fields, parameters, or literals — the host remaps them back
          automatically. Never invent new __...__ tokens.
        - Fix layout defects cleanly: if Body Width + Margins exceeds PageWidth, reduce item/table
          widths or widen PageWidth/Margins; fix overlapping items; set RepeatOnNewPage/FixedData for
          multi-page Tablix headers; map unsupported 3D/custom visuals to Bold Reports 2D equivalents.
        - If RDL cannot express a construct — an animation, transition, or unsupported extension —
          list it under unresolved with a one-sentence reason instead of fabricating something wrong.
        - If earlier attempt errors are listed below, fix the root cause of those failures; do not
          repeat an edit that already failed verification.{layoutGuidance}
        {productNotes}{ConverterNotes(sourceKind)}
        """;
    }

    /// <summary>
    /// What the converter for this source already did, so the model reads a deliberate construct as deliberate.
    /// A report that came through a converter is not hand-written RDL, and the difference is worth stating.
    /// </summary>
    public static string ConverterNotes(SourceKind kind) => kind is SourceKind.CrystalFolder or SourceKind.CrystalUpload
        ? """

        This report was converted from Crystal, which changes what an odd-looking construct means:
        - A field drawn in a barcode font, or through the IDAutomation Native Barcode Generator, has already become
          a barcode item holding the value the generator encoded. Do not undo that.
        - A box or line that Crystal drew across several sections is one piece per section, each carrying
          RptToRdl.Continues to say which sides go on into the next piece. They are not duplicates to merge.
        - A vertical rule running from the page header to the page footer is drawn as a line in the page header and
          on the background images of the rows below it. That is deliberate: a line item across a band's items makes
          Bold Reports push them down.
        - Crystal formulas are compiled into the Code block as Formula_<name> functions, called with the fields the
          formula reads. Keep setCode edits additive; dropping one of those functions breaks every item that calls it.
        """
        : string.Empty;

    public static string SourceName(SourceKind kind) => kind switch
    {
        SourceKind.CrystalFolder or SourceKind.CrystalUpload => "SAP Crystal Reports",
        SourceKind.WordUpload => "Microsoft Word document (document-faithful RDL)",
        SourceKind.PowerPointUpload => "Microsoft PowerPoint deck (document-faithful RDL)",
        SourceKind.LocalRdlFolder => "Local SSRS/RDL folder",
        SourceKind.SsrsSoap => "SQL Server Reporting Services (SOAP)",
        SourceKind.SsrsRest => "SQL Server Reporting Services / PBIRS (REST)",
        _ => "source report"
    };

    public const string SourceImageLabel = "Image 1 — the SOURCE report render.";
    public const string MigratedImageLabel = "Image 2 — the CONVERTED / STAGED report as Bold Reports rendered it.";
    public const string SampleAuditImageLabel = "Image 1 — the STAGED report rendered by Bold Reports using synthetic sample data (layout audit only).";

    public static string Context(
        CatalogItem report,
        ReportRecord? record,
        SourceKind sourceKind,
        IReadOnlyList<FidelityFinding> findings,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dataSets,
        string outboundRdl,
        IReadOnlyList<string>? runtimeErrors = null,
        IReadOnlyList<string>? compatibilityNotes = null,
        AiVisualVerdict? visualVerdict = null,
        string? userPrompt = null,
        IReadOnlyList<AiRepairAttemptSummary>? earlierAttempts = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();

        sb.AppendLine("Report: " + report.Name);
        sb.AppendLine("Source system: " + SourceName(sourceKind));
        if (record?.ConversionRate is { } rate) sb.AppendLine(inv, $"Conversion rate: {rate:0.#}%");
        if (record?.MappingRate is { } mapping) sb.AppendLine(inv, $"Mapping rate: {mapping:0.#}%");
        if (!string.IsNullOrWhiteSpace(record?.BlockReasonCode)) sb.AppendLine($"Rule / block code: {record.BlockReasonCode}");

        if (!string.IsNullOrWhiteSpace(userPrompt))
        {
            sb.AppendLine();
            sb.AppendLine("Operator instruction:");
            sb.AppendLine(userPrompt.Trim());
        }

        if (compatibilityNotes is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine($"Compatibility rules / validation flags ({compatibilityNotes.Count}):");
            foreach (var note in compatibilityNotes.Take(20))
            {
                sb.Append("- ").AppendLine(Flatten(note, 400));
            }
        }

        if (runtimeErrors is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine($"Bold Reports runtime / render / execution errors ({runtimeErrors.Count}):");
            foreach (var err in runtimeErrors.Take(20))
            {
                sb.Append("- ").AppendLine(Flatten(err, 500));
            }
        }

        if (visualVerdict != null && visualVerdict.Status == "Ok")
        {
            sb.AppendLine();
            sb.AppendLine(inv, $"Visual comparison summary (verdict={visualVerdict.Verdict}, layout={visualVerdict.LayoutSimilarity?.ToString("0.#", inv) ?? "?"}, content={visualVerdict.ContentSimilarity?.ToString("0.#", inv) ?? "?"}):");
            if (!string.IsNullOrWhiteSpace(visualVerdict.Summary))
                sb.AppendLine("- " + Flatten(visualVerdict.Summary, 400));
            foreach (var d in (AiVerdictParser.ReadDifferences(visualVerdict.DifferencesJson) ?? []).Take(12))
            {
                sb.AppendLine($"- [{d.Severity}/{d.Category}/{d.Region}] {Flatten(d.Description, 250)}");
            }
            foreach (var m in (AiVerdictParser.ReadMissingData(visualVerdict.MissingDataJson) ?? []).Take(10))
            {
                sb.AppendLine($"- [missing {m.Kind}/{m.Region}] {Flatten(m.Description, 220)} (source: {Flatten(m.SourceText, 120)})");
            }
        }

        if (findings.Count > 0)
        {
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
        }

        if (earlierAttempts is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Earlier repair attempts that FAILED verification (fix these errors; do NOT repeat them):");
            foreach (var prev in earlierAttempts)
            {
                sb.AppendLine(inv, $"- Attempt {prev.AttemptNumber}: {Flatten(prev.AiSummary, 250)}");
                foreach (var err in prev.VerificationErrors.Take(8))
                {
                    sb.AppendLine("  * Verification error: " + Flatten(err, 400));
                }
                foreach (var skip in prev.SkippedReasons.Take(6))
                {
                    sb.AppendLine("  * Edit skipped: " + Flatten(skip, 300));
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine("Datasets and the fields they define:");
        if (dataSets.Count == 0) sb.AppendLine("- (none)");
        foreach (var (name, fields) in dataSets)
        {
            sb.Append("- ").Append(name).Append(": ").AppendLine(fields.Count == 0 ? "(no fields)" : string.Join(", ", fields));
        }

        sb.AppendLine();
        sb.AppendLine("The report RDL (connection strings and binary images withheld):");
        sb.AppendLine(outboundRdl);
        sb.AppendLine();
        sb.AppendLine("Give your plan now, using the required JSON tool/schema structure.");
        return sb.ToString();
    }

    /// <summary>Reads the model's plan defensively.</summary>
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

/// <summary>Compact prior-attempt feedback passed into attempts 2 and 3.</summary>
public sealed record AiRepairAttemptSummary(
    int AttemptNumber,
    string AiSummary,
    IReadOnlyList<string> VerificationErrors,
    IReadOnlyList<string> SkippedReasons);
