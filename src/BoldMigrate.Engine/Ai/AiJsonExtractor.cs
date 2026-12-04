using System.Text.Json;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Pulls the JSON object out of whatever a model actually returned.
///
/// Every provider here can be pinned to a schema, and most of the time that is enough. But all of
/// them occasionally wrap the payload in a ```json fence or a sentence of preamble, and a
/// truncated response arrives as a prefix of valid JSON. Rather than let a cosmetic wrapper read
/// as a provider failure, this scans for the first balanced object, respecting string literals and
/// escapes so a brace inside a report name does not end the scan early.
/// </summary>
public static class AiJsonExtractor
{
    /// <summary>
    /// Returns the first well-formed JSON object in <paramref name="text"/>, or null when there
    /// is none (including when the response was cut off mid-object).
    /// </summary>
    public static string? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var trimmed = StripFence(text.Trim());

        if (IsValidJsonObject(trimmed)) return trimmed;

        for (var start = trimmed.IndexOf('{'); start >= 0; start = trimmed.IndexOf('{', start + 1))
        {
            var end = FindBalancedEnd(trimmed, start);
            if (end < 0) break;

            var candidate = trimmed[start..(end + 1)];
            if (IsValidJsonObject(candidate)) return candidate;
        }

        return null;
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;

        var firstNewline = text.IndexOf('\n');
        if (firstNewline < 0) return text;

        var body = text[(firstNewline + 1)..];
        var closing = body.LastIndexOf("```", StringComparison.Ordinal);
        return (closing >= 0 ? body[..closing] : body).Trim();
    }

    private static int FindBalancedEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];

            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0) return i;
                    break;
            }
        }

        return -1;
    }

    private static bool IsValidJsonObject(string candidate)
    {
        if (candidate.Length == 0 || candidate[0] != '{') return false;
        try
        {
            using var doc = JsonDocument.Parse(candidate);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
