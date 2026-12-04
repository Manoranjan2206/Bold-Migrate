using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// One canonical JSON schema for the visual verdict, plus the two dialect adapters the providers
/// need.
///
/// The dialects are genuinely different, not cosmetically:
/// <list type="bullet">
/// <item>Anthropic takes the canonical schema as a tool <c>input_schema</c> under forced tool use.</item>
/// <item>OpenAI strict mode rejects a schema unless every object sets <c>additionalProperties:false</c>
/// and lists <em>every</em> property in <c>required</c> — optional fields are not allowed at all,
/// which is why the contract uses <c>""</c> and <c>[]</c> rather than null.</item>
/// <item>Gemini accepts a restricted OpenAPI subset: uppercase type names, no
/// <c>additionalProperties</c>, and <c>propertyOrdering</c> in place of key order.</item>
/// </list>
/// </summary>
public static class AiVerdictSchema
{
    public static readonly string[] Verdicts =
        ["Match", "MinorDifferences", "MajorDifferences", "Mismatch", "Unusable"];

    public static readonly string[] Actions = ["accept", "review", "fix"];

    public static readonly string[] Categories =
    [
        "layout-shift", "missing-element", "extra-element", "text-difference",
        "formatting", "data-difference", "rendering-artifact"
    ];

    public static readonly string[] Severities = ["info", "minor", "major", "critical"];

    public static readonly string[] Regions =
        ["header", "page-header", "body", "page-footer", "footer", "unknown"];

    /// <summary>What kind of source content is absent from the migrated render.</summary>
    public static readonly string[] MissingKinds =
        ["row", "column", "value", "total", "label", "chart", "image", "section", "parameter", "other"];

    public const string ToolName = "report_visual_verdict";

    public const string ToolDescription =
        "Record the visual comparison verdict for one migrated report.";

    /// <summary>The canonical schema, as Anthropic's input_schema takes it.</summary>
    public static JsonObject Canonical()
    {
        var difference = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["category"] = Enum("string", Categories, "What kind of difference this is."),
                ["severity"] = Enum("string", Severities, "How much it matters to an operator."),
                ["region"] = Enum("string", Regions, "Where on the page it appears."),
                ["description"] = Str("One human sentence naming what differs, pointing at something visible."),
                ["sourceText"] = Str("The text as it reads in the source render, or an empty string."),
                ["migratedText"] = Str("The text as it reads in the Bold Reports render, or an empty string.")
            },
            ["required"] = Arr("category", "severity", "region", "description", "sourceText", "migratedText"),
            ["additionalProperties"] = false
        };

        var missing = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["kind"] = Enum("string", MissingKinds, "What kind of source content is absent."),
                ["region"] = Enum("string", Regions, "Where on the source page it appears."),
                ["description"] = Str("One sentence naming what is missing, pointing at where it is in the source render."),
                ["sourceText"] = Str("The value or label exactly as it reads in the source render, or an empty string.")
            },
            ["required"] = Arr("kind", "region", "description", "sourceText"),
            ["additionalProperties"] = false
        };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["verdict"] = Enum("string", Verdicts, "Overall judgement of whether this is the same report."),
                ["confidence"] = Num("How confident you are, 0 to 1.", 0, 1),
                ["similarityScore"] = Num("Your overall similarity judgement, 0 to 100.", 0, 100),
                ["layoutSimilarity"] = Num(
                    "How closely the arrangement matches — positions, sizes, alignment, grouping — ignoring what the text says, 0 to 100.",
                    0, 100),
                ["contentSimilarity"] = Num(
                    "How much of the source's text, numbers and elements read identically in the Bold Reports render, 0 to 100.",
                    0, 100),
                ["sourceDataPoints"] = Int(
                    "How many distinct data items you inventoried in the part of the source both images show: values, totals, column headers, row labels, charts and images."),
                ["matchedDataPoints"] = Int(
                    "How many of those you found reading identically in the Bold Reports render. Never more than sourceDataPoints."),
                ["dataComplete"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] =
                        "True when every data item visible in the source, within the area both images show, is present in the Bold Reports render."
                },
                ["missingData"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Every source data item absent from the Bold Reports render. Empty when nothing is missing.",
                    ["items"] = missing
                },
                ["layoutOnly"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] =
                        "True when every difference is position, pagination, margins or font rasterisation " +
                        "and no content, number or element differs."
                },
                ["summary"] = Str("One or two sentences an operator can act on."),
                ["recommendedAction"] = Enum("string", Actions, "What the operator should do next."),
                ["differences"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Every difference you can point at. Empty when there are none.",
                    ["items"] = difference
                }
            },
            ["required"] = Arr(
                "verdict", "confidence", "similarityScore", "layoutSimilarity", "contentSimilarity",
                "sourceDataPoints", "matchedDataPoints", "dataComplete", "missingData",
                "layoutOnly", "summary", "recommendedAction", "differences"),
            ["additionalProperties"] = false
        };
    }

    /// <summary>
    /// OpenAI strict mode. The canonical schema already satisfies it — every object closes
    /// additionalProperties and requires every property — but numeric bounds are not part of the
    /// supported subset, so they are stripped rather than risking a 400 at call time.
    /// </summary>
    public static JsonObject ForOpenAiStrict() => ToOpenAiStrict(Canonical());

    /// <summary>
    /// Gemini's response_schema dialect: uppercase types, no additionalProperties, and
    /// propertyOrdering so the model emits keys in a stable order.
    /// </summary>
    public static JsonObject ForGemini() => ToGemini(Canonical());

    /// <summary>Converts any canonical schema to OpenAI strict mode, in place, and returns it.</summary>
    public static JsonObject ToOpenAiStrict(JsonObject schema)
    {
        StripKeys(schema, "minimum", "maximum");
        return schema;
    }

    /// <summary>Converts any canonical schema to Gemini's dialect, in place, and returns it.</summary>
    public static JsonObject ToGemini(JsonObject schema)
    {
        ToGeminiDialect(schema);
        return schema;
    }

    public static string CanonicalJson() => Canonical().ToJsonString(Indented);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static JsonObject Str(string description) =>
        new() { ["type"] = "string", ["description"] = description };

    internal static JsonObject Num(string description, double min, double max) =>
        new() { ["type"] = "number", ["description"] = description, ["minimum"] = min, ["maximum"] = max };

    internal static JsonObject Int(string description) =>
        new() { ["type"] = "integer", ["description"] = description, ["minimum"] = 0 };

    internal static JsonObject Enum(string type, IEnumerable<string> values, string description)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return new JsonObject { ["type"] = type, ["enum"] = arr, ["description"] = description };
    }

    internal static JsonArray Arr(params string[] values)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return arr;
    }

    private static void StripKeys(JsonNode? node, params string[] keys)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in keys) obj.Remove(key);
                foreach (var child in obj.ToList()) StripKeys(child.Value, keys);
                break;
            case JsonArray array:
                foreach (var item in array) StripKeys(item, keys);
                break;
        }
    }

    private static void ToGeminiDialect(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var item in array) ToGeminiDialect(item);
            return;
        }

        if (node is not JsonObject obj) return;

        obj.Remove("additionalProperties");
        obj.Remove("minimum");
        obj.Remove("maximum");

        if (obj["type"] is JsonValue typeValue && typeValue.TryGetValue(out string? typeName) && typeName != null)
        {
            obj["type"] = typeName.ToUpperInvariant();
        }

        // propertyOrdering is Gemini's substitute for key order, and it must be set before the
        // children are walked so the names are still readable here.
        if (obj["properties"] is JsonObject properties)
        {
            var ordering = new JsonArray();
            foreach (var property in properties) ordering.Add(property.Key);
            obj["propertyOrdering"] = ordering;
        }

        foreach (var child in obj.ToList()) ToGeminiDialect(child.Value);
    }
}
