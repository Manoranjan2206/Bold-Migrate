using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BoldMigrate.Engine.Ai;

/// <summary>One edit an AI restructure plan proposes, before it is applied.</summary>
/// <param name="Operation">setValue, setStyle, replaceElement or setCode.</param>
/// <param name="ItemName">The Name attribute of the element the edit starts from. Empty for setCode.</param>
/// <param name="ChildPath">Slash-separated child element names below the item, with [n] for the nth.</param>
/// <param name="Property">For setStyle: the Style child to set, e.g. Format or Border/Style.</param>
/// <param name="Value">The new text, for setValue, setStyle and setCode.</param>
/// <param name="Xml">For replaceElement: the whole replacement element.</param>
/// <param name="Finding">The construct of the fidelity finding this edit addresses.</param>
/// <param name="Reason">The model's one-sentence reason.</param>
public sealed record RdlEdit(
    string Operation,
    string ItemName,
    string ChildPath,
    string Property,
    string Value,
    string Xml,
    string Finding,
    string Reason);

/// <summary>What happened to one edit.</summary>
public sealed class RdlEditOutcome
{
    public int Index { get; init; }
    public string Operation { get; init; } = string.Empty;
    public string ItemName { get; init; } = string.Empty;
    /// <summary>A readable description of the target: item, path and property.</summary>
    public string Target { get; init; } = string.Empty;
    /// <summary>A one-line preview of the new content.</summary>
    public string Change { get; init; } = string.Empty;
    public string Finding { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public bool Applied { get; set; }
    /// <summary>Why an edit was skipped, or empty when it applied.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>The edited RDL, or null when no edit could be applied, plus one outcome per edit.</summary>
public sealed record RdlEditResult(byte[]? Rdl, IReadOnlyList<RdlEditOutcome> Outcomes, string? Error)
{
    public int Applied => Outcomes.Count(o => o.Applied);
    public int Skipped => Outcomes.Count(o => !o.Applied);
}

/// <summary>
/// Applies an AI restructure plan to an RDL document with an XML parser, one edit at a time, and
/// keeps only the edits that leave the report safe.
///
/// <para>The model never writes the RDL. It proposes edits aimed at elements by their
/// <c>Name</c> attribute, and every edit is applied to a copy of the document and then checked:
/// the root must still be a Report, queries and data sources must be byte-for-byte unchanged, no
/// element name may be duplicated that was not already, and no expression may refer to a field
/// that no dataset defines. An edit that fails any check is rolled back and recorded as skipped
/// with the reason, and the next edit starts from the last good document. So a plan with one bad
/// edit still delivers its good ones, and a plan that is all bad changes nothing.</para>
///
/// <para>Parsing follows the repository's XML rules: DTDs prohibited, no resolver, and no regular
/// expression ever touches the document.</para>
/// </summary>
public static class RdlEditApplier
{
    public const string SetValue = "setValue";
    public const string SetStyle = "setStyle";
    public const string ReplaceElement = "replaceElement";
    public const string SetCode = "setCode";

    public static readonly string[] Operations = [SetValue, SetStyle, ReplaceElement, SetCode];

    /// <summary>Text the outbound copy uses in place of connection strings; never allowed back in.</summary>
    public const string WithheldMarker = "[connection string withheld]";

    /// <summary>Text the outbound copy uses in place of embedded base64 image payloads.</summary>
    public const string WithheldImageMarker = "[image data withheld]";

    /// <summary>Marker inserted when an oversized leaf expression is abbreviated in the prompt.</summary>
    public const string WithheldTruncatedPrefix = "[truncated ";

    /// <summary>Style properties an edit may set. Anything else is refused rather than guessed at.</summary>
    public static readonly HashSet<string> StyleProperties = new(StringComparer.Ordinal)
    {
        "BackgroundColor", "BackgroundGradientType", "BackgroundGradientEndColor",
        "Color", "FontFamily", "FontSize", "FontStyle", "FontWeight", "Format", "TextDecoration",
        "TextAlign", "VerticalAlign", "PaddingLeft", "PaddingRight", "PaddingTop", "PaddingBottom",
        "LineHeight", "Direction", "WritingMode", "Language", "Calendar", "NumeralLanguage",
        "NumeralVariant", "UnicodeBiDi", "TextEffect", "ShadowColor", "ShadowOffset",
        "Border/Color", "Border/Style", "Border/Width",
        "TopBorder/Color", "TopBorder/Style", "TopBorder/Width",
        "BottomBorder/Color", "BottomBorder/Style", "BottomBorder/Width",
        "LeftBorder/Color", "LeftBorder/Style", "LeftBorder/Width",
        "RightBorder/Color", "RightBorder/Style", "RightBorder/Width"
    };

    /// <summary>
    /// Elements an edit may never land in or replace. Queries and data sources decide what data the
    /// report reads and where from; that is not a layout question, and an AI has no business
    /// changing it.
    /// </summary>
    private static readonly HashSet<string> ProtectedElements = new(StringComparer.Ordinal)
    {
        "Report", "DataSources", "DataSource", "ConnectionProperties", "ConnectString", "Query",
        "CommandText", "QueryParameters", "QueryParameter", "DataSourceName"
    };

    public const int MaxEdits = 60;

    public static XmlReaderSettings SafeReaderSettings(ConformanceLevel level = ConformanceLevel.Document) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        ConformanceLevel = level,
        IgnoreProcessingInstructions = true
    };

    /// <summary>Parses RDL safely, or returns null with the reason.</summary>
    public static XDocument? Load(byte[] rdl, out string? error)
    {
        error = null;
        try
        {
            using var stream = new MemoryStream(rdl);
            using var reader = XmlReader.Create(stream, SafeReaderSettings());
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (doc.Root == null || doc.Root.Name.LocalName != "Report")
            {
                error = "The document is not an RDL report.";
                return null;
            }
            return doc;
        }
        catch (XmlException ex)
        {
            error = "The RDL could not be parsed: " + ex.Message;
            return null;
        }
    }

    public static byte[] Save(XDocument doc)
    {
        using var ms = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = doc.Declaration == null
        };
        using (var writer = XmlWriter.Create(ms, settings))
        {
            doc.Save(writer);
        }
        return ms.ToArray();
    }

    /// <summary>
    /// The copy of the report sent to a provider: connection strings and embedded base64 image
    /// data withheld, everything else as staged. The returned text is for the prompt only and is
    /// never written back.
    /// </summary>
    public static string ToOutboundText(XDocument doc)
    {
        var copy = new XDocument(doc);
        foreach (var connect in copy.Descendants().Where(e => e.Name.LocalName == "ConnectString"))
        {
            connect.Value = WithheldMarker;
        }
        foreach (var imageData in copy.Descendants().Where(e => e.Name.LocalName == "ImageData"))
        {
            if (!string.IsNullOrWhiteSpace(imageData.Value))
            {
                imageData.Value = WithheldImageMarker;
            }
        }
        // Abbreviate huge generated leaf expressions (e.g., repeated Crystal IIf lookup tables)
        // so oversized formulas don't exhaust LLM context windows, while keeping <Code> intact.
        const int maxLeafChars = 1200;
        foreach (var leaf in copy.Descendants().Where(e =>
            !e.HasElements
            && e.Name.LocalName != "Code"
            && e.Name.LocalName != "ConnectString"
            && e.Name.LocalName != "ImageData"))
        {
            var text = leaf.Value;
            if (text.Length > maxLeafChars)
            {
                var omitted = text.Length - 800;
                leaf.Value = string.Concat(
                    text.AsSpan(0, 600),
                    $" {WithheldTruncatedPrefix}{omitted} of {text.Length} chars] ",
                    text.AsSpan(text.Length - 200));
            }
        }
        foreach (var ws in copy.Descendants()
            .Where(e => e.HasElements)
            .SelectMany(e => e.Nodes().OfType<XText>())
            .Where(t => string.IsNullOrWhiteSpace(t.Value))
            .ToList())
        {
            ws.Remove();
        }
        return Encoding.UTF8.GetString(Save(copy));
    }

    /// <summary>Every field name defined by any dataset, for the prompt and the reference check.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> DataSetFields(XDocument doc)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var dataSet in doc.Descendants().Where(e => e.Name.LocalName == "DataSet"))
        {
            var name = (string?)dataSet.Attribute("Name") ?? "(unnamed)";
            result[name] = dataSet.Descendants()
                .Where(e => e.Name.LocalName == "Field")
                .Select(e => (string?)e.Attribute("Name"))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        return result;
    }

    public static RdlEditResult Apply(byte[] rdl, IReadOnlyList<RdlEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(rdl);
        ArgumentNullException.ThrowIfNull(edits);

        var doc = Load(rdl, out var loadError);
        if (doc == null) return new RdlEditResult(null, [], loadError);

        var outcomes = new List<RdlEditOutcome>();
        var baseline = Fingerprint(doc);

        for (var i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];
            var outcome = new RdlEditOutcome
            {
                Index = i + 1,
                Operation = edit.Operation ?? string.Empty,
                ItemName = edit.ItemName ?? string.Empty,
                Target = DescribeTarget(edit),
                Change = Preview(edit),
                Finding = edit.Finding ?? string.Empty,
                Reason = edit.Reason ?? string.Empty
            };
            outcomes.Add(outcome);

            if (i >= MaxEdits)
            {
                outcome.Message = $"Skipped: a plan may apply at most {MaxEdits} edits.";
                continue;
            }

            // Every edit works on a copy, so a failed check rolls back exactly that edit.
            var candidate = new XDocument(doc);
            var error = ApplyOne(candidate, edit);
            if (error == null) error = Check(candidate, baseline);

            if (error != null)
            {
                outcome.Message = error;
                continue;
            }

            doc = candidate;
            baseline = Fingerprint(doc);
            outcome.Applied = true;
        }

        return outcomes.Any(o => o.Applied)
            ? new RdlEditResult(Save(doc), outcomes, null)
            : new RdlEditResult(null, outcomes, edits.Count == 0 ? "The plan proposed no edits." : "No edit could be applied safely.");
    }

    private static string? ApplyOne(XDocument doc, RdlEdit edit)
    {
        var root = doc.Root!;
        var ns = root.Name.Namespace;

        switch (edit.Operation)
        {
            case SetCode:
            {
                var code = root.Element(ns + "Code");
                if (code == null)
                {
                    code = new XElement(ns + "Code");
                    root.Add(code);
                }
                if (code.HasElements) return "The report's Code element has unexpected children.";
                code.Value = edit.Value ?? string.Empty;
                return null;
            }

            case SetValue:
            {
                var item = FindByName(root, edit.ItemName, out var findError);
                if (item == null) return findError;
                if (string.IsNullOrWhiteSpace(edit.ChildPath)) return "setValue needs a childPath to the element whose text it sets.";

                var target = Navigate(item, edit.ChildPath, ns, create: true, out var navError);
                if (target == null) return navError;
                if (IsProtected(target)) return "Edits to queries and data sources are not allowed.";
                if (target.HasElements) return $"'{target.Name.LocalName}' has child elements; setValue only sets the text of a leaf element.";

                target.Value = edit.Value ?? string.Empty;
                return null;
            }

            case SetStyle:
            {
                if (string.IsNullOrWhiteSpace(edit.Property) || !StyleProperties.Contains(edit.Property.Trim()))
                    return $"'{edit.Property}' is not a style property this restructure may set.";

                var item = FindByName(root, edit.ItemName, out var findError);
                if (item == null) return findError;

                var owner = string.IsNullOrWhiteSpace(edit.ChildPath)
                    ? item
                    : Navigate(item, edit.ChildPath, ns, create: false, out var ownerError);
                if (owner == null) return "The element whose style was to be set does not exist: " + edit.ChildPath;
                if (IsProtected(owner)) return "Edits to queries and data sources are not allowed.";

                var target = Navigate(owner, "Style/" + edit.Property.Trim(), ns, create: true, out var navError);
                if (target == null) return navError;
                if (target.HasElements) return $"Style property '{edit.Property}' has child elements.";

                target.Value = edit.Value ?? string.Empty;
                return null;
            }

            case ReplaceElement:
            {
                var item = FindByName(root, edit.ItemName, out var findError);
                if (item == null) return findError;
                if (IsProtected(item)) return "Edits to queries and data sources are not allowed.";
                if (string.IsNullOrWhiteSpace(edit.Xml)) return "replaceElement needs the replacement element in xml.";

                var replacement = ParseFragment(edit.Xml, root, out var parseError);
                if (replacement == null) return parseError;
                if (replacement.Name.LocalName != item.Name.LocalName)
                    return $"The replacement is a {replacement.Name.LocalName}, not a {item.Name.LocalName}; an element's type cannot change.";
                if (!string.Equals((string?)replacement.Attribute("Name"), edit.ItemName, StringComparison.Ordinal))
                    return "The replacement must keep the element's Name.";

                item.ReplaceWith(replacement);
                return null;
            }

            default:
                return $"'{edit.Operation}' is not an operation this restructure supports.";
        }
    }

    /// <summary>
    /// Parses one replacement element. Written without a namespace, as the prompt asks, so the
    /// parser context supplies the report's default namespace and its rd: prefix.
    /// </summary>
    private static XElement? ParseFragment(string xml, XElement root, out string? error)
    {
        error = null;
        try
        {
            var nameTable = new NameTable();
            var manager = new XmlNamespaceManager(nameTable);
            manager.AddNamespace(string.Empty, root.Name.NamespaceName);
            var rd = root.GetNamespaceOfPrefix("rd");
            if (rd != null) manager.AddNamespace("rd", rd.NamespaceName);

            var context = new XmlParserContext(nameTable, manager, null, XmlSpace.None);
            using var reader = XmlReader.Create(new StringReader(xml.Trim()), SafeReaderSettings(ConformanceLevel.Fragment), context);

            XElement? element = null;
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (element != null)
                    {
                        error = "The replacement must be exactly one element.";
                        return null;
                    }
                    // ReadFrom leaves the reader on the node after the element, so no Read() here.
                    element = (XElement)XNode.ReadFrom(reader);
                    continue;
                }

                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && !string.IsNullOrWhiteSpace(reader.Value))
                {
                    error = "The replacement has text outside its element.";
                    return null;
                }

                reader.Read();
            }

            if (element == null) error = "The replacement contains no element.";
            return element;
        }
        catch (XmlException ex)
        {
            error = "The replacement is not well-formed XML: " + ex.Message;
            return null;
        }
    }

    private static XElement? FindByName(XElement root, string? name, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "The edit names no element.";
            return null;
        }

        var matches = root.Descendants().Where(e => string.Equals((string?)e.Attribute("Name"), name, StringComparison.Ordinal)).Take(2).ToList();
        if (matches.Count == 0) error = $"No element is named '{name}'.";
        else if (matches.Count > 1) error = $"More than one element is named '{name}', so the edit is ambiguous.";
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// Walks a slash path of child element names, each optionally followed by [n] (1-based). A
    /// missing step is created only when <paramref name="create"/> is set and it would be the next
    /// sibling of its kind, so an edit cannot leave a hole.
    /// </summary>
    private static XElement? Navigate(XElement start, string path, XNamespace ns, bool create, out string? error)
    {
        error = null;
        var current = start;

        foreach (var raw in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseSegment(raw, out var local, out var index))
            {
                error = $"'{raw}' is not a valid path step.";
                return null;
            }

            var existing = current.Elements(ns + local).ToList();
            if (index < existing.Count)
            {
                current = existing[index];
            }
            else if (create && index == existing.Count)
            {
                var added = new XElement(ns + local);
                current.Add(added);
                current = added;
            }
            else
            {
                error = $"There is no {raw} under {current.Name.LocalName}" + NameSuffix(current) + ".";
                return null;
            }
        }

        return current;
    }

    private static bool TryParseSegment(string segment, out string local, out int index)
    {
        local = segment;
        index = 0;

        var bracket = segment.IndexOf('[');
        if (bracket >= 0)
        {
            if (!segment.EndsWith(']')) return false;
            if (!int.TryParse(segment.AsSpan(bracket + 1, segment.Length - bracket - 2), out var n) || n < 1 || n > 999) return false;
            index = n - 1;
            local = segment[..bracket];
        }

        if (local.Length == 0 || !char.IsLetter(local[0])) return false;
        foreach (var c in local)
        {
            if (!char.IsLetterOrDigit(c)) return false;
        }
        return true;
    }

    private static bool IsProtected(XElement element) =>
        element.AncestorsAndSelf().Any(e => ProtectedElements.Contains(e.Name.LocalName) && e.Name.LocalName != "Report")
        || element.Name.LocalName == "Report";

    private static string NameSuffix(XElement element) =>
        element.Attribute("Name") is { } name ? $" '{name.Value}'" : string.Empty;

    // --- checks run after every edit --------------------------------------------------------

    /// <summary>The parts of a report an edit must not change, and the counts it must not raise.</summary>
    private sealed record ReportFingerprint(
        XNamespace Namespace,
        string Protected,
        int DuplicateNames,
        int UnknownFieldRefs);

    private static ReportFingerprint Fingerprint(XDocument doc)
    {
        var root = doc.Root!;

        var protectedText = new StringBuilder();
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName is "DataSources" or "Query"))
        {
            protectedText.Append(e.ToString(SaveOptions.DisableFormatting)).Append('\n');
        }

        // Field names repeat legitimately across datasets, so only other names are counted.
        var duplicateNames = root.Descendants()
            .Where(e => e.Name.LocalName != "Field" && e.Attribute("Name") != null)
            .GroupBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal)
            .Sum(g => g.Count() - 1);

        return new ReportFingerprint(root.Name.Namespace, protectedText.ToString(), duplicateNames, CountUnknownFieldRefs(doc));
    }

    private static string? Check(XDocument doc, ReportFingerprint before)
    {
        if (doc.Root == null || doc.Root.Name.LocalName != "Report" || doc.Root.Name.Namespace != before.Namespace)
            return "The edit changed the report's root element.";

        var after = Fingerprint(doc);
        if (after.Protected != before.Protected) return "Edits to queries and data sources are not allowed.";
        if (after.DuplicateNames > before.DuplicateNames) return "The edit creates an element name that already exists.";
        if (after.UnknownFieldRefs > before.UnknownFieldRefs) return "The edit refers to a field that no dataset defines.";

        foreach (var text in doc.Root.DescendantNodes().OfType<XText>())
        {
            if (text.Value.Contains(WithheldMarker, StringComparison.Ordinal)
                || text.Value.Contains(WithheldImageMarker, StringComparison.Ordinal)
                || text.Value.Contains(WithheldTruncatedPrefix, StringComparison.Ordinal)
                || text.Value.Contains("[redacted]", StringComparison.Ordinal))
                return "The edit copied a withheld value into the report.";
        }

        return null;
    }

    /// <summary>
    /// Counts <c>Fields!Name</c> references in expressions that name a field no dataset defines.
    /// Reads expression text, never the XML structure, so this is string scanning of a value, not
    /// pattern matching over the document.
    /// </summary>
    public static int CountUnknownFieldRefs(XDocument doc)
    {
        var known = new HashSet<string>(
            doc.Descendants().Where(e => e.Name.LocalName == "Field")
                .Select(e => (string?)e.Attribute("Name") ?? string.Empty)
                .Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var unknown = 0;
        foreach (var element in doc.Descendants().Where(e => !e.HasElements))
        {
            var value = element.Value;
            if (value.Length == 0 || value[0] != '=') continue;

            var at = 0;
            while ((at = value.IndexOf("Fields!", at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                at += "Fields!".Length;
                var start = at;
                while (at < value.Length && (char.IsLetterOrDigit(value[at]) || value[at] == '_')) at++;
                if (at > start && !known.Contains(value[start..at])) unknown++;
            }
        }
        return unknown;
    }

    private static string DescribeTarget(RdlEdit edit) => edit.Operation switch
    {
        SetCode => "Report / Code",
        SetStyle => Join(edit.ItemName, edit.ChildPath, "Style/" + edit.Property),
        SetValue => Join(edit.ItemName, edit.ChildPath),
        _ => edit.ItemName ?? string.Empty
    };

    private static string Join(params string?[] parts) =>
        string.Join(" / ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string Preview(RdlEdit edit)
    {
        var text = edit.Operation == ReplaceElement ? edit.Xml : edit.Value;
        var flat = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 240 ? flat : flat[..240] + "…";
    }
}
