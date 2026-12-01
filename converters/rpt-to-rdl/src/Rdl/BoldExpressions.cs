using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Rdl
{
    /// <summary>
    /// Rewrites RDL expressions into forms Bold Reports' expression parser reads:
    /// <list type="bullet">
    /// <item>It fails on a Not that follows a binary operator ("a And Not b", "a = Not b"), which VB reads; such a Not
    /// is parenthesised with its operand: "a And (Not b)". The operand runs, as in VB, up to the next
    /// And/Or/AndAlso/OrElse/Xor, comma or closing parenthesis at its own level.</item>
    /// <item>It splits the arguments of If/IIf wrongly when one holds a string with an escaped quote ("a "" b"), so
    /// such a string becomes a concatenation with Chr(34): ("a " &amp; Chr(34) &amp; " b").</item>
    /// </list>
    /// </summary>
    internal static class BoldExpressions
    {
        static readonly HashSet<string> Logical = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "And", "Or", "AndAlso", "OrElse", "Xor" };

        public static void Apply(XElement root)
        {
            foreach (XElement element in root.Descendants().Where(e => e.Name.Namespace == R.Ns && e.Name.LocalName != "Code" && !e.HasElements))
            {
                if (element.Value.StartsWith("=", StringComparison.Ordinal))
                {
                    string body = element.Value.Substring(1);
                    string fixedBody = NumberLikeStrings(ParenthesiseNot(QuotesAsChr(body)));
                    if (fixedBody != body)
                    {
                        element.Value = "=" + fixedBody;
                    }
                }
            }
        }

        public static string QuotesAsChr(string expression)
        {
            List<Token> literals = Tokenize(expression).Where(t => t.Kind == TokenKind.Literal && t.Text.Length > 3 && t.Text[0] == '"' && t.Text.EndsWith("\"", StringComparison.Ordinal) &&
                                                                    t.Text.IndexOf("\"\"", 1, t.Text.Length - 2, StringComparison.Ordinal) >= 0).ToList();
            // From the end, so the earlier literals keep their positions.
            for (int i = literals.Count - 1; i >= 0; i--)
            {
                Token literal = literals[i];
                string[] parts = literal.Text.Substring(1, literal.Text.Length - 2).Split(new[] { "\"\"" }, StringSplitOptions.None);
                string concatenation = "(" + string.Join(" & Chr(34) & ", parts.Select(part => "\"" + part + "\"")) + ")";
                expression = expression.Substring(0, literal.Start) + concatenation + expression.Substring(literal.Start + literal.Text.Length);
            }
            return expression;
        }

        /// <summary>
        /// Bold Reports reads a string literal that looks like a number in scientific notation as a number, and fails on
        /// it: the hex colour "#2e5496" (2e5496) is one. Such a literal is written as two joined halves.
        /// </summary>
        public static string NumberLikeStrings(string expression)
        {
            List<Token> literals = Tokenize(expression).Where(t => t.Kind == TokenKind.Literal && System.Text.RegularExpressions.Regex.IsMatch(t.Text, "^\"#?[0-9]+[eE][0-9]+\"$")).ToList();
            for (int i = literals.Count - 1; i >= 0; i--)
            {
                Token literal = literals[i];
                string inner = literal.Text.Substring(1, literal.Text.Length - 2);
                int split = inner.IndexOfAny(new[] { 'e', 'E' });
                string joined = "(\"" + inner.Substring(0, split) + "\" & \"" + inner.Substring(split) + "\")";
                expression = expression.Substring(0, literal.Start) + joined + expression.Substring(literal.Start + literal.Text.Length);
            }
            return expression;
        }

        public static string ParenthesiseNot(string expression)
        {
            // Each pass wraps the first Not that follows an operator; a wrapped Not follows "(" and is left alone.
            for (int guard = 0; guard < 1000; guard++)
            {
                List<Token> tokens = Tokenize(expression);
                int not = -1;
                for (int i = 1; i < tokens.Count; i++)
                {
                    if (tokens[i].IsWord("Not") && FollowsOperator(tokens[i - 1]))
                    {
                        not = i;
                        break;
                    }
                }
                if (not < 0)
                {
                    return expression;
                }
                int start = tokens[not].Start, end = OperandEnd(expression, tokens, not + 1);
                string operand = expression.Substring(start, end - start), trimmed = operand.TrimEnd();
                expression = expression.Substring(0, start) + "(" + trimmed + ")" + operand.Substring(trimmed.Length) + expression.Substring(end);
            }
            return expression;
        }

        static bool FollowsOperator(Token previous) =>
            previous.Kind == TokenKind.Word ? Logical.Contains(previous.Text) || previous.IsWord("Not") || previous.IsWord("Like") || previous.IsWord("Is") || previous.IsWord("Mod")
                : previous.Kind == TokenKind.Symbol && previous.Text != "(" && previous.Text != "," && previous.Text != ")" && previous.Text != "!" && previous.Text != ".";

        /// <summary>The end (exclusive) of the operand of the Not before token <paramref name="from"/>.</summary>
        static int OperandEnd(string expression, List<Token> tokens, int from)
        {
            int depth = 0;
            for (int i = from; i < tokens.Count; i++)
            {
                Token t = tokens[i];
                if (t.Text == "(")
                {
                    depth++;
                }
                else if (t.Text == ")")
                {
                    if (depth == 0)
                    {
                        return t.Start;
                    }
                    depth--;
                }
                else if (depth == 0 && (t.Text == "," || (t.Kind == TokenKind.Word && Logical.Contains(t.Text) && !Member(tokens, i))))
                {
                    return t.Start;
                }
            }
            return expression.Length;
        }

        // Fields!And.Value / x.Or: a name after ! or . is a member, not an operator.
        static bool Member(List<Token> tokens, int i) => i > 0 && (tokens[i - 1].Text == "!" || tokens[i - 1].Text == ".");

        enum TokenKind { Word, Symbol, Literal }

        struct Token
        {
            public TokenKind Kind;
            public string Text;
            public int Start;

            public bool IsWord(string word) => Kind == TokenKind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
        }

        static List<Token> Tokenize(string s)
        {
            var tokens = new List<Token>();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                int start = i;
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    // String literal; "" is an escaped quote.
                    i++;
                    while (i < s.Length)
                    {
                        if (s[i] == '"')
                        {
                            if (i + 1 < s.Length && s[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        i++;
                    }
                    tokens.Add(new Token { Kind = TokenKind.Literal, Text = s.Substring(start, i - start), Start = start });
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_'))
                    {
                        i++;
                    }
                    tokens.Add(new Token { Kind = TokenKind.Word, Text = s.Substring(start, i - start), Start = start });
                }
                else if (char.IsDigit(c))
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.'))
                    {
                        i++;
                    }
                    tokens.Add(new Token { Kind = TokenKind.Literal, Text = s.Substring(start, i - start), Start = start });
                }
                else if (c == '#')
                {
                    // Date literal #...#.
                    int close = s.IndexOf('#', i + 1);
                    i = close < 0 ? s.Length : close + 1;
                    tokens.Add(new Token { Kind = TokenKind.Literal, Text = s.Substring(start, i - start), Start = start });
                }
                else if (c == '[')
                {
                    // Bracketed name [x].
                    int close = s.IndexOf(']', i + 1);
                    i = close < 0 ? s.Length : close + 1;
                    tokens.Add(new Token { Kind = TokenKind.Word, Text = s.Substring(start, i - start), Start = start });
                }
                else
                {
                    i++;
                    if ((c == '<' || c == '>') && i < s.Length && (s[i] == '=' || s[i] == '>'))
                    {
                        i++;
                    }
                    tokens.Add(new Token { Kind = TokenKind.Symbol, Text = s.Substring(start, i - start), Start = start });
                }
            }
            return tokens;
        }
    }
}
