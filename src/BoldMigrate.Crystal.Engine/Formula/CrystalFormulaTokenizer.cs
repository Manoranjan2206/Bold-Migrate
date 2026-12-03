using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Token kinds of Crystal formula syntax.
    /// </summary>
    public enum CrystalTokenKind
    {
        /// <summary>A numeric literal.</summary>
        Number,
        /// <summary>A string literal (double or single quoted).</summary>
        StringLiteral,
        /// <summary>A date/time literal between '#' characters.</summary>
        Date,
        /// <summary>A reference between braces: {Table.Field}, {@Formula}, {?Parameter}, {#RunningTotal}, {%SqlExpression}.</summary>
        Reference,
        /// <summary>An identifier or keyword.</summary>
        Identifier,
        /// <summary>An operator or punctuation symbol.</summary>
        Symbol,
        /// <summary>End of input.</summary>
        End,
    }

    /// <summary>
    /// One token of a Crystal formula.
    /// </summary>
    public sealed class CrystalToken
    {
        /// <summary>Creates a token.</summary>
        public CrystalToken(CrystalTokenKind kind, string text, int position)
        {
            Kind = kind;
            Text = text;
            Position = position;
        }

        /// <summary>Gets the token kind.</summary>
        public CrystalTokenKind Kind { get; }

        /// <summary>
        /// Gets the token text: the decoded value for strings, the inside of the braces for references, the inside of
        /// the '#' characters for dates, and the source text otherwise.
        /// </summary>
        public string Text { get; }

        /// <summary>Gets the zero-based position of the token in the formula.</summary>
        public int Position { get; }

        /// <summary>Returns true when this is an identifier or keyword equal to <paramref name="word"/> (case-insensitive).</summary>
        public bool IsWord(string word) =>
            Kind == CrystalTokenKind.Identifier && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);

        /// <summary>Returns true when this is the symbol <paramref name="symbol"/>.</summary>
        public bool IsSymbol(string symbol) => Kind == CrystalTokenKind.Symbol && Text == symbol;

        /// <inheritdoc />
        public override string ToString() => $"{Kind}:{Text}";
    }

    /// <summary>
    /// Splits Crystal formula text (Crystal syntax) into tokens. Comments (<c>//</c> to the end of the line) are skipped
    /// only outside string literals.
    /// </summary>
    public static class CrystalFormulaTokenizer
    {
        // Longest symbols first so ":=" wins over ":" and "<=" over "<".
        private static readonly string[] Symbols =
        {
            ":=", "<>", "<=", ">=", "(", ")", "[", "]", ",", ";", ":", "=", "<", ">", "+", "-", "*", "/", "\\", "^", "&", "%",
        };

        /// <summary>
        /// Tokenizes <paramref name="formula"/>.
        /// </summary>
        /// <exception cref="FormulaSyntaxException">The text contains an unterminated literal or an unknown character.</exception>
        public static IReadOnlyList<CrystalToken> Tokenize(string formula)
        {
            var tokens = new List<CrystalToken>();
            string text = formula ?? string.Empty;
            int i = 0;

            while (i < text.Length)
            {
                char c = text[i];

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n' && text[i] != '\r')
                        i++;
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    tokens.Add(ReadString(text, ref i, c));
                    continue;
                }

                if (c == '{')
                {
                    int end = text.IndexOf('}', i + 1);
                    if (end < 0)
                        throw new FormulaSyntaxException("Unterminated reference starting at " + i.ToString(CultureInfo.InvariantCulture));
                    tokens.Add(new CrystalToken(CrystalTokenKind.Reference, text.Substring(i + 1, end - i - 1).Trim(), i));
                    i = end + 1;
                    continue;
                }

                if (c == '#')
                {
                    int end = text.IndexOf('#', i + 1);
                    if (end < 0)
                        throw new FormulaSyntaxException("Unterminated date literal starting at " + i.ToString(CultureInfo.InvariantCulture));
                    tokens.Add(new CrystalToken(CrystalTokenKind.Date, text.Substring(i + 1, end - i - 1).Trim(), i));
                    i = end + 1;
                    continue;
                }

                if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])) ||
                    (c == '$' && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] == '.')))
                {
                    tokens.Add(ReadNumber(text, ref i));
                    continue;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                        i++;
                    tokens.Add(new CrystalToken(CrystalTokenKind.Identifier, text.Substring(start, i - start), start));
                    continue;
                }

                string symbol = MatchSymbol(text, i);
                if (symbol == null)
                    throw new FormulaSyntaxException($"Unexpected character '{c}' at {i.ToString(CultureInfo.InvariantCulture)}");
                tokens.Add(new CrystalToken(CrystalTokenKind.Symbol, symbol, i));
                i += symbol.Length;
            }

            tokens.Add(new CrystalToken(CrystalTokenKind.End, string.Empty, text.Length));
            return tokens;
        }

        private static CrystalToken ReadString(string text, ref int i, char quote)
        {
            int start = i;
            var value = new StringBuilder();
            i++;
            while (true)
            {
                if (i >= text.Length)
                    throw new FormulaSyntaxException("Unterminated string starting at " + start.ToString(CultureInfo.InvariantCulture));
                if (text[i] == quote)
                {
                    // A doubled quote is an escaped quote character.
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        value.Append(quote);
                        i += 2;
                        continue;
                    }
                    i++;
                    break;
                }
                value.Append(text[i]);
                i++;
            }
            return new CrystalToken(CrystalTokenKind.StringLiteral, value.ToString(), start);
        }

        private static CrystalToken ReadNumber(string text, ref int i)
        {
            int start = i;
            if (text[i] == '$')
                i++;
            int digitsStart = i;
            while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.'))
                i++;
            return new CrystalToken(CrystalTokenKind.Number, text.Substring(digitsStart, i - digitsStart), start);
        }

        private static string MatchSymbol(string text, int i)
        {
            foreach (string symbol in Symbols)
            {
                if (string.CompareOrdinal(text, i, symbol, 0, symbol.Length) == 0)
                    return symbol;
            }
            return null;
        }
    }

    /// <summary>
    /// The formula text is not valid Crystal syntax.
    /// </summary>
    public sealed class FormulaSyntaxException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public FormulaSyntaxException(string message) : base(message) { }
    }

    /// <summary>
    /// The formula is valid Crystal syntax but uses a construct that has no SSRS expression equivalent in this converter.
    /// </summary>
    public sealed class FormulaNotTranslatableException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public FormulaNotTranslatableException(string message) : base(message) { }
    }
}
