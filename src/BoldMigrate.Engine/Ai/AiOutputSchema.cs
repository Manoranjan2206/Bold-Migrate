using System.Text.Json.Nodes;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// The structured answer one kind of AI call is pinned to: its tool/schema name, a one-line
/// description, and the canonical JSON schema. Each provider asks for its own dialect of the same
/// schema, so a new kind of call needs a new instance of this and no provider changes.
/// </summary>
public sealed class AiOutputSchema
{
    private readonly Func<JsonObject> _canonical;

    public AiOutputSchema(string name, string description, Func<JsonObject> canonical)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(canonical);
        Name = name;
        Description = description ?? string.Empty;
        _canonical = canonical;
    }

    /// <summary>The visual comparison verdict, which every request uses unless it names another.</summary>
    public static readonly AiOutputSchema Verdict =
        new(AiVerdictSchema.ToolName, AiVerdictSchema.ToolDescription, AiVerdictSchema.Canonical);

    /// <summary>Anthropic's tool name and OpenAI's json_schema name.</summary>
    public string Name { get; }

    public string Description { get; }

    /// <summary>A fresh copy every call: the dialect converters edit the tree in place.</summary>
    public JsonObject Canonical() => _canonical();

    public JsonObject ForOpenAiStrict() => AiVerdictSchema.ToOpenAiStrict(_canonical());

    public JsonObject ForGemini() => AiVerdictSchema.ToGemini(_canonical());
}
