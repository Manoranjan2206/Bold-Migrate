using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Translates a Crystal Basic-syntax formula (a VB-like program whose result is the variable <c>Formula</c>) into a
    /// VB.NET function of the report's <c>&lt;Code&gt;</c> element, and returns the expression that calls it.
    /// </summary>
    /// <remarks>
    /// Basic syntax is close to VB, so the program is carried over statement for statement, with these changes:
    /// <c>{…}</c> references, page/record values and summaries are computed at the call site and passed in as arguments
    /// (custom code cannot read fields, parameters or aggregates); <c>Formula</c> becomes the function's result; Crystal
    /// types (<c>Number</c>, <c>Currency</c>, …) become VB types; arrays are 1-based as in Crystal; Crystal functions VB
    /// does not have (<c>ToText</c>, <c>Length</c>, <c>IsNull</c>, <c>Array</c>, Crystal's <c>CStr</c> with decimals…) call
    /// helper functions added to the report code; <c>Global</c> and <c>Shared</c> variables become fields of the code
    /// class, so formulas that share them see the same value. The function is compiled before it is used.
    /// </remarks>
    internal static class BasicSyntaxTranslator
    {
        const string Result = "crFormula";

        static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Number"] = "Double", ["Currency"] = "Decimal", ["String"] = "String", ["Boolean"] = "Boolean",
            ["Date"] = "Date", ["Time"] = "Date", ["DateTime"] = "Date",
        };

        // Crystal functions VB lacks or defines differently → helper functions of the report code.
        static readonly Dictionary<string, string> Helpers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ToText"] = "crToText", ["CStr"] = "crToText", ["Length"] = "crLength", ["IsNull"] = "crIsNull",
            ["Array"] = "crArray", ["ToNumber"] = "crToNumber", ["Round"] = "crRound", ["Truncate"] = "crTruncate",
            ["ReplicateString"] = "crReplicate", ["Split"] = "crSplit", ["LBound"] = "crLBound", ["Join"] = "crJoin",
            ["ScaFormatDate"] = "crScaFormatDate", ["ScaFormatDateTime"] = "crScaFormatDateTime",
        };

        // User function library calls carried over as an approximation (the UFL itself is not available to RDL).
        static readonly Dictionary<string, string> LibraryNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["crScaFormatDate"] = "Scala UFL ScaFormatDate: the date in short date form (the UFL's company date format is not available)",
            ["crScaFormatDateTime"] = "Scala UFL ScaFormatDateTime: the date and time in general form (the UFL's company format is not available)",
        };

        // Crystal functions with a VB function of another name.
        static readonly Dictionary<string, string> Renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["UpperCase"] = "UCase", ["LowerCase"] = "LCase", ["TrimLeft"] = "LTrim", ["TrimRight"] = "RTrim",
            ["DayOfWeek"] = "Weekday", ["Remainder"] = "crRemainder", ["Abs"] = "Math.Abs", ["Sqr"] = "Math.Sqrt", ["Atn"] = "Math.Atan",
        };

        static readonly Dictionary<string, string> Constants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CurrentDate"] = "Today", ["CurrentDateTime"] = "Now", ["CurrentTime"] = "Now", ["crCrLf"] = "vbCrLf",
            ["crUseSystem"] = "FirstDayOfWeek.System", ["crSunday"] = "FirstDayOfWeek.Sunday", ["crMonday"] = "FirstDayOfWeek.Monday",
            ["crTuesday"] = "FirstDayOfWeek.Tuesday", ["crWednesday"] = "FirstDayOfWeek.Wednesday", ["crThursday"] = "FirstDayOfWeek.Thursday",
            ["crFriday"] = "FirstDayOfWeek.Friday", ["crSaturday"] = "FirstDayOfWeek.Saturday",
        };

        // Values only the report knows (pages, records, summaries): passed in as arguments.
        static readonly HashSet<string> ContextValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PageNumber", "TotalPageCount", "PageNofM", "RecordNumber", "GroupNumber", "PrintDate", "PrintTime", "DataDate",
            "DataTime", "ReportTitle", "OnFirstRecord", "OnLastRecord", "InRepeatedGroupHeader",
        };

        static readonly HashSet<string> ContextFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Sum", "Average", "Count", "DistinctCount", "Maximum", "Minimum", "StdDev", "PopulationStdDev", "Variance",
            "PopulationVariance", "Previous", "Next", "PreviousValue", "NextValue", "PreviousIsNull", "NextIsNull",
            "PercentOfSum", "PercentOfCount", "PercentOfAverage", "PercentOfMaximum", "PercentOfMinimum",
            "PercentOfDistinctCount", "Median", "Mode", "NthLargest", "NthSmallest", "PthPercentile", "GroupName",
        };

        const string HelperSource = @"
    Public Function crIsNull(ByVal value As Object) As Boolean
        Return value Is Nothing OrElse IsDBNull(value)
    End Function

    Public Function crLength(ByVal value As Object) As Integer
        If crIsNull(value) Then Return 0
        Return Len(CStr(value))
    End Function

    Public Function crToNumber(ByVal value As Object) As Double
        If crIsNull(value) Then Return 0
        If TypeOf value Is Boolean Then Return IIf(CBool(value), 1, 0)
        Return CDbl(value)
    End Function

    Public Function crArray(ByVal ParamArray items() As Object) As Object()
        Dim result(items.Length) As Object
        For i As Integer = 0 To items.Length - 1
            result(i + 1) = items(i)
        Next
        Return result
    End Function

    ' x In Array(...): the Crystal arrays of this helper set have their elements at 1..UBound.
    Public Function crIn(ByVal values As Object, ByVal x As Object) As Boolean
        For i As Integer = 1 To UBound(values)
            If Object.Equals(values(i), x) Then Return True
        Next
        Return False
    End Function

    Public Function crLBound(ByVal values As Object) As Integer
        Return 1
    End Function

    Public Function crSplit(ByVal text As Object, Optional ByVal delimiter As String = "" "") As Object()
        Return crArray(Split(CStr(text), delimiter))
    End Function

    Public Function crJoin(ByVal values As Object, Optional ByVal delimiter As String = "" "") As String
        Dim parts As New System.Collections.Generic.List(Of String)
        For i As Integer = 1 To UBound(values)
            parts.Add(CStr(values(i)))
        Next
        Return String.Join(delimiter, parts.ToArray())
    End Function

    Public Function crRound(ByVal value As Object, Optional ByVal digits As Integer = 0) As Double
        Return Math.Round(crToNumber(value), digits, MidpointRounding.AwayFromZero)
    End Function

    Public Function crTruncate(ByVal value As Object, Optional ByVal digits As Integer = 0) As Double
        Dim factor As Double = 10 ^ digits
        Return Fix(crToNumber(value) * factor) / factor
    End Function

    Public Function crRemainder(ByVal value As Object, ByVal divisor As Object) As Double
        Return Math.IEEERemainder(crToNumber(value), crToNumber(divisor))
    End Function

    Public Function crScaFormatDate(ByVal attributes As Object, ByVal value As Object) As String
        If crIsNull(value) Then Return """"
        Return FormatDateTime(CDate(value), DateFormat.ShortDate)
    End Function

    Public Function crScaFormatDateTime(ByVal attributes As Object, ByVal value As Object) As String
        If crIsNull(value) Then Return """"
        Return FormatDateTime(CDate(value), DateFormat.GeneralDate)
    End Function

    Public Function crReplicate(ByVal text As Object, ByVal copies As Object) As String
        Dim result As New System.Text.StringBuilder()
        For i As Integer = 1 To CInt(copies)
            result.Append(CStr(text))
        Next
        Return result.ToString()
    End Function

    ' Crystal ToText/CStr: numbers with 2 decimals and a thousands separator unless told otherwise
    ' (decimals, thousands separator, decimal separator, or a format string); dates in short date form.
    Public Function crToText(ByVal value As Object, ByVal ParamArray options() As Object) As String
        If crIsNull(value) Then Return """"
        If TypeOf value Is String Then Return CStr(value)
        If TypeOf value Is Boolean Then Return IIf(CBool(value), ""True"", ""False"")
        If TypeOf value Is Date Then
            If options.Length > 0 AndAlso TypeOf options(0) Is String Then Return CDate(value).ToString(CStr(options(0)))
            Return CDate(value).ToString(""d"")
        End If
        If Not IsNumeric(value) Then Return CStr(value)
        Dim number As Double = CDbl(value)
        If options.Length > 0 AndAlso TypeOf options(0) Is String Then Return number.ToString(CStr(options(0)))
        Dim decimals As Integer = 2
        Dim thousands As String = "",""
        Dim point As String = "".""
        If options.Length > 0 Then decimals = CInt(options(0))
        If options.Length > 1 Then thousands = CStr(options(1))
        If options.Length > 2 Then point = CStr(options(2))
        Dim pattern As String = ""#,##0"" & IIf(decimals > 0, ""."" & New String(""0""c, Math.Max(decimals, 0)), """")
        Dim text As String = Math.Abs(number).ToString(pattern, System.Globalization.CultureInfo.InvariantCulture)
        text = text.Replace("","", ChrW(1)).Replace(""."", point).Replace(ChrW(1), thousands)
        If number < 0 AndAlso text.Trim(""0""c, "".""c, "",""c) <> """" Then text = ""-"" & text
        Return text
    End Function
";

        sealed class Piece
        {
            public string Kind;   // code, string, comment, reference, date
            public string Text;
        }

        /// <summary>
        /// Builds the function for Basic-syntax formula <paramref name="name"/>, registers it (and the helpers) in
        /// <paramref name="context"/>, and returns the call expression (without '=').
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">The program uses something that cannot be carried over, or the generated function does not compile.</exception>
        public static string BuildCall(string text, string name, FormulaContext context, Func<FormulaNode, string> argument)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            var arguments = new List<string>();
            string Parameter(string value)
            {
                if (!parameters.TryGetValue(value, out string parameter))
                {
                    parameter = "a" + (parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
                    parameters[value] = parameter;
                    arguments.Add(value);
                }
                return parameter;
            }

            // Strings, comments, references and dates are set aside so the code can be rewritten safely.
            List<Piece> pieces = Split(text ?? string.Empty);
            var code = new StringBuilder();
            for (int i = 0; i < pieces.Count; i++)
            {
                code.Append(pieces[i].Kind == "code" ? pieces[i].Text : "\u0001" + i.ToString(CultureInfo.InvariantCulture) + "\u0002");
            }
            string source = code.ToString();
            string Restore(string s) => Regex.Replace(s, "\u0001(\\d+)\u0002", m => Original(pieces[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]));

            // Summaries and other report-scope calls: computed at the call site from their Crystal text.
            source = ReplaceCalls(source, ContextFunctions, call =>
            {
                FormulaNode node = CrystalFormulaParser.Parse(Restore(call));
                return Parameter(argument(node));
            });
            source = Regex.Replace(source, @"\b[A-Za-z_]\w*\b", m =>
                ContextValues.Contains(m.Value) ? Parameter(argument(new IdentifierNode(m.Value))) : m.Value);

            // Global and Shared variables live in the code class; Local and Dim stay in the function.
            var reportVariables = new List<KeyValuePair<string, string>>();
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Formula"] = Result };
            source = Regex.Replace(source, @"(?im)^([ \t]*)(Global|Shared)[ \t]+([A-Za-z_]\w*)[ \t]*(\([^)\r\n]*\))?[ \t]*(?:As[ \t]+(\w+))?[ \t]*$", m =>
            {
                string variable = m.Groups[3].Value;
                string vbType = m.Groups[4].Success ? "Object" : VbType(m.Groups[5].Value);
                renames[variable] = "g_" + RdlNames.Identifier(variable, "x");
                reportVariables.Add(new KeyValuePair<string, string>(renames[variable], vbType));
                return m.Groups[1].Value + "' " + m.Value.Trim();
            });
            source = Regex.Replace(source, @"(?im)(^|:)([ \t]*)Local\b", "$1$2Dim");
            // Arrays: late bound and 1-based (Crystal's Array() and indexes), so they are Object variables.
            source = Regex.Replace(source, @"(?i)\bDim[ \t]+([A-Za-z_]\w*)[ \t]*\(([^)\r\n]*)\)[ \t]*(?:As[ \t]+(\w+))?", m =>
                "Dim " + m.Groups[1].Value + " As Object = " + (m.Groups[2].Value.Trim().Length == 0
                    ? "Nothing"
                    : "New " + VbType(m.Groups[3].Success ? m.Groups[3].Value : "Variant") + "(" + m.Groups[2].Value.Trim() + ") {}"));
            source = Regex.Replace(source, @"(?i)\bAs[ \t]+(\w+)", m => "As " + VbType(m.Groups[1].Value));
            source = Regex.Replace(source, @"(?i)\bWend\b", "End While");
            if (Regex.IsMatch(source, @"(?i)\bReDim\b"))
            {
                throw new FormulaNotTranslatableException("ReDim of a Crystal array (Basic syntax)");
            }

            source = Regex.Replace(source, @"\b([A-Za-z_]\w*)\b([ \t]*\()?", m =>
            {
                string word = m.Groups[1].Value;
                bool call = m.Groups[2].Success;
                if (renames.TryGetValue(word, out string renamed) && !call)
                    return renamed;
                if (call && Helpers.TryGetValue(word, out string helper))
                    return helper + m.Groups[2].Value;
                if (call && Renamed.TryGetValue(word, out string vb))
                    return vb + m.Groups[2].Value;
                if (!call && Constants.TryGetValue(word, out string constant))
                    return constant;
                return m.Value;
            });

            // References and dates: arguments and VB date literals; strings and comments as they were.
            string body = Regex.Replace(source, "\u0001(\\d+)\u0002", m =>
            {
                Piece piece = pieces[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)];
                switch (piece.Kind)
                {
                    case "reference":
                        return Parameter(argument(new ReferenceNode(piece.Text)));
                    case "date":
                        return DateLiteral(piece.Text);
                    case "comment":
                        return "'" + piece.Text;
                    default:
                        return "\"" + piece.Text.Replace("\"", "\"\"") + "\"";
                }
            });

            foreach (KeyValuePair<string, string> library in LibraryNotes)
            {
                if (Regex.IsMatch(body, @"\b" + library.Key + @"\b"))
                    context.ApproximationNotes.Add(library.Value);
            }
            string helpers = RegisterHelpers(context);
            string functionName = Regex.Replace(RdlNames.Identifier("Formula_" + (name ?? "Basic"), "Formula_Basic"), "_{2,}", "_").TrimEnd('_');
            string parameterList = string.Join(", ", parameters.Values.Select(p => "ByVal " + p + " As Object"));
            string indented = string.Join(Environment.NewLine, body.Replace("\r\n", "\n").Split('\n').Select(l => "        " + l.TrimEnd()));
            string Source(string fn) =>
                "    Public Function " + fn + "(" + parameterList + ") As Object" + Environment.NewLine +
                "        Dim " + Result + " As Object = Nothing" + Environment.NewLine +
                indented + Environment.NewLine +
                "        Return " + Result + Environment.NewLine +
                "    End Function" + Environment.NewLine;

            string check = helpers + string.Concat(reportVariables.Select(v => "    Private " + v.Key + " As " + v.Value + " = " + CodeFunctionBuilder.DefaultOf(v.Value) + Environment.NewLine)) + Source(functionName);
            string error = SsrsExpressionCompiler.CheckCode(check);
            if (error != null)
                throw new FormulaNotTranslatableException("The Basic-syntax formula's VB function does not compile: " + error);

            string registered = context.RegisterCodeFunction(functionName, Source, reportVariables);
            return "Code." + registered + "(" + string.Join(", ", arguments) + ")";
        }

        /// <summary>A Crystal custom function written in Basic syntax, as a VB function of the report code.</summary>
        internal sealed class CustomFunction
        {
            public string Name;

            /// <summary>The whole VB function (header, body, End Function).</summary>
            public string Source;

            /// <summary>The header with an empty body, to compile the other functions against.</summary>
            public string Stub;
        }

        /// <summary>
        /// Translates a custom function (<c>Function name (a As String, Optional b As Number = 1) … End Function</c>, the
        /// result assigned to the function's own name) into a VB function. The function's name stays as it is, so the
        /// other custom functions and the formulas call it by that name.
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">The function is not in Basic syntax or uses what cannot be carried over.</exception>
        internal static CustomFunction TranslateCustomFunction(string text, string expectedName, FormulaContext context)
        {
            List<Piece> pieces = Split(text ?? string.Empty);
            var code = new StringBuilder();
            for (int i = 0; i < pieces.Count; i++)
                code.Append(pieces[i].Kind == "code" ? pieces[i].Text : "\u0001" + i.ToString(CultureInfo.InvariantCulture) + "\u0002");
            string source = code.ToString();
            // Line continuations ( _ at the end of a line) are joined; Crystal's Basic types and constants become VB's.
            source = Regex.Replace(source, @"[ \t]_[ \t]*\r?\n[ \t]*", " ");
            source = Regex.Replace(source, @"(?i)\bAs[ \t]+(\w+)[ \t]+Range\b", "As Object");
            source = Regex.Replace(source, @"(?m)(^|:)([ \t]*)Local\b", "$1$2Dim");
            source = FixDateCalls(source);
            // x In Array(...)
            source = Regex.Replace(source, @"\b([A-Za-z_]\w*)[ \t]+In[ \t]+Array[ \t]*\(([^()]*)\)", "crIn(crArray($2), $1)", RegexOptions.IgnoreCase);
            source = Regex.Replace(source, @"\b([A-Za-z_]\w*)\b([ \t]*\()?", m =>
            {
                string word = m.Groups[1].Value;
                bool call = m.Groups[2].Success;
                if (call && Helpers.TryGetValue(word, out string helper))
                    return helper + m.Groups[2].Value;
                if (call && Renamed.TryGetValue(word, out string vb))
                    return vb + m.Groups[2].Value;
                if (!call && Constants.TryGetValue(word, out string constant))
                    return constant;
                return m.Value;
            });

            Match header = Regex.Match(source, @"(?is)^\s*Function\s+([A-Za-z_]\w*)\s*\(((?:[^()]|\(\s*\))*)\)\s*(?:As\s+(\w+))?[ \t]*(?:\u0001\d+\u0002)?[ \t]*\r?\n");
            if (!header.Success)
                throw new FormulaNotTranslatableException("The custom function is not in Basic syntax (Function name (…) … End Function)");
            string name = header.Groups[1].Value;
            string body = source.Substring(header.Length);
            Match end = Regex.Match(body, @"(?is)\bEnd\s+Function\b\s*$");
            if (!end.Success)
                throw new FormulaNotTranslatableException("The custom function has no End Function");
            body = body.Substring(0, end.Index);
            if (Regex.IsMatch(body, @"(?i)\bReDim\b") || Regex.IsMatch(body, "\u0001\\d+\u0002") && pieces.Any(p => p.Kind == "reference"))
                throw new FormulaNotTranslatableException("The custom function uses ReDim or a field reference");

            // Parameters: [Optional] [ByVal|ByRef] name [As Type] [= default]
            var parameters = new List<string>();
            var defaults = new List<string>();
            foreach (string raw in header.Groups[2].Value.Split(','))
            {
                if (raw.Trim().Length == 0)
                    continue;
                Match p = Regex.Match(raw.Trim(), @"(?is)^(Optional\s+)?(?:(?:ByVal|ByRef)\s+)?([A-Za-z_]\w*)(\s*\(\s*\))?(?:\s+As\s+(\w+))?(?:\s*=\s*(.+))?$");
                if (!p.Success)
                    throw new FormulaNotTranslatableException("Cannot read the custom function's parameter '" + raw.Trim() + "'");
                string type = p.Groups[3].Success ? "Object" : VbType(p.Groups[4].Value);
                bool optional = p.Groups[1].Success;
                string fallback = p.Groups[5].Success ? p.Groups[5].Value.Trim() : DefaultFor(type);
                // VB optional values must be constants: today's date or the time now is applied in the body.
                bool now = fallback.Equals("Today", StringComparison.OrdinalIgnoreCase) || fallback.Equals("Now", StringComparison.OrdinalIgnoreCase);
                if (optional && now)
                {
                    defaults.Add("If " + p.Groups[2].Value + " = Nothing Then " + p.Groups[2].Value + " = " + fallback);
                    fallback = "Nothing";
                }
                parameters.Add((optional ? "Optional " : string.Empty) + "ByVal " + p.Groups[2].Value + " As " + type + (optional ? " = " + fallback : string.Empty));
            }

            body = Regex.Replace(body, @"(?i)\bDim[ \t]+([A-Za-z_]\w*)[ \t]*\(([^)\r\n]*)\)[ \t]*(?:As[ \t]+(\w+))?", m =>
                "Dim " + m.Groups[1].Value + " As Object = " + (m.Groups[2].Value.Trim().Length == 0
                    ? "Nothing"
                    : "New " + VbType(m.Groups[3].Success ? m.Groups[3].Value : "Variant") + "(" + m.Groups[2].Value.Trim() + ") {}"));
            body = Regex.Replace(body, @"(?i)\bAs[ \t]+(\w+)", m => "As " + VbType(m.Groups[1].Value));
            body = Regex.Replace(body, @"(?i)\bWend\b", "End While");
            body = Regex.Replace(body, "\u0001(\\d+)\u0002", m =>
            {
                Piece piece = pieces[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)];
                switch (piece.Kind)
                {
                    case "date": return DateLiteral(piece.Text);
                    case "comment": return "'" + piece.Text;
                    default: return "\"" + piece.Text.Replace("\"", "\"\"") + "\"";
                }
            });
            string returns = header.Groups[3].Success ? VbType(header.Groups[3].Value) : "Object";
            string head = "    Public Function " + name + "(" + string.Join(", ", parameters) + ") As " + returns + Environment.NewLine;
            head = Regex.Replace(head, "\u0001(\\d+)\u0002", m => "\"" + pieces[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)].Text.Replace("\"", "\"\"") + "\"");
            string indented = string.Join(Environment.NewLine, defaults.Select(d => "        " + d).Concat(body.Replace("\r\n", "\n").Split('\n').Select(l => "        " + l.TrimEnd())));
            return new CustomFunction
            {
                Name = name,
                Source = head + indented + Environment.NewLine + "    End Function" + Environment.NewLine,
                Stub = head + "        Return Nothing" + Environment.NewLine + "    End Function" + Environment.NewLine,
            };
        }

        /// <summary>
        /// Crystal's CDate/DateValue/Date with three arguments (year, month, day) are VB's DateSerial.
        /// </summary>
        static string FixDateCalls(string source)
        {
            var result = new StringBuilder();
            int i = 0;
            foreach (Match m in Regex.Matches(source, @"(?i)\b(CDate|DateValue|Date)[ \t]*\("))
            {
                if (m.Index < i)
                    continue;
                int open = m.Index + m.Length - 1, depth = 0, commas = 0, end = -1;
                for (int k = open; k < source.Length; k++)
                {
                    char c = source[k];
                    if (c == '(') depth++;
                    else if (c == ')' && --depth == 0) { end = k; break; }
                    else if (c == ',' && depth == 1) commas++;
                }
                if (end < 0 || commas != 2)
                    continue;
                result.Append(source, i, m.Index - i).Append("DateSerial(");
                i = open + 1;
            }
            return i == 0 ? source : result.Append(source, i, source.Length - i).ToString();
        }

        static string DefaultFor(string type)
        {
            switch (type)
            {
                case "String": return "\"\"";
                case "Boolean": return "False";
                case "Date":
                case "Object": return "Nothing";
                default: return "0";
            }
        }

        /// <summary>The Crystal helper functions the custom functions may call (see <see cref="RegisterHelpers"/>).</summary>
        internal static string HelperCode(FormulaContext context) => RegisterHelpers(context);

        /// <summary>Adds the Crystal helper functions to the report code once; returns their source for compile checks.</summary>
        static string RegisterHelpers(FormulaContext context)
        {
            // As a helper, so the compile checks of later code functions (which call these) include them.
            context.RegisterHelpers("Crystal Basic-syntax helpers (crHelpers)", HelperSource);
            return HelperSource;
        }

        static string VbType(string crystal)
        {
            if (string.IsNullOrEmpty(crystal) || crystal.Equals("Variant", StringComparison.OrdinalIgnoreCase))
                return "Object";
            return Types.TryGetValue(crystal, out string vb) ? vb : crystal;
        }

        static string Original(Piece piece)
        {
            switch (piece.Kind)
            {
                case "reference": return "{" + piece.Text + "}";
                case "date": return "#" + piece.Text + "#";
                case "comment": return string.Empty;
                default: return "\"" + piece.Text.Replace("\"", "\"\"") + "\"";
            }
        }

        static string DateLiteral(string text)
        {
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime d) ||
                DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out d))
                return "#" + d.ToString("M/d/yyyy H:mm:ss", CultureInfo.InvariantCulture) + "#";
            throw new FormulaNotTranslatableException("Date literal #" + text + "#");
        }

        /// <summary>Replaces each call of one of <paramref name="names"/> (name and its parenthesised arguments).</summary>
        static string ReplaceCalls(string source, HashSet<string> names, Func<string, string> replace)
        {
            var result = new StringBuilder();
            int i = 0;
            foreach (Match m in Regex.Matches(source, @"\b([A-Za-z_]\w*)[ \t]*\("))
            {
                if (m.Index < i || !names.Contains(m.Groups[1].Value))
                    continue;
                int depth = 0, end = -1;
                for (int k = m.Index + m.Length - 1; k < source.Length; k++)
                {
                    if (source[k] == '(') depth++;
                    else if (source[k] == ')' && --depth == 0) { end = k; break; }
                }
                if (end < 0)
                    continue;
                result.Append(source, i, m.Index - i).Append(replace(source.Substring(m.Index, end - m.Index + 1)));
                i = end + 1;
            }
            return result.Append(source.Substring(i)).ToString();
        }

        /// <summary>Splits the formula into code and the parts set aside: strings, comments, references and dates.</summary>
        static List<Piece> Split(string text)
        {
            var pieces = new List<Piece>();
            var code = new StringBuilder();
            void Flush()
            {
                if (code.Length > 0)
                {
                    pieces.Add(new Piece { Kind = "code", Text = code.ToString() });
                    code.Clear();
                }
            }
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                bool wordStart = i == 0 || !(char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_');
                if (c == '\'' || (wordStart && string.Compare(text, i, "Rem", 0, 3, StringComparison.OrdinalIgnoreCase) == 0 &&
                                  (i + 3 >= text.Length || !(char.IsLetterOrDigit(text[i + 3]) || text[i + 3] == '_'))))
                {
                    int end = text.IndexOfAny(new[] { '\r', '\n' }, i);
                    if (end < 0) end = text.Length;
                    Flush();
                    pieces.Add(new Piece { Kind = "comment", Text = text.Substring(i + (c == '\'' ? 1 : 3), end - i - (c == '\'' ? 1 : 3)) });
                    i = end;
                    continue;
                }
                if (c == '"')
                {
                    var value = new StringBuilder();
                    int k = i + 1;
                    while (true)
                    {
                        if (k >= text.Length)
                            throw new FormulaSyntaxException("Unterminated string starting at " + i.ToString(CultureInfo.InvariantCulture));
                        if (text[k] == '"')
                        {
                            if (k + 1 < text.Length && text[k + 1] == '"') { value.Append('"'); k += 2; continue; }
                            break;
                        }
                        value.Append(text[k++]);
                    }
                    Flush();
                    pieces.Add(new Piece { Kind = "string", Text = value.ToString() });
                    i = k + 1;
                    continue;
                }
                if (c == '{' || c == '#')
                {
                    int end = text.IndexOf(c == '{' ? '}' : '#', i + 1);
                    if (end < 0)
                        throw new FormulaSyntaxException("Unterminated " + (c == '{' ? "reference" : "date") + " starting at " + i.ToString(CultureInfo.InvariantCulture));
                    Flush();
                    pieces.Add(new Piece { Kind = c == '{' ? "reference" : "date", Text = text.Substring(i + 1, end - i - 1).Trim() });
                    i = end + 1;
                    continue;
                }
                code.Append(c);
                i++;
            }
            Flush();
            return pieces;
        }
    }
}
