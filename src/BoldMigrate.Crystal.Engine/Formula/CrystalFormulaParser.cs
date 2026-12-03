using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Parses Crystal formula text (Crystal syntax) into a <see cref="FormulaNode"/> tree, following Crystal's operator
    /// precedence, lowest first: imp, eqv, xor, or, and, not, comparison (= &lt;&gt; &lt; &gt; &lt;= &gt;= in like startswith),
    /// &amp;, + -, mod, \, * / %, ^, unary - +, subscript, primary.
    /// </summary>
    public sealed class CrystalFormulaParser
    {
        private static readonly HashSet<string> VariableTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "numberVar", "currencyVar", "booleanVar", "stringVar", "dateVar", "timeVar", "dateTimeVar",
        };

        private static readonly HashSet<string> VariableScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "local", "global", "shared",
        };

        // Words that end an expression; they never start an operand.
        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "then", "else", "case", "default", "to", "_to", "to_", "_to_", "and", "or", "xor", "eqv", "imp", "mod", "in",
            "like", "startswith", "do", "step",
        };

        // Longest first, so "<=" is tried before "<".
        private static readonly string[] ComparisonSymbols = { "=", "<>", "<=", ">=", "<", ">" };

        private readonly IReadOnlyList<CrystalToken> _tokens;
        private int _position;

        private CrystalFormulaParser(IReadOnlyList<CrystalToken> tokens)
        {
            _tokens = tokens;
        }

        /// <summary>
        /// Parses a complete formula.
        /// </summary>
        /// <exception cref="FormulaSyntaxException">The formula is not valid Crystal syntax.</exception>
        /// <exception cref="FormulaNotTranslatableException">The formula uses loops.</exception>
        public static FormulaNode Parse(string formula)
        {
            var parser = new CrystalFormulaParser(CrystalFormulaTokenizer.Tokenize(formula));
            FormulaNode result = parser.ParseBlock(endSymbol: null);
            if (parser.Current.Kind != CrystalTokenKind.End)
                throw parser.Error("Unexpected '" + parser.Current.Text + "'");
            return result;
        }

        private CrystalToken Current => _tokens[_position];

        private CrystalToken Peek(int offset = 1) => _tokens[Math.Min(_position + offset, _tokens.Count - 1)];

        private CrystalToken Next() => _tokens[_position++];

        private bool AcceptWord(string word)
        {
            if (!Current.IsWord(word))
                return false;
            _position++;
            return true;
        }

        private bool AcceptSymbol(string symbol)
        {
            if (!Current.IsSymbol(symbol))
                return false;
            _position++;
            return true;
        }

        private void ExpectSymbol(string symbol)
        {
            if (!AcceptSymbol(symbol))
                throw Error($"Expected '{symbol}' but found '{Current.Text}'");
        }

        private void ExpectWord(string word)
        {
            if (!AcceptWord(word))
                throw Error($"Expected '{word}' but found '{Current.Text}'");
        }

        private FormulaSyntaxException Error(string message) =>
            new FormulaSyntaxException(message + " at " + Current.Position.ToString(CultureInfo.InvariantCulture));

        // Statements separated by ';'. A trailing ';' is allowed. Stops at endSymbol (")") or end of input.
        private FormulaNode ParseBlock(string endSymbol)
        {
            var statements = new List<FormulaNode>();
            while (true)
            {
                while (AcceptSymbol(";")) { }
                if (Current.Kind == CrystalTokenKind.End || (endSymbol != null && Current.IsSymbol(endSymbol)))
                    break;

                statements.Add(ParseStatement());

                if (!AcceptSymbol(";"))
                    break;
            }

            if (statements.Count == 0)
                return new LiteralNode(FormulaType.Text, string.Empty);
            return statements.Count == 1 ? statements[0] : new BlockNode(statements);
        }

        private FormulaNode ParseStatement()
        {
            // [scope] typeVar name [:= value]
            int start = _position;
            string scope = null;
            if (Current.Kind == CrystalTokenKind.Identifier && VariableScopes.Contains(Current.Text))
            {
                scope = Next().Text;
            }
            if (Current.Kind == CrystalTokenKind.Identifier && VariableTypes.Contains(Current.Text))
            {
                string type = Next().Text;
                if (AcceptWord("array"))
                    type += " Array";
                AcceptWord("range");
                if (Current.Kind != CrystalTokenKind.Identifier)
                    throw Error("Expected a variable name");
                string name = Next().Text;
                FormulaNode initial = AcceptSymbol(":=") ? ParseExpression() : null;
                return new VariableDeclarationNode(scope ?? "global", type, name, initial);
            }
            _position = start;

            if (AcceptWord("for"))
            {
                if (Current.Kind != CrystalTokenKind.Identifier)
                    throw Error("Expected the For loop variable");
                string variable = Next().Text;
                ExpectSymbol(":=");
                FormulaNode from = ParseExpression();
                ExpectWord("to");
                FormulaNode to = ParseExpression();
                FormulaNode step = AcceptWord("step") ? ParseExpression() : null;
                ExpectWord("do");
                return new ForNode(variable, from, to, step, ParseStatement());
            }

            if (AcceptWord("while"))
            {
                FormulaNode condition = ParseExpression();
                ExpectWord("do");
                return new WhileNode(condition, ParseStatement(), testAfterBody: false);
            }

            if (AcceptWord("do"))
            {
                FormulaNode body = ParseStatement();
                ExpectWord("while");
                return new WhileNode(ParseExpression(), body, testAfterBody: true);
            }

            if (Current.IsWord("exit") && (Peek().IsWord("for") || Peek().IsWord("while") || Peek().IsWord("do")))
            {
                Next();
                return new ExitNode(Next().IsWord("for"));
            }

            if (Current.Kind == CrystalTokenKind.Identifier && Peek().IsSymbol(":="))
            {
                string name = Next().Text;
                Next();
                return new AssignmentNode(name, ParseExpression());
            }

            // Redim [Preserve] name[size]
            if (Current.IsWord("redim"))
            {
                Next();
                bool preserve = AcceptWord("preserve");
                if (Current.Kind != CrystalTokenKind.Identifier)
                    throw Error("Expected the array to redimension");
                string array = Next().Text;
                ExpectSymbol("[");
                FormulaNode size = ParseExpression();
                ExpectSymbol("]");
                return new RedimNode(array, size, preserve);
            }

            // name[index] := value (an array element)
            if (Current.Kind == CrystalTokenKind.Identifier && Peek().IsSymbol("["))
            {
                int start2 = _position;
                string name = Next().Text;
                Next();
                FormulaNode index = ParseExpression();
                if (AcceptSymbol("]") && AcceptSymbol(":="))
                    return new AssignmentNode(name, ParseExpression(), index);
                _position = start2;
            }

            return ParseExpression();
        }

        /// <summary>Parses an expression at the lowest precedence.</summary>
        private FormulaNode ParseExpression() => ParseImp();

        private FormulaNode ParseImp() => ParseLeft(ParseEqv, "imp");

        private FormulaNode ParseEqv() => ParseLeft(ParseXor, "eqv");

        private FormulaNode ParseXor() => ParseLeft(ParseOr, "xor");

        private FormulaNode ParseOr() => ParseLeft(ParseAnd, "or");

        private FormulaNode ParseAnd() => ParseLeft(ParseNot, "and");

        private FormulaNode ParseLeft(Func<FormulaNode> operand, string word)
        {
            FormulaNode left = operand();
            while (AcceptWord(word))
                left = new BinaryNode(word, left, operand());
            return left;
        }

        private FormulaNode ParseNot()
        {
            if (AcceptWord("not"))
                return new UnaryNode("not", ParseNot());
            return ParseComparison();
        }

        private FormulaNode ParseComparison()
        {
            FormulaNode left = ParseConcat();
            while (true)
            {
                string op = null;
                foreach (string symbol in ComparisonSymbols)
                {
                    if (Current.IsSymbol(symbol))
                    {
                        op = symbol;
                        break;
                    }
                }

                if (op != null)
                {
                    Next();
                    left = new BinaryNode(op, left, ParseConcat());
                    continue;
                }

                if (AcceptWord("in"))
                {
                    left = new BinaryNode("in", left, ParseRangeOrValue());
                    continue;
                }

                if (AcceptWord("like"))
                {
                    left = new BinaryNode("like", left, ParseConcat());
                    continue;
                }

                if (AcceptWord("startswith"))
                {
                    left = new BinaryNode("startswith", left, ParseConcat());
                    continue;
                }

                return left;
            }
        }

        /// <summary>
        /// A value that may be a range: <c>a to b</c>, <c>a _to b</c>, <c>a to_ b</c>, <c>a _to_ b</c>, or one-sided
        /// <c>UpFrom a</c>, <c>UpFrom_ a</c>, <c>UpTo a</c>, <c>UpTo_ a</c>.
        /// </summary>
        private FormulaNode ParseRangeOrValue()
        {
            if (Current.IsWord("UpFrom") || Current.IsWord("UpFrom_"))
            {
                bool exclusive = Next().Text.EndsWith("_", StringComparison.Ordinal);
                return new RangeNode(ParseConcat(), null, exclusive, false);
            }
            if (Current.IsWord("UpTo") || Current.IsWord("UpTo_"))
            {
                bool exclusive = Next().Text.EndsWith("_", StringComparison.Ordinal);
                return new RangeNode(null, ParseConcat(), false, exclusive);
            }

            FormulaNode low = ParseConcat();
            foreach (string word in new[] { "to", "_to", "to_", "_to_" })
            {
                if (AcceptWord(word))
                {
                    return new RangeNode(low, ParseConcat(), word.StartsWith("_", StringComparison.Ordinal), word.EndsWith("_", StringComparison.Ordinal));
                }
            }
            return low;
        }

        private FormulaNode ParseConcat()
        {
            FormulaNode left = ParseAdditive();
            while (AcceptSymbol("&"))
                left = new BinaryNode("&", left, ParseAdditive());
            return left;
        }

        private FormulaNode ParseAdditive()
        {
            FormulaNode left = ParseMod();
            while (true)
            {
                if (AcceptSymbol("+"))
                    left = new BinaryNode("+", left, ParseMod());
                else if (AcceptSymbol("-"))
                    left = new BinaryNode("-", left, ParseMod());
                else
                    return left;
            }
        }

        private FormulaNode ParseMod()
        {
            FormulaNode left = ParseIntegerDivision();
            while (AcceptWord("mod"))
                left = new BinaryNode("mod", left, ParseIntegerDivision());
            return left;
        }

        private FormulaNode ParseIntegerDivision()
        {
            FormulaNode left = ParseMultiplicative();
            while (AcceptSymbol("\\"))
                left = new BinaryNode("\\", left, ParseMultiplicative());
            return left;
        }

        private FormulaNode ParseMultiplicative()
        {
            FormulaNode left = ParsePower();
            while (true)
            {
                if (AcceptSymbol("*"))
                    left = new BinaryNode("*", left, ParsePower());
                else if (AcceptSymbol("/"))
                    left = new BinaryNode("/", left, ParsePower());
                else if (AcceptSymbol("%"))
                    left = new BinaryNode("%", left, ParsePower());
                else
                    return left;
            }
        }

        private FormulaNode ParsePower()
        {
            FormulaNode left = ParseUnary();
            while (AcceptSymbol("^"))
                left = new BinaryNode("^", left, ParseUnary());
            return left;
        }

        private FormulaNode ParseUnary()
        {
            if (AcceptSymbol("-"))
                return new UnaryNode("-", ParseUnary());
            if (AcceptSymbol("+"))
                return ParseUnary();
            return ParsePostfix();
        }

        private FormulaNode ParsePostfix()
        {
            FormulaNode node = ParsePrimary();
            while (Current.IsSymbol("["))
            {
                Next();
                FormulaNode index = ParseExpression();
                ExpectSymbol("]");
                node = new SubscriptNode(node, index);
            }
            return node;
        }

        private FormulaNode ParsePrimary()
        {
            CrystalToken token = Current;
            switch (token.Kind)
            {
                case CrystalTokenKind.Number:
                    Next();
                    return new LiteralNode(FormulaType.Number, token.Text);
                case CrystalTokenKind.StringLiteral:
                    Next();
                    return new LiteralNode(FormulaType.Text, token.Text);
                case CrystalTokenKind.Date:
                    Next();
                    return new LiteralNode(FormulaType.DateTime, token.Text);
                case CrystalTokenKind.Reference:
                    Next();
                    return new ReferenceNode(token.Text);
                case CrystalTokenKind.Symbol:
                    if (AcceptSymbol("("))
                    {
                        FormulaNode inner = ParseBlock(")");
                        ExpectSymbol(")");
                        return inner;
                    }
                    if (AcceptSymbol("["))
                    {
                        var items = new List<FormulaNode>();
                        if (!Current.IsSymbol("]"))
                        {
                            do
                            {
                                items.Add(ParseRangeOrValue());
                            }
                            while (AcceptSymbol(","));
                        }
                        ExpectSymbol("]");
                        return new ArrayNode(items);
                    }
                    throw Error("Unexpected '" + token.Text + "'");
                case CrystalTokenKind.Identifier:
                    return ParseIdentifierPrimary();
                default:
                    throw Error("Unexpected end of formula");
            }
        }

        private FormulaNode ParseIdentifierPrimary()
        {
            CrystalToken token = Current;

            if (token.IsWord("if"))
            {
                Next();
                FormulaNode condition = ParseExpression();
                ExpectWord("then");
                FormulaNode then = ParseStatement();
                FormulaNode otherwise = AcceptWord("else") ? ParseStatement() : null;
                return new IfNode(condition, then, otherwise);
            }

            if (token.IsWord("select"))
            {
                Next();
                return ParseSelect();
            }

            if (token.IsWord("true") || token.IsWord("false"))
            {
                Next();
                return new LiteralNode(FormulaType.Boolean, token.IsWord("true") ? "True" : "False");
            }

            if (Reserved.Contains(token.Text))
                throw Error("Unexpected '" + token.Text + "'");

            Next();
            if (AcceptSymbol("("))
            {
                var arguments = new List<FormulaNode>();
                if (!Current.IsSymbol(")"))
                {
                    do
                    {
                        arguments.Add(ParseArgument());
                    }
                    while (AcceptSymbol(","));
                }
                ExpectSymbol(")");
                return new CallNode(token.Text, arguments);
            }

            return new IdentifierNode(token.Text);
        }

        /// <summary>
        /// A function argument: a full expression (comparisons included, as in <c>IIf({a} = 1, …)</c>), or a range
        /// <c>a to b</c> / <c>UpFrom a</c> / <c>UpTo b</c>.
        /// </summary>
        private FormulaNode ParseArgument()
        {
            if (Current.IsWord("UpFrom") || Current.IsWord("UpFrom_") || Current.IsWord("UpTo") || Current.IsWord("UpTo_"))
                return ParseRangeOrValue();

            FormulaNode value = ParseExpression();
            foreach (string word in new[] { "to", "_to", "to_", "_to_" })
            {
                if (AcceptWord(word))
                    return new RangeNode(value, ParseConcat(), word.StartsWith("_", StringComparison.Ordinal), word.EndsWith("_", StringComparison.Ordinal));
            }
            return value;
        }

        private SelectNode ParseSelect()
        {
            FormulaNode selector = ParseExpression();
            var cases = new List<CaseClause>();
            FormulaNode defaultResult = null;

            while (true)
            {
                if (AcceptWord("case"))
                {
                    var values = new List<FormulaNode>();
                    do
                    {
                        values.Add(ParseCaseValue());
                    }
                    while (AcceptSymbol(","));
                    ExpectSymbol(":");
                    cases.Add(new CaseClause(values, ParseStatement()));
                    continue;
                }

                if (AcceptWord("default"))
                {
                    ExpectSymbol(":");
                    defaultResult = ParseStatement();
                    continue;
                }

                break;
            }

            if (cases.Count == 0 && defaultResult == null)
                throw Error("A select needs at least one case");
            return new SelectNode(selector, cases, defaultResult);
        }

        // A case value: a range, or a full expression (Select True Case {a} > 1 : …).
        private FormulaNode ParseCaseValue()
        {
            // Is >= n, Is > n, Is <= n, Is < n: a one-sided range.
            if (Current.IsWord("is") && Peek().Kind == CrystalTokenKind.Symbol && new[] { ">=", ">", "<=", "<" }.Contains(Peek().Text))
            {
                Next();
                string op = Next().Text;
                FormulaNode bound = ParseRangeOrValue();
                return op[0] == '>' ? new RangeNode(bound, null, op.Length == 1, false) : new RangeNode(null, bound, false, op.Length == 1);
            }
            int start = _position;
            FormulaNode value = ParseRangeOrValue();
            if (value is RangeNode)
                return value;

            // Re-parse as a full expression when the value continues with a comparison or logical operator.
            if (Current.Kind == CrystalTokenKind.Symbol && ComparisonSymbols.Contains(Current.Text) ||
                Current.IsWord("and") || Current.IsWord("or") || Current.IsWord("in") || Current.IsWord("like"))
            {
                _position = start;
                return ParseExpression();
            }
            return value;
        }
    }
}
