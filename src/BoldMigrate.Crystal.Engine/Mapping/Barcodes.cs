using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// What a Crystal barcode object maps to in Bold Reports: the CustomReportItem type and its BarcodeType property.
    /// The names come from the Bold Reports barcode extension itself (BoldReports.CRI.Barcode): OneDBarcodeCRI is
    /// registered as "barcode" and TwoDBarcodeCRI as "matrixbarcode", and each reads BarcodeType from the item's
    /// CustomProperties.
    /// </summary>
    internal sealed class BarcodeKind
    {
        /// <summary>CustomReportItem/Type — "barcode" (1D) or "matrixbarcode" (2D).</summary>
        public string ItemType;

        /// <summary>The CustomProperty "BarcodeType" value the extension matches on.</summary>
        public string BarcodeType;

        /// <summary>How the symbology was recognised, for the ledger note.</summary>
        public string Evidence;

        public bool IsMatrix => ItemType == Barcodes.MatrixItemType;
    }

    /// <summary>
    /// Recognises barcode objects in a Crystal report and names the Bold Reports symbology to draw them with.
    /// <para>
    /// Crystal has no barcode object: a barcode is an ordinary field or text object that either carries a barcode
    /// font, or takes its value from a barcode UFL or from the IDAutomation Native Barcode Generator formula pasted
    /// into the report. All three are recognised here, because only the first survives on a machine where the
    /// commercial font is installed, and none of them survives a move to Bold Reports unaided.
    /// </para>
    /// </summary>
    internal static class Barcodes
    {
        public const string OneDItemType = "barcode";
        public const string MatrixItemType = "matrixbarcode";

        // BarcodeType values the extension accepts. OneDBarcodeCRI._oneDTypeMap plus GS1-128, and
        // TwoDBarcodeCRI.TwoDBarcodeType. Anything not in here has no equivalent and must not be emitted.
        static readonly HashSet<string> OneD = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "UPCBARCODE", "EAN-13", "EAN-8", "CODE11", "CODE39", "CODE39EXTENDED", "CODABAR", "CODE39 MOD 43",
            "CODE93", "INTERLEAVED 2 OF 5", "STANDARD 2 OF 5", "CODE128", "CODE128A", "CODE128B", "CODE128C",
            "PHARMACODE", "GS1-128",
        };

        static readonly HashSet<string> Matrix = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "QRBARCODE", "PDF417", "DATAMATRIX",
        };

        /// <summary>
        /// Font family → symbology. Keys are matched as a case-insensitive substring of the font name, longest first,
        /// so "IDAutomationC128XL" matches "C128" and not "C12". Covers the IDAutomation families seen in the field
        /// plus the common free and third-party barcode fonts.
        /// </summary>
        static readonly (string Pattern, string Type)[] FontFamilies =
        {
            // 2D first: their names also contain digits that could look like a 1D family.
            ("pdf417", "PDF417"),
            ("datamatrix", "DATAMATRIX"),
            ("data matrix", "DATAMATRIX"),
            ("qrcode", "QRBARCODE"),
            ("qr code", "QRBARCODE"),
            // Code 128 and its subsets.
            ("c128a", "CODE128A"),
            ("c128b", "CODE128B"),
            ("c128c", "CODE128C"),
            ("code128a", "CODE128A"),
            ("code128b", "CODE128B"),
            ("code128c", "CODE128C"),
            ("uccean128", "GS1-128"),
            ("ucc/ean-128", "GS1-128"),
            ("gs1-128", "GS1-128"),
            ("gs1128", "GS1-128"),
            ("c128", "CODE128"),
            ("code 128", "CODE128"),
            ("code128", "CODE128"),
            // Code 39.
            ("c39hrp", "CODE39"),
            ("c39m", "CODE39 MOD 43"),
            ("code39extended", "CODE39EXTENDED"),
            ("c39", "CODE39"),
            ("code 39", "CODE39"),
            ("code39", "CODE39"),
            ("free 3 of 9", "CODE39"),
            ("3 of 9", "CODE39"),
            ("idautomationhc39", "CODE39"),
            // The rest.
            ("code93", "CODE93"),
            ("c93", "CODE93"),
            ("codabar", "CODABAR"),
            ("interleaved", "INTERLEAVED 2 OF 5"),
            ("i2of5", "INTERLEAVED 2 OF 5"),
            ("upca", "UPCBARCODE"),
            ("upc-a", "UPCBARCODE"),
            ("ean13", "EAN-13"),
            ("ean-13", "EAN-13"),
            ("ean8", "EAN-8"),
            ("ean-8", "EAN-8"),
            ("code11", "CODE11"),
            ("pharmacode", "PHARMACODE"),
        };

        /// <summary>
        /// Barcode UFL functions, and the IDAutomation Native Barcode Generator function names, that a formula may
        /// call. The value is the symbology the call produces.
        /// </summary>
        static readonly (string Pattern, string Type)[] Functions =
        {
            ("pdf417", "PDF417"),
            ("datamatrix", "DATAMATRIX"),
            ("qrcode", "QRBARCODE"),
            ("code128a", "CODE128A"),
            ("code128b", "CODE128B"),
            ("code128c", "CODE128C"),
            ("ean128", "GS1-128"),
            ("ucc128", "GS1-128"),
            ("code128", "CODE128"),
            ("barcode128", "CODE128"),
            ("code39extended", "CODE39EXTENDED"),
            ("barcodec39ascii", "CODE39EXTENDED"),
            ("barcodec39", "CODE39"),
            ("code39", "CODE39"),
            ("code93", "CODE93"),
            ("codabar", "CODABAR"),
            ("interleaved", "INTERLEAVED 2 OF 5"),
            ("upca", "UPCBARCODE"),
            ("ean13", "EAN-13"),
            ("ean8", "EAN-8"),
        };

        /// <summary>Marks the IDAutomation Native Barcode Generator pasted into a report's formula.</summary>
        static readonly Regex NativeGenerator = new Regex(
            @"Native\s+Barcode\s+Generator|IDAutomation\.com",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Names a barcode object or formula by convention, when neither the font nor the formula says so — the case
        /// on a machine where the commercial font is not installed and Crystal reports a substituted font.
        /// </summary>
        static readonly Regex NameHint = new Regex(
            @"(?<!\w)(idautomation|barcode|bar_code|barkod)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Decides whether <paramref name="fontName"/>, <paramref name="objectName"/> and <paramref name="valueSource"/>
        /// describe a barcode, and with which symbology. Returns null when nothing indicates a barcode.
        /// </summary>
        /// <param name="fontName">The object's font family, as Crystal reports it. The strongest signal when the
        /// barcode font is installed; substituted (and so useless) when it is not.</param>
        /// <param name="objectName">The Crystal object's name, e.g. IDAutomationC128a1.</param>
        /// <param name="valueSource">The object's data source, e.g. {@PURCHASE_ORDER_BARCCODE}.</param>
        /// <param name="formulaBody">The formula's source, when the value comes from a formula.</param>
        public static BarcodeKind Detect(string fontName, string objectName, string valueSource, string formulaBody)
        {
            // 1. The font. A barcode is drawn by its font, so when the font is present this is what Crystal actually did.
            string byFont = MatchFamily(fontName);
            if (byFont != null)
            {
                return Make(byFont, "the \"" + fontName + "\" barcode font");
            }

            // 2. The formula. Either a barcode UFL call or the IDAutomation generator pasted into the report.
            string byFormula = MatchFunction(formulaBody) ?? MatchFunction(valueSource);
            if (byFormula != null)
            {
                return Make(byFormula, "a " + byFormula + " barcode formula");
            }
            if (formulaBody != null && NativeGenerator.IsMatch(formulaBody))
            {
                // The generator is there but its variant is not named in the source: Code 128 is its default and by
                // far the most common, and the object or formula name usually settles it.
                string hinted = MatchFamily(objectName) ?? MatchFamily(valueSource) ?? "CODE128";
                return Make(hinted, "the IDAutomation Native Barcode Generator");
            }

            // 3. The name. Weakest, and only trusted when the name also names a symbology, so that an ordinary field
            // called "BarcodeLabel" is not turned into a barcode.
            if (NameHint.IsMatch(objectName ?? string.Empty) || NameHint.IsMatch(valueSource ?? string.Empty))
            {
                string hinted = MatchFamily(objectName) ?? MatchFamily(valueSource);
                if (hinted != null)
                {
                    return Make(hinted, "the object name \"" + objectName + "\"");
                }
            }

            return null;
        }

        static BarcodeKind Make(string type, string evidence)
        {
            if (Matrix.Contains(type))
            {
                return new BarcodeKind { ItemType = MatrixItemType, BarcodeType = Canonical(type, Matrix), Evidence = evidence };
            }
            if (OneD.Contains(type))
            {
                return new BarcodeKind { ItemType = OneDItemType, BarcodeType = Canonical(type, OneD), Evidence = evidence };
            }
            return null;
        }

        static string Canonical(string type, HashSet<string> set) => set.First(s => string.Equals(s, type, StringComparison.OrdinalIgnoreCase));

        static string MatchFamily(string text) => Match(text, FontFamilies);

        static string MatchFunction(string text) => Match(text, Functions);

        static string Match(string text, (string Pattern, string Type)[] table)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            string haystack = text.ToLowerInvariant();
            // Longest pattern first so "code128c" beats "code128".
            foreach ((string pattern, string type) in table.OrderByDescending(e => e.Pattern.Length))
            {
                if (haystack.Contains(pattern))
                {
                    return type;
                }
            }
            return null;
        }

        /// <summary>
        /// The IDAutomation Native Barcode Generator takes the value to encode as its only argument and returns a
        /// string that draws as bars <em>in the barcode font</em>. The Bold Reports barcode item encodes the value
        /// itself, so passing the generator's output would encode an already-encoded string. This returns the
        /// generator call's argument, which is the value to put in BarcodeValue, or null when
        /// <paramref name="expression"/> is not such a call.
        /// </summary>

        /// <summary>Whether an expression calls a formula whose body is a barcode generator.</summary>
        public static bool IsGeneratorCall(string expression, Func<string, bool> isGeneratorFunction)
        {
            if (string.IsNullOrWhiteSpace(expression) || isGeneratorFunction == null)
            {
                return false;
            }

            Match call = Regex.Match(expression, @"Code\.(Formula_[A-Za-z0-9_]+)\s*\(", RegexOptions.CultureInvariant);
            return call.Success && isGeneratorFunction(call.Groups[1].Value);
        }

        /// <summary>Whether an argument list holds a comma outside any bracket or string: more than one argument.</summary>
        static bool HasTopLevelComma(string argument)
        {
            int depth = 0;
            bool quoted = false;
            foreach (char c in argument)
            {
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (quoted)
                {
                    continue;
                }
                else if (c == '(' || c == '[' || c == '{')
                {
                    depth++;
                }
                else if (c == ')' || c == ']' || c == '}')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    return true;
                }
            }
            return false;
        }


        /// <summary>
        /// Reads the call to a barcode generator formula: its function name and its argument list, each argument an
        /// RDL expression the converter already translated.
        /// </summary>
        public static bool TryReadGeneratorCall(string expression, Func<string, bool> isGeneratorFunction,
                                                out string function, out List<string> arguments)
        {
            function = null;
            arguments = null;
            if (string.IsNullOrWhiteSpace(expression) || isGeneratorFunction == null)
            {
                return false;
            }

            Match call = Regex.Match(expression, @"Code\.(Formula_[A-Za-z0-9_]+)\s*\(", RegexOptions.CultureInvariant);
            if (!call.Success || !isGeneratorFunction(call.Groups[1].Value))
            {
                return false;
            }

            int open = call.Index + call.Length;
            int depth = 1;
            for (int i = open; i < expression.Length; i++)
            {
                if (expression[i] == '(')
                {
                    depth++;
                }
                else if (expression[i] == ')' && --depth == 0)
                {
                    function = call.Groups[1].Value;
                    arguments = SplitArguments(expression.Substring(open, i - open));
                    return true;
                }
            }
            return false;
        }

        /// <summary>Splits an argument list at its top-level commas.</summary>
        static List<string> SplitArguments(string list)
        {
            var arguments = new List<string>();
            int depth = 0, start = 0;
            bool quoted = false;
            for (int i = 0; i < list.Length; i++)
            {
                char c = list[i];
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (quoted)
                {
                    continue;
                }
                else if (c == '(' || c == '[' || c == '{')
                {
                    depth++;
                }
                else if (c == ')' || c == ']' || c == '}')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    arguments.Add(list.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            string last = list.Substring(start).Trim();
            if (last.Length > 0 || arguments.Count > 0)
            {
                arguments.Add(last);
            }
            return arguments;
        }

        /// <summary>
        /// Recovers the value a generator formula encodes, as an RDL expression, or null when it cannot be read.
        /// <para>
        /// The IDAutomation template begins with the report author's own data, assigned to <c>DataToEncode</c>, and
        /// only then runs the encoder that turns it into the string its font draws as bars. Those first statements
        /// are the value a Bold Reports barcode item must be given; the encoded string would make it encode twice.
        /// Only the shapes the template produces are accepted — one assignment, or a two-branch choice — because a
        /// value guessed out of anything more elaborate would be a barcode that scans to the wrong thing.
        /// </para>
        /// </summary>
        public static string ReadEncodedValue(string functionSource, IReadOnlyList<string> arguments)
        {
            if (string.IsNullOrWhiteSpace(functionSource))
            {
                return null;
            }

            var statements = new List<string>();
            foreach (string raw in functionSource.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                // The encoder starts working on DataToEncode; everything the author wrote comes before that.
                if (Regex.IsMatch(line, @"Len\s*\(\s*DataToEncode\s*\)", RegexOptions.IgnoreCase)
                    || line.IndexOf("DataToFormat", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    break;
                }
                if (line.Length == 0 || line.StartsWith("'", StringComparison.Ordinal)
                    || line.StartsWith("Dim ", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("Function ", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("Public Function ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                // The template also sets the encoder's own dials here (bar height, correction level). Only what
                // decides DataToEncode is the author's data.
                if (Regex.IsMatch(line, @"^DataToEncode\s*=", RegexOptions.IgnoreCase)
                    || Regex.IsMatch(line, @"^(If\s+.+\s+Then|Else|End\s+If)$", RegexOptions.IgnoreCase))
                {
                    statements.Add(line);
                }
            }

            string value = ReadAssignment(statements);
            return value == null || !IsReadableValue(value) ? null : Substitute(value, arguments);
        }

        /// <summary>
        /// Whether a recovered value is built only from the function's own arguments, literals and string functions
        /// that mean the same in an RDL expression. Anything else — a variable the encoder set, a helper that only
        /// exists inside the generator — would not carry over, so the value is treated as unreadable.
        /// </summary>
        static bool IsReadableValue(string value)
        {
            string rest = Regex.Replace(value, "\"(?:[^\"]|\"\")*\"", string.Empty);
            rest = Regex.Replace(rest, @"\b(Replace|Trim|LTrim|RTrim|CStr|CDbl|CInt|Mid|Left|Right|UCase|LCase|Len|Format|IIf|IsNothing)\s*\(", "(", RegexOptions.IgnoreCase);
            rest = Regex.Replace(rest, @"\ba\d+\b|\d+|\bOr\b|\bAnd\b|\bNothing\b|[-+&*/=<>,()\s]", string.Empty, RegexOptions.IgnoreCase);
            return rest.Length == 0;
        }

        /// <summary>The DataToEncode the statements settle on: one assignment, or an If/Else of two, else null.</summary>
        static string ReadAssignment(IReadOnlyList<string> statements)
        {
            string Assigned(string line)
            {
                Match m = Regex.Match(line, @"^DataToEncode\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }

            if (statements.Count == 1)
            {
                return Assigned(statements[0]);
            }

            // If <condition> Then / DataToEncode = <then> / Else / DataToEncode = <else> / End If
            if (statements.Count == 5)
            {
                Match head = Regex.Match(statements[0], @"^If\s+(.+?)\s*Then$", RegexOptions.IgnoreCase);
                string then = Assigned(statements[1]);
                bool otherwise = Regex.IsMatch(statements[2], @"^Else$", RegexOptions.IgnoreCase);
                string last = Assigned(statements[3]);
                bool end = Regex.IsMatch(statements[4], @"^End\s+If$", RegexOptions.IgnoreCase);
                if (head.Success && then != null && otherwise && last != null && end)
                {
                    string condition = Condition(head.Groups[1].Value);
                    return condition == null ? null : "IIf(" + condition + ", " + then + ", " + last + ")";
                }
            }
            return null;
        }

        /// <summary>The template's own null/empty test, as an RDL expression; null when it is anything else.</summary>
        static string Condition(string condition)
        {
            string text = Regex.Replace(condition, @"crIsNull\s*\(\s*(a\d+)\s*\)", "IsNothing($1)", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"crLength\s*\(\s*(a\d+)\s*\)", "Len(CStr($1))", RegexOptions.IgnoreCase);
            // Only the pieces the template uses may remain: the tests above, the arguments, numbers and Or/And.
            string rest = Regex.Replace(text, @"IsNothing\s*\(\s*a\d+\s*\)|Len\s*\(\s*CStr\s*\(\s*a\d+\s*\)\s*\)|\ba\d+\b|\d+|\bOr\b|\bAnd\b|[=<>()\s]", string.Empty, RegexOptions.IgnoreCase);
            return rest.Length == 0 ? text : null;
        }

        /// <summary>Puts the call's arguments in place of the function's a1, a2 … parameters.</summary>
        static string Substitute(string expression, IReadOnlyList<string> arguments) =>
            Regex.Replace(expression, @"\ba(\d+)\b", match =>
            {
                int index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
                return index >= 0 && index < arguments.Count ? "(" + arguments[index] + ")" : match.Value;
            });

        public static string UnwrapGeneratorCall(string expression, Func<string, bool> isGeneratorFunction)
        {
            if (string.IsNullOrWhiteSpace(expression) || isGeneratorFunction == null)
            {
                return null;
            }

            Match call = Regex.Match(expression, @"Code\.(Formula_[A-Za-z0-9_]+)\s*\(", RegexOptions.CultureInvariant);
            if (!call.Success || !isGeneratorFunction(call.Groups[1].Value))
            {
                return null;
            }

            // Take the single argument, balancing brackets so that a nested call survives.
            int open = call.Index + call.Length;
            int depth = 1;
            for (int i = open; i < expression.Length; i++)
            {
                char c = expression[i];
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        string argument = expression.Substring(open, i - open).Trim();
                        // A call carrying more than one argument is the converter's own way of handing a formula the
                        // Crystal fields its body reads, not a generator wrapped around the value to encode. Which of
                        // them holds the data is not knowable from here, so report that it cannot be unwrapped rather
                        // than splicing an argument list in as if it were an expression.
                        return argument.Length == 0 || HasTopLevelComma(argument) ? null : argument;
                    }
                }
            }
            return null;
        }
    }
}
