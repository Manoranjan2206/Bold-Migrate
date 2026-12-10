using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using BoldMigrate.Engine.Logging;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Options controlling outbound privacy masking before RDL, SQL, error logs, or visual context
/// are sent to an external BYOK AI provider from the Windows/container host.
/// </summary>
public sealed record AiMaskOptions(
    bool StrictMasking = true,
    bool MaskFieldAndParameterNames = true,
    bool MaskStaticTextLiterals = true);

/// <summary>
/// Reversible, deterministic privacy masker for AI requests and responses.
///
/// <para><b>Tier 1 (Always On):</b> Connection strings, passwords, tokens, base64 embedded images,
/// server/host names, database names, UNC/local paths, email addresses, and IP addresses are
/// stripped or replaced with stable tokens (<c>__HOST_01__</c>, <c>__DB_01__</c>, <c>__PATH_01__</c>,
/// <c>__IP_01__</c>, <c>__EMAIL_01__</c>) before leaving the host.</para>
///
/// <para><b>Tier 2 (Strict Masking):</b> Dataset field names (<c>__FLD_01__</c>), parameter names
/// (<c>__PRM_01__</c>), SQL string literals (<c>__SQLSTR_01__</c>), and static non-expression text
/// literals (<c>__LIT_01__</c>) are pseudonymized consistently across the RDL, dataset inventory,
/// error logs, and findings, then deterministically remapped back onto the real report before
/// <see cref="RdlEditApplier"/> applies any edit.</para>
/// </summary>
public sealed class AiMaskSession
{
    private static readonly Regex TokenPattern = new(@"__([A-Z]+)_(\d{2,})__", RegexOptions.Compiled);
    private static readonly Regex EmailPattern = new(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled);
    private static readonly Regex Ipv4Pattern = new(@"(?<!Version=)\b(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\b(?![.\d])", RegexOptions.Compiled);
    private static readonly Regex WinPathPattern = new(@"(?:[A-Za-z]:\\|\\\\[A-Za-z0-9_.\-]+\\)[^\s<>""'|?*]+", RegexOptions.Compiled);
    private static readonly Regex SqlStringLiteralPattern = new(@"N?'(?:''|[^'])*'", RegexOptions.Compiled);
    private static readonly Regex FieldBangPattern = new(@"Fields!([A-Za-z0-9_]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FieldParenPattern = new(@"Fields\s*\(\s*""([^""]+)""\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ParamBangPattern = new(@"Parameters!([A-Za-z0-9_]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ParamParenPattern = new(@"Parameters\s*\(\s*""([^""]+)""\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConnKeyValPattern = new(
        @"(?i)\b(?<key>Data\s+Source|Server|Address|Addr|Network\s+Address|Host|Initial\s+Catalog|Database|User\s+ID|UID|User|Username)\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)'|(?<val>[^;]+))",
        RegexOptions.Compiled);

    private readonly AiMaskOptions _options;
    private readonly Dictionary<string, string> _tokenToOriginal = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Prefix, string Original), string> _originalToToken = new();
    private readonly Dictionary<string, string> _fieldMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _paramMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string SensitiveValue, string Token)> _sensitiveLiterals = [];
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

    public AiMaskSession(AiMaskOptions? options = null)
    {
        _options = options ?? new AiMaskOptions();
    }

    public int MaskedTokenCount => _tokenToOriginal.Count;

    public IReadOnlyDictionary<string, string> TokenMap => _tokenToOriginal;

    /// <summary>
    /// Clones <paramref name="doc"/>, applies Tier 1 + optional Tier 2 masking, and returns both
    /// the sanitized outbound RDL XML text and the masked dataset field inventory.
    /// </summary>
    public (string OutboundRdl, IReadOnlyDictionary<string, IReadOnlyList<string>> MaskedDataSets) PrepareRdl(XDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var copy = new XDocument(doc);

        // 1. Always capture server/database/user values from ConnectString BEFORE blanking it,
        // so those host/db names are also masked if they show up in SQL errors or expressions.
        foreach (var connect in copy.Descendants().Where(e => e.Name.LocalName == "ConnectString"))
        {
            RegisterConnectionTokens(connect.Value);
            connect.Value = RdlEditApplier.WithheldMarker;
        }

        // 2. Always withhold embedded image payloads.
        foreach (var imageData in copy.Descendants().Where(e => e.Name.LocalName == "ImageData"))
        {
            if (!string.IsNullOrWhiteSpace(imageData.Value))
            {
                imageData.Value = RdlEditApplier.WithheldImageMarker;
            }
        }

        // 3. Register dataset fields & report parameters (Tier 2).
        if (_options.StrictMasking && _options.MaskFieldAndParameterNames)
        {
            foreach (var field in copy.Descendants().Where(e => e.Name.LocalName == "Field"))
            {
                var nameAttr = field.Attribute("Name");
                if (nameAttr != null && !string.IsNullOrWhiteSpace(nameAttr.Value))
                {
                    var token = GetOrCreateFieldToken(nameAttr.Value);
                    nameAttr.Value = token;
                }

                var dataField = field.Elements().FirstOrDefault(e => e.Name.LocalName == "DataField");
                if (dataField != null && !string.IsNullOrWhiteSpace(dataField.Value))
                {
                    var orig = dataField.Value.Trim();
                    dataField.Value = _fieldMap.TryGetValue(orig, out var fTok)
                        ? fTok
                        : RegisterToken("FLD", orig);
                }
            }

            foreach (var param in copy.Descendants().Where(e => e.Name.LocalName == "ReportParameter"))
            {
                var nameAttr = param.Attribute("Name");
                if (nameAttr != null && !string.IsNullOrWhiteSpace(nameAttr.Value))
                {
                    var token = GetOrCreateParamToken(nameAttr.Value);
                    nameAttr.Value = token;
                }
            }
        }

        // 4. Sanitize SQL CommandText (keep SQL keywords & structure intact; mask literals + Tier 1 leaks).
        foreach (var cmd in copy.Descendants().Where(e => e.Name.LocalName == "CommandText"))
        {
            if (!string.IsNullOrWhiteSpace(cmd.Value))
            {
                cmd.Value = MaskSqlText(cmd.Value);
            }
        }

        // 5. Abbreviate oversized leaf expressions (same ceiling as RdlEditApplier) and mask text leaves.
        const int maxLeafChars = 1200;
        foreach (var leaf in copy.Descendants().Where(e =>
                     !e.HasElements
                     && e.Name.LocalName != "ConnectString"
                     && e.Name.LocalName != "ImageData"
                     && e.Name.LocalName != "CommandText"))
        {
            var val = leaf.Value;
            if (string.IsNullOrEmpty(val)) continue;

            if (leaf.Name.LocalName != "Code" && val.Length > maxLeafChars)
            {
                var omitted = val.Length - 800;
                val = string.Concat(
                    val.AsSpan(0, 600),
                    $" {RdlEditApplier.WithheldTruncatedPrefix}{omitted} of {val.Length} chars] ",
                    val.AsSpan(val.Length - 200));
            }

            if (leaf.Name.LocalName == "Value")
            {
                leaf.Value = MaskRdlValueLeaf(val);
            }
            else if (val.StartsWith('='))
            {
                leaf.Value = MaskExpressionText(val);
            }
            else
            {
                leaf.Value = MaskTier1Text(val);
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

        var maskedDatasets = RdlEditApplier.DataSetFields(copy);
        var rawXml = Encoding.UTF8.GetString(RdlEditApplier.Save(copy));
        return (Redactor.RedactSecrets(rawXml), maskedDatasets);
    }

    /// <summary>
    /// Masks free-form text (errors, findings, render logs, operator prompt snippets) consistently
    /// with the active token map so error diagnostics match the masked RDL.
    /// </summary>
    public string MaskExternalText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var current = MaskTier1Text(text);

        if (_options.StrictMasking && _options.MaskFieldAndParameterNames)
        {
            current = MaskExpressionIdentifiers(current);
        }

        foreach (var (sensitive, token) in _sensitiveLiterals.OrderByDescending(x => x.SensitiveValue.Length))
        {
            if (sensitive.Length >= 3)
            {
                current = current.Replace(sensitive, token, StringComparison.Ordinal);
            }
        }

        return Redactor.RedactSecrets(current);
    }

    /// <summary>
    /// Restores every reversible mask token inside an AI-proposed <see cref="RdlEdit"/> back to
    /// its exact original value. Returns an error message if the AI emitted an unknown/corrupted token.
    /// </summary>
    public (RdlEdit Edit, string? Error) UnmaskEdit(RdlEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        var itemName = UnmaskPlain(edit.ItemName);
        var childPath = UnmaskPlain(edit.ChildPath);
        var property = UnmaskPlain(edit.Property);
        var value = UnmaskPlain(edit.Value);
        var xml = UnmaskXml(edit.Xml);
        var finding = UnmaskPlain(edit.Finding);
        var reason = UnmaskPlain(edit.Reason);

        var candidate = new RdlEdit(
            edit.Operation,
            itemName,
            childPath,
            property,
            value,
            xml,
            finding,
            reason);

        var residual = FindUnresolvedToken(itemName)
            ?? FindUnresolvedToken(childPath)
            ?? FindUnresolvedToken(value)
            ?? FindUnresolvedToken(xml);

        if (residual != null)
        {
            return (candidate, $"AI response referenced an unknown privacy mask token '{residual}' that could not be remapped.");
        }

        return (candidate, null);
    }

    public string UnmaskPlain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return TokenPattern.Replace(text, m =>
            _tokenToOriginal.TryGetValue(m.Value, out var orig) ? orig : m.Value);
    }

    public string UnmaskXml(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return string.Empty;
        return TokenPattern.Replace(xml, m =>
            _tokenToOriginal.TryGetValue(m.Value, out var orig)
                ? SecurityElement.Escape(orig) ?? orig
                : m.Value);
    }

    private string? FindUnresolvedToken(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (Match m in TokenPattern.Matches(text))
        {
            if (!_tokenToOriginal.ContainsKey(m.Value))
            {
                return m.Value;
            }
        }
        return null;
    }

    private void RegisterConnectionTokens(string? connectString)
    {
        if (string.IsNullOrWhiteSpace(connectString)) return;
        foreach (Match m in ConnKeyValPattern.Matches(connectString))
        {
            var key = m.Groups["key"].Value.Trim().ToLowerInvariant();
            var val = m.Groups["val"].Value.Trim();
            if (string.IsNullOrWhiteSpace(val) || val.Length < 2) continue;

            var prefix = key.Contains("catalog", StringComparison.Ordinal) || key.Contains("database", StringComparison.Ordinal)
                ? "DB"
                : key.Contains("user", StringComparison.Ordinal) || key == "uid"
                    ? "USR"
                    : "HOST";

            var tok = RegisterToken(prefix, val);
            AddSensitiveLiteral(val, tok);
        }
    }

    private string MaskRdlValueLeaf(string value)
    {
        if (value.StartsWith('='))
        {
            return MaskExpressionText(value);
        }

        var tier1 = MaskTier1Text(value);
        if (!_options.StrictMasking || !_options.MaskStaticTextLiterals)
        {
            return tier1;
        }

        var trimmed = tier1.Trim();
        // Keep short tokens, single-char symbols, pure numbers, or already-masked markers intact.
        if (trimmed.Length < 3 || IsPureNumericOrPunctuation(trimmed) || TokenPattern.IsMatch(trimmed))
        {
            return tier1;
        }

        // Preserve any simple leading/trailing whitespace outside the literal token.
        var tok = RegisterToken("LIT", value);
        return tok;
    }

    private string MaskExpressionText(string expr)
    {
        var current = MaskTier1Text(expr);
        if (_options.StrictMasking && _options.MaskFieldAndParameterNames)
        {
            current = MaskExpressionIdentifiers(current);
        }
        return current;
    }

    private string MaskExpressionIdentifiers(string text)
    {
        var current = FieldBangPattern.Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            return "Fields!" + GetOrCreateFieldToken(name);
        });

        current = FieldParenPattern.Replace(current, m =>
        {
            var name = m.Groups[1].Value;
            return $"Fields(\"{GetOrCreateFieldToken(name)}\")";
        });

        current = ParamBangPattern.Replace(current, m =>
        {
            var name = m.Groups[1].Value;
            return "Parameters!" + GetOrCreateParamToken(name);
        });

        current = ParamParenPattern.Replace(current, m =>
        {
            var name = m.Groups[1].Value;
            return $"Parameters(\"{GetOrCreateParamToken(name)}\")";
        });

        return current;
    }

    private string MaskSqlText(string sql)
    {
        var current = MaskTier1Text(sql);
        if (_options.StrictMasking)
        {
            current = SqlStringLiteralPattern.Replace(current, m =>
            {
                var raw = m.Value;
                var inner = raw.StartsWith("N'", StringComparison.OrdinalIgnoreCase)
                    ? raw[2..^1].Replace("''", "'", StringComparison.Ordinal)
                    : raw[1..^1].Replace("''", "'", StringComparison.Ordinal);
                if (inner.Length == 0) return raw;
                var tok = RegisterToken("SQLSTR", inner);
                return $"'{tok}'";
            });
        }
        return Redactor.RedactSecrets(current);
    }

    private string MaskTier1Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var current = text;

        foreach (var (sensitive, token) in _sensitiveLiterals.OrderByDescending(x => x.SensitiveValue.Length))
        {
            if (sensitive.Length >= 3)
            {
                current = current.Replace(sensitive, token, StringComparison.OrdinalIgnoreCase);
            }
        }

        current = WinPathPattern.Replace(current, m => RegisterToken("PATH", m.Value));
        current = EmailPattern.Replace(current, m => RegisterToken("EMAIL", m.Value));
        current = Ipv4Pattern.Replace(current, m => RegisterToken("IP", m.Value));

        return Redactor.RedactSecrets(current);
    }

    private string GetOrCreateFieldToken(string fieldName)
    {
        if (_fieldMap.TryGetValue(fieldName, out var existing)) return existing;
        var tok = RegisterToken("FLD", fieldName);
        _fieldMap[fieldName] = tok;
        return tok;
    }

    private string GetOrCreateParamToken(string paramName)
    {
        if (_paramMap.TryGetValue(paramName, out var existing)) return existing;
        var tok = RegisterToken("PRM", paramName);
        _paramMap[paramName] = tok;
        return tok;
    }

    private string RegisterToken(string prefix, string original)
    {
        if (_originalToToken.TryGetValue((prefix, original), out var existing))
        {
            return existing;
        }

        var next = _counters.TryGetValue(prefix, out var count) ? count + 1 : 1;
        _counters[prefix] = next;
        var token = $"__{prefix}_{next:D2}__";
        _originalToToken[(prefix, original)] = token;
        _tokenToOriginal[token] = original;
        return token;
    }

    private void AddSensitiveLiteral(string value, string token)
    {
        if (!_sensitiveLiterals.Any(x => string.Equals(x.SensitiveValue, value, StringComparison.OrdinalIgnoreCase)))
        {
            _sensitiveLiterals.Add((value, token));
        }
    }

    private static bool IsPureNumericOrPunctuation(string value)
    {
        foreach (var c in value)
        {
            if (char.IsLetter(c)) return false;
        }
        return true;
    }
}
