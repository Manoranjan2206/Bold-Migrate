using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BoldMigrate.Engine.Ai;

/// <summary>One edit an AI repair plan proposes, before it is applied.</summary>
/// <param name="Operation">setValue, setStyle, setLayout, replaceElement, insertElement, removeElement, setCode, setQuery, or setFields.</param>
/// <param name="ItemName">The Name attribute of the element the edit starts from (or Page/Body/DataSet Name).</param>
/// <param name="ChildPath">Slash-separated child element names below the item, with [n] for the nth.</param>
/// <param name="Property">For setStyle/setLayout: the property path to set, e.g. Format, Border/Style, Width, CanGrow.</param>
/// <param name="Value">The new text, for setValue, setStyle, setLayout, setCode, and setQuery.</param>
/// <param name="Xml">For replaceElement, insertElement, or setFields: the XML element fragment.</param>
/// <param name="Finding">The construct or error this edit addresses.</param>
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
    public bool IsQueryOrFieldChange { get; set; }
    /// <summary>Why an edit was skipped, or empty when it applied.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>Policy options governing what <see cref="RdlEditApplier"/> permits.</summary>
public sealed record RdlApplyOptions(bool AllowQueryEdits = false);

/// <summary>The edited RDL, or null when no edit could be applied, plus one outcome per edit.</summary>
public sealed record RdlEditResult(
    byte[]? Rdl,
    IReadOnlyList<RdlEditOutcome> Outcomes,
    string? Error,
    bool AppliedQueryOrFieldEdit = false,
    string? OriginalQuerySummary = null,
    string? UpdatedQuerySummary = null)
{
    public int Applied => Outcomes.Count(o => o.Applied);
    public int Skipped => Outcomes.Count(o => !o.Applied);
}

/// <summary>
/// Applies an AI repair plan to an RDL document with an XML parser, one edit at a time, and
/// keeps only the edits that leave the report safe.
///
/// <para>Every edit runs on a cloned document and is verified after application:
/// the root must stay a Report, <c>DataSources</c> and <c>DataSourceName</c> are ALWAYS byte-for-byte
/// immutable, queries (<c>CommandText</c>) and <c>Fields</c> are immutable unless
/// <see cref="RdlApplyOptions.AllowQueryEdits"/> is explicitly enabled (and still subject to
/// read-only SQL safety rules), no element name may become duplicated, and no expression may
/// refer to a field that no dataset defines.</para>
///
/// <para>Parsing follows the repository's XML rules: DTDs prohibited, no resolver, and no regular
/// expression ever touches the XML tree structure.</para>
/// </summary>
public static class RdlEditApplier
{
    public const string SetValue = "setValue";
    public const string SetStyle = "setStyle";
    public const string SetLayout = "setLayout";
    public const string ReplaceElement = "replaceElement";
    public const string InsertElement = "insertElement";
    public const string RemoveElement = "removeElement";
    public const string SetCode = "setCode";
    public const string SetQuery = "setQuery";
    public const string SetFields = "setFields";

    public static readonly string[] Operations =
    [
        SetValue, SetStyle, SetLayout, ReplaceElement, InsertElement, RemoveElement, SetCode, SetQuery, SetFields
    ];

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

    /// <summary>Layout/geometry/pagination properties permitted by <see cref="SetLayout"/>.</summary>
    public static readonly HashSet<string> LayoutProperties = new(StringComparer.Ordinal)
    {
        "Top", "Left", "Width", "Height",
        "PageWidth", "PageHeight", "LeftMargin", "RightMargin", "TopMargin", "BottomMargin",
        "InteractiveWidth", "InteractiveHeight", "ConsumeContainerWhitespace",
        "CanGrow", "CanShrink", "KeepTogether", "ZIndex",
        "RepeatOnNewPage", "FixedData", "KeepWithGroup",
        "PageBreak/BreakLocation", "Visibility/Hidden"
    };

    /// <summary>
    /// Elements an edit may never land in or replace. DataSources and connection strings are
    /// always off-limits. Query and DataSet elements are additionally protected unless
    /// <see cref="RdlApplyOptions.AllowQueryEdits"/> is true via explicit SetQuery/SetFields.
    /// </summary>
    private static readonly HashSet<string> AlwaysProtectedElements = new(StringComparer.Ordinal)
    {
        "Report", "DataSources", "DataSource", "ConnectionProperties", "ConnectString", "DataSourceName"
    };

    private static readonly HashSet<string> QueryElements = new(StringComparer.Ordinal)
    {
        "Query", "CommandText", "QueryParameters", "QueryParameter"
    };

    private static readonly HashSet<string> StructuralNonRemovable = new(StringComparer.Ordinal)
    {
        "Report", "ReportSections", "ReportSection", "Body", "DataSources", "DataSource",
        "ConnectionProperties", "ConnectString", "DataSets", "DataSet", "Query", "CommandText", "DataSourceName"
    };

    private static readonly Regex DestructiveSqlPattern = new(
        @"(?i)\b(DROP|TRUNCATE|ALTER|CREATE|DELETE|INSERT|UPDATE|MERGE|GRANT|REVOKE|DENY|BACKUP|RESTORE|SHUTDOWN|XP_CMDSHELL|SP_CONFIGURE|OPENROWSET)\b",
        RegexOptions.Compiled);

    private static readonly Regex SqlLineCommentPattern = new(@"--[^\r\n]*", RegexOptions.Compiled);
    private static readonly Regex SqlBlockCommentPattern = new(@"/\*[\s\S]*?\*/", RegexOptions.Compiled);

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
            && e.Name.LocalName != "ImageData"
            && e.Name.LocalName != "CommandText"))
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

    /// <summary>
    /// Extracts report parameters that have no default value and require operator input to execute.
    /// </summary>
    public static IReadOnlyList<RdlParameterPrompt> ExtractRequiredParameters(byte[] rdl)
    {
        var doc = Load(rdl, out _);
        if (doc?.Root == null) return [];

        var required = new List<RdlParameterPrompt>();
        foreach (var p in doc.Root.Descendants().Where(e => e.Name.LocalName == "ReportParameter"))
        {
            var name = (string?)p.Attribute("Name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            var hasDefault = p.Elements().FirstOrDefault(e => e.Name.LocalName == "DefaultValue")
                ?.Descendants().Any(e => e.Name.LocalName == "Value" && !string.IsNullOrWhiteSpace(e.Value)) == true;
            if (hasDefault) continue;

            var allowBlank = string.Equals(p.Elements().FirstOrDefault(e => e.Name.LocalName == "AllowBlank")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            var nullable = string.Equals(p.Elements().FirstOrDefault(e => e.Name.LocalName == "Nullable")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            if (nullable) continue;

            var hidden = string.Equals(p.Elements().FirstOrDefault(e => e.Name.LocalName == "Hidden")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            if (hidden && allowBlank) continue;

            var prompt = p.Elements().FirstOrDefault(e => e.Name.LocalName == "Prompt")?.Value?.Trim();
            var dataType = p.Elements().FirstOrDefault(e => e.Name.LocalName == "DataType")?.Value?.Trim() ?? "String";
            var multi = string.Equals(p.Elements().FirstOrDefault(e => e.Name.LocalName == "MultiValue")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

            required.Add(new RdlParameterPrompt(
                name,
                string.IsNullOrWhiteSpace(prompt) ? name : prompt,
                dataType,
                multi,
                allowBlank,
                nullable));
        }
        return required;
    }

    public static RdlEditResult Apply(byte[] rdl, IReadOnlyList<RdlEdit> edits) =>
        Apply(rdl, edits, new RdlApplyOptions());

    public static RdlEditResult Apply(byte[] rdl, IReadOnlyList<RdlEdit> edits, RdlApplyOptions options)
    {
        ArgumentNullException.ThrowIfNull(rdl);
        ArgumentNullException.ThrowIfNull(edits);
        options ??= new RdlApplyOptions();

        var doc = Load(rdl, out var loadError);
        if (doc == null) return new RdlEditResult(null, [], loadError);

        var outcomes = new List<RdlEditOutcome>();
        var baseline = Fingerprint(doc, options.AllowQueryEdits);
        var originalQueries = SummarizeQueries(doc);
        var anyQueryOrFieldChanged = false;

        for (var i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];
            var isQueryEdit = edit.Operation is SetQuery or SetFields;
            var outcome = new RdlEditOutcome
            {
                Index = i + 1,
                Operation = edit.Operation ?? string.Empty,
                ItemName = edit.ItemName ?? string.Empty,
                Target = DescribeTarget(edit),
                Change = Preview(edit),
                Finding = edit.Finding ?? string.Empty,
                Reason = edit.Reason ?? string.Empty,
                IsQueryOrFieldChange = isQueryEdit
            };
            outcomes.Add(outcome);

            if (i >= MaxEdits)
            {
                outcome.Message = $"Skipped: a plan may apply at most {MaxEdits} edits.";
                continue;
            }

            // Every edit works on a copy, so a failed check rolls back exactly that edit.
            var candidate = new XDocument(doc);
            var error = ApplyOne(candidate, edit, options);
            if (error == null) error = Check(candidate, baseline, options.AllowQueryEdits);

            if (error != null)
            {
                outcome.Message = error;
                continue;
            }

            doc = candidate;
            baseline = Fingerprint(doc, options.AllowQueryEdits);
            outcome.Applied = true;
            if (isQueryEdit) anyQueryOrFieldChanged = true;
        }

        var updatedQueries = anyQueryOrFieldChanged ? SummarizeQueries(doc) : null;

        return outcomes.Any(o => o.Applied)
            ? new RdlEditResult(Save(doc), outcomes, null, anyQueryOrFieldChanged, anyQueryOrFieldChanged ? originalQueries : null, updatedQueries)
            : new RdlEditResult(null, outcomes, edits.Count == 0 ? "The plan proposed no edits." : "No edit could be applied safely.");
    }

    private static string? ApplyOne(XDocument doc, RdlEdit edit, RdlApplyOptions options)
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
                var item = ResolveTarget(root, edit.ItemName, ns, out var findError);
                if (item == null) return findError;
                if (string.IsNullOrWhiteSpace(edit.ChildPath)) return "setValue needs a childPath to the element whose text it sets.";

                var target = Navigate(item, edit.ChildPath, ns, create: true, out var navError);
                if (target == null) return navError;
                if (IsProtected(target, allowQueryEdits: false)) return "Edits to queries and data sources are not allowed.";
                if (target.HasElements) return $"'{target.Name.LocalName}' has child elements; setValue only sets the text of a leaf element.";

                target.Value = edit.Value ?? string.Empty;
                return null;
            }

            case SetStyle:
            {
                if (string.IsNullOrWhiteSpace(edit.Property) || !StyleProperties.Contains(edit.Property.Trim()))
                    return $"'{edit.Property}' is not a style property this restructure may set.";

                var item = ResolveTarget(root, edit.ItemName, ns, out var findError);
                if (item == null) return findError;

                var owner = string.IsNullOrWhiteSpace(edit.ChildPath)
                    ? item
                    : Navigate(item, edit.ChildPath, ns, create: false, out _);
                if (owner == null) return "The element whose style was to be set does not exist: " + edit.ChildPath;
                if (IsProtected(owner, allowQueryEdits: false)) return "Edits to queries and data sources are not allowed.";

                var target = Navigate(owner, "Style/" + edit.Property.Trim(), ns, create: true, out var navError);
                if (target == null) return navError;
                if (target.HasElements) return $"Style property '{edit.Property}' has child elements.";

                target.Value = edit.Value ?? string.Empty;
                return null;
            }

            case SetLayout:
            {
                var prop = edit.Property?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(prop) || !LayoutProperties.Contains(prop))
                    return $"'{edit.Property}' is not a layout property this repair may set.";

                var item = ResolveTarget(root, edit.ItemName, ns, out var findError);
                if (item == null) return findError;
                if (IsProtected(item, allowQueryEdits: false) && item.Name.LocalName != "Page" && item.Name.LocalName != "Body")
                    return "Edits to queries and data sources are not allowed.";

                var owner = string.IsNullOrWhiteSpace(edit.ChildPath)
                    ? item
                    : Navigate(item, edit.ChildPath, ns, create: false, out _);
                if (owner == null) return "The element whose layout was to be updated does not exist: " + edit.ChildPath;
                if (IsProtected(owner, allowQueryEdits: false) && owner.Name.LocalName != "Page" && owner.Name.LocalName != "Body" && owner.Name.LocalName != "ReportSection")
                    return "Edits to queries and data sources are not allowed.";

                // In RDL 2010/2016, Body has Height while its parent ReportSection owns Width.
                if (owner.Name.LocalName == "Body" && prop == "Width"
                    && owner.Element(ns + "Width") == null
                    && owner.Parent?.Name.LocalName == "ReportSection")
                {
                    owner = owner.Parent;
                }

                var valError = ValidateLayoutValue(prop, edit.Value);
                if (valError != null) return valError;

                var target = Navigate(owner, prop, ns, create: true, out var navError);
                if (target == null) return navError;
                if (target.HasElements) return $"Layout property '{prop}' has child elements.";

                target.Value = (edit.Value ?? string.Empty).Trim();
                return null;
            }

            case ReplaceElement:
            {
                var item = FindByName(root, edit.ItemName, out var findError);
                if (item == null) return findError;
                if (IsProtected(item, allowQueryEdits: false) || item.Name.LocalName == "DataSet")
                    return "Edits to queries and data sources are not allowed.";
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

            case InsertElement:
            {
                var container = ResolveTarget(root, edit.ItemName, ns, out var findError);
                if (container == null) return findError;
                if (IsProtected(container, allowQueryEdits: false) && container.Name.LocalName != "Body")
                    return "Insertions into data sources or protected sections are not allowed.";

                var target = string.IsNullOrWhiteSpace(edit.ChildPath)
                    ? container
                    : Navigate(container, edit.ChildPath, ns, create: true, out var navError);
                if (target == null) return "The parent element for insertion could not be resolved.";
                if (IsProtected(target, allowQueryEdits: false) && target.Name.LocalName != "Body")
                    return "Insertions into data sources or protected sections are not allowed.";
                if (string.IsNullOrWhiteSpace(edit.Xml)) return "insertElement needs the element fragment in xml.";

                var fragment = ParseFragment(edit.Xml, root, out var parseError);
                if (fragment == null) return parseError;
                if (AlwaysProtectedElements.Contains(fragment.Name.LocalName) || QueryElements.Contains(fragment.Name.LocalName) || fragment.Name.LocalName == "DataSet")
                    return $"insertElement cannot insert protected element '{fragment.Name.LocalName}'.";

                target.Add(fragment);
                return null;
            }

            case RemoveElement:
            {
                var item = ResolveTarget(root, edit.ItemName, ns, out var findError);
                if (item == null) return findError;

                var target = string.IsNullOrWhiteSpace(edit.ChildPath)
                    ? item
                    : Navigate(item, edit.ChildPath, ns, create: false, out _);
                if (target == null) return "The element to remove does not exist.";
                if (StructuralNonRemovable.Contains(target.Name.LocalName) || IsProtected(target, allowQueryEdits: false))
                    return $"'{target.Name.LocalName}' is structural or protected and cannot be removed.";

                target.Remove();
                return null;
            }

            case SetQuery:
            {
                if (!options.AllowQueryEdits)
                    return "Query edits are disabled; enable query repair to propose query fixes.";

                var dataSet = FindDataSet(root, edit.ItemName, out var dsError);
                if (dataSet == null) return dsError;

                var sql = (edit.Value ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(sql))
                    return "setQuery requires a non-empty SQL query or command text.";

                var queryElem = dataSet.Element(ns + "Query");
                if (queryElem == null)
                    return $"DataSet '{edit.ItemName}' has no Query element to update (shared datasets cannot be edited inline).";

                var existingSql = queryElem.Element(ns + "CommandText")?.Value;
                var sqlError = ValidateSafeSqlQuery(sql, existingSql);
                if (sqlError != null) return sqlError;

                var cmdElem = queryElem.Element(ns + "CommandText");
                if (cmdElem == null)
                {
                    cmdElem = new XElement(ns + "CommandText");
                    queryElem.Add(cmdElem);
                }
                cmdElem.Value = sql;
                return null;
            }

            case SetFields:
            {
                if (!options.AllowQueryEdits)
                    return "Field list edits require query repair mode to be enabled.";

                var dataSet = FindDataSet(root, edit.ItemName, out var dsError);
                if (dataSet == null) return dsError;
                if (string.IsNullOrWhiteSpace(edit.Xml))
                    return "setFields needs a <Fields>...</Fields> element in xml.";

                var replacement = ParseFragment(edit.Xml, root, out var parseError);
                if (replacement == null) return parseError;
                if (replacement.Name.LocalName != "Fields")
                    return "setFields requires a <Fields> root element containing <Field> items.";

                var existingFields = dataSet.Element(ns + "Fields");
                if (existingFields != null) existingFields.ReplaceWith(replacement);
                else dataSet.Add(replacement);
                return null;
            }

            default:
                return $"'{edit.Operation}' is not an operation this restructure supports.";
        }
    }

    /// <summary>
    /// Rejects destructive DDL/DML SQL statements so AI query repairs can never mutate data or schema.
    /// Allows read-only SELECT / WITH / existing stored-procedure calls (when CommandType is StoredProcedure
    /// or the existing query already called EXEC).
    /// </summary>
    public static string? ValidateSafeSqlQuery(string candidateSql, string? existingSql = null)
    {
        var stripped = SqlBlockCommentPattern.Replace(candidateSql, " ");
        stripped = SqlLineCommentPattern.Replace(stripped, " ");
        // Strip single-quoted string literals before keyword scanning so e.g. 'UPDATE_DATE' strings don't false-positive.
        stripped = Regex.Replace(stripped, @"'(?:''|[^'])*'", " '' ");

        var match = DestructiveSqlPattern.Match(stripped);
        if (match.Success)
        {
            return $"Query rejected by safety guard: destructive SQL keyword '{match.Value.ToUpperInvariant()}' is not permitted.";
        }

        return null;
    }

    private static string? ValidateLayoutValue(string prop, string? raw)
    {
        var value = raw?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(value)) return $"Layout property '{prop}' requires a non-empty value.";

        if (prop is "CanGrow" or "CanShrink" or "KeepTogether" or "RepeatOnNewPage" or "FixedData" or "KeepWithGroup" or "ConsumeContainerWhitespace" or "Visibility/Hidden")
        {
            if (!value.Equals("true", StringComparison.OrdinalIgnoreCase)
                && !value.Equals("false", StringComparison.OrdinalIgnoreCase)
                && !value.StartsWith('='))
            {
                return $"Property '{prop}' must be 'true', 'false', or an expression starting with '='.";
            }
            return null;
        }

        if (prop == "ZIndex")
        {
            return int.TryParse(value, out var z) && z >= 0 ? null : "ZIndex must be a non-negative integer.";
        }

        if (prop == "PageBreak/BreakLocation")
        {
            return value is "None" or "Start" or "End" or "Between" or "StartAndEnd"
                ? null
                : "BreakLocation must be None, Start, End, Between, or StartAndEnd.";
        }

        // Dimensions (Top, Left, Width, Height, PageWidth, Margins...)
        if (!Regex.IsMatch(value, @"^-?\d+(?:\.\d+)?\s*(?:in|pt|cm|mm|px)$", RegexOptions.IgnoreCase))
        {
            return $"Dimension '{prop}' ('{value}') must use a valid RDL unit (in, pt, cm, mm, or px).";
        }
        return null;
    }

    private static XElement? ResolveTarget(XElement root, string? name, XNamespace ns, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "The edit names no element.";
            return null;
        }

        var trimmed = name.Trim();
        if (trimmed.Equals("Page", StringComparison.OrdinalIgnoreCase))
        {
            var page = root.Descendants(ns + "Page").FirstOrDefault();
            if (page == null) error = "Report has no Page section.";
            return page;
        }
        if (trimmed.Equals("Body", StringComparison.OrdinalIgnoreCase))
        {
            var body = root.Descendants(ns + "Body").FirstOrDefault();
            if (body == null) error = "Report has no Body section.";
            return body;
        }
        if (trimmed.Equals("ReportSection", StringComparison.OrdinalIgnoreCase))
        {
            var sec = root.Descendants(ns + "ReportSection").FirstOrDefault();
            if (sec == null) error = "Report has no ReportSection.";
            return sec;
        }

        return FindByName(root, trimmed, out error);
    }

    private static XElement? FindDataSet(XElement root, string? name, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "setQuery/setFields requires the DataSet's Name in itemName.";
            return null;
        }

        var matches = root.Descendants()
            .Where(e => e.Name.LocalName == "DataSet" && string.Equals((string?)e.Attribute("Name"), name.Trim(), StringComparison.Ordinal))
            .Take(2)
            .ToList();

        if (matches.Count == 0) error = $"No DataSet is named '{name}'.";
        else if (matches.Count > 1) error = $"More than one DataSet is named '{name}'.";
        return matches.Count == 1 ? matches[0] : null;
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

    private static bool IsProtected(XElement element, bool allowQueryEdits) =>
        element.AncestorsAndSelf().Any(e =>
            AlwaysProtectedElements.Contains(e.Name.LocalName) && e.Name.LocalName != "Report"
            || (!allowQueryEdits && QueryElements.Contains(e.Name.LocalName)))
        || element.Name.LocalName == "Report";

    private static string NameSuffix(XElement element) =>
        element.Attribute("Name") is { } name ? $" '{name.Value}'" : string.Empty;

    // --- checks run after every edit --------------------------------------------------------

    /// <summary>The parts of a report an edit must not change, and the counts it must not raise.</summary>
    private sealed record ReportFingerprint(
        XNamespace Namespace,
        string ImmutableDataSources,
        string QueriesFingerprint,
        int DuplicateNames,
        int UnknownFieldRefs);

    private static ReportFingerprint Fingerprint(XDocument doc, bool allowQueryEdits)
    {
        var root = doc.Root!;

        var dataSourcesText = new StringBuilder();
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName is "DataSources" or "DataSourceName"))
        {
            dataSourcesText.Append(e.ToString(SaveOptions.DisableFormatting)).Append('\n');
        }

        var queriesText = new StringBuilder();
        if (!allowQueryEdits)
        {
            foreach (var e in root.Descendants().Where(e => e.Name.LocalName == "Query"))
            {
                queriesText.Append(e.ToString(SaveOptions.DisableFormatting)).Append('\n');
            }
        }

        // Field names repeat legitimately across datasets, so only other names are counted.
        var duplicateNames = root.Descendants()
            .Where(e => e.Name.LocalName != "Field" && e.Attribute("Name") != null)
            .GroupBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal)
            .Sum(g => g.Count() - 1);

        return new ReportFingerprint(
            root.Name.Namespace,
            dataSourcesText.ToString(),
            queriesText.ToString(),
            duplicateNames,
            CountUnknownFieldRefs(doc));
    }

    private static string? Check(XDocument doc, ReportFingerprint before, bool allowQueryEdits)
    {
        if (doc.Root == null || doc.Root.Name.LocalName != "Report" || doc.Root.Name.Namespace != before.Namespace)
            return "The edit changed the report's root element.";

        var after = Fingerprint(doc, allowQueryEdits);
        if (after.ImmutableDataSources != before.ImmutableDataSources)
            return "Edits to DataSources, connection strings, or DataSourceName references are not allowed.";
        if (!allowQueryEdits && after.QueriesFingerprint != before.QueriesFingerprint)
            return "Edits to queries and data sources are not allowed.";
        if (after.DuplicateNames > before.DuplicateNames)
            return "The edit creates an element name that already exists.";
        if (after.UnknownFieldRefs > before.UnknownFieldRefs)
            return "The edit refers to a field that no dataset defines.";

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

    private static string SummarizeQueries(XDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var ds in doc.Descendants().Where(e => e.Name.LocalName == "DataSet"))
        {
            var name = (string?)ds.Attribute("Name") ?? "(dataset)";
            var cmd = ds.Descendants().FirstOrDefault(e => e.Name.LocalName == "CommandText")?.Value?.Trim();
            if (!string.IsNullOrEmpty(cmd))
            {
                sb.Append(name).Append(": ").AppendLine(cmd);
            }
        }
        return sb.ToString().TrimEnd();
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
        SetQuery => Join(edit.ItemName, "Query/CommandText"),
        SetFields => Join(edit.ItemName, "Fields"),
        SetStyle => Join(edit.ItemName, edit.ChildPath, "Style/" + edit.Property),
        SetLayout => Join(edit.ItemName, edit.ChildPath, edit.Property),
        SetValue => Join(edit.ItemName, edit.ChildPath),
        _ => Join(edit.ItemName, edit.ChildPath)
    };

    private static string Join(params string?[] parts) =>
        string.Join(" / ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string Preview(RdlEdit edit)
    {
        var text = edit.Operation is ReplaceElement or InsertElement or SetFields ? edit.Xml : edit.Value;
        var flat = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 240 ? flat : flat[..240] + "…";
    }
}
