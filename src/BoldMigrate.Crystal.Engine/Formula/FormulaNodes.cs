using System.Collections.Generic;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>The kind of a Crystal <c>{…}</c> reference.</summary>
    public enum ReferenceKind
    {
        /// <summary><c>{Table.Field}</c> or <c>{Field}</c>.</summary>
        Database,
        /// <summary><c>{@Formula}</c>.</summary>
        Formula,
        /// <summary><c>{?Parameter}</c>.</summary>
        Parameter,
        /// <summary><c>{#RunningTotal}</c>.</summary>
        RunningTotal,
        /// <summary><c>{%SqlExpression}</c>.</summary>
        SqlExpression,
    }

    /// <summary>A node of a parsed Crystal formula.</summary>
    public abstract class FormulaNode
    {
    }

    /// <summary>A literal value.</summary>
    public sealed class LiteralNode : FormulaNode
    {
        /// <summary>Creates a literal.</summary>
        public LiteralNode(FormulaType type, string text)
        {
            Type = type;
            Text = text;
        }

        /// <summary>Gets the literal's type.</summary>
        public FormulaType Type { get; }

        /// <summary>Gets the decoded text: the string value, the number as written, "True"/"False", or the date text.</summary>
        public string Text { get; }
    }

    /// <summary>A <c>{…}</c> reference.</summary>
    public sealed class ReferenceNode : FormulaNode
    {
        /// <summary>Creates a reference from the text between the braces.</summary>
        public ReferenceNode(string inner)
        {
            if (inner == null)
                throw new System.ArgumentNullException(nameof(inner));
            Raw = inner;
            string body = inner;
            switch (inner.Length > 0 ? inner[0] : ' ')
            {
                case '@': Kind = ReferenceKind.Formula; body = inner.Substring(1); break;
                case '?': Kind = ReferenceKind.Parameter; body = inner.Substring(1); break;
                case '#': Kind = ReferenceKind.RunningTotal; body = inner.Substring(1); break;
                case '%': Kind = ReferenceKind.SqlExpression; body = inner.Substring(1); break;
                default: Kind = ReferenceKind.Database; break;
            }

            body = body.Trim();
            int dot = Kind == ReferenceKind.Database ? body.LastIndexOf('.') : -1;
            if (dot > 0 && dot < body.Length - 1)
            {
                Table = body.Substring(0, dot).Trim();
                Name = body.Substring(dot + 1).Trim();
            }
            else
            {
                Name = body;
            }
        }

        /// <summary>Gets the reference kind.</summary>
        public ReferenceKind Kind { get; }

        /// <summary>Gets the table or command name of a database reference, or null.</summary>
        public string Table { get; }

        /// <summary>Gets the field, formula, parameter, running-total or SQL-expression name.</summary>
        public string Name { get; }

        /// <summary>Gets the text between the braces.</summary>
        public string Raw { get; }
    }

    /// <summary>A bare identifier: a zero-argument function, constant, keyword value or variable.</summary>
    public sealed class IdentifierNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public IdentifierNode(string name) { Name = name; }

        /// <summary>Gets the identifier as written.</summary>
        public string Name { get; }
    }

    /// <summary>A function call.</summary>
    public sealed class CallNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public CallNode(string name, IReadOnlyList<FormulaNode> arguments)
        {
            Name = name;
            Arguments = arguments;
        }

        /// <summary>Gets the function name as written.</summary>
        public string Name { get; }

        /// <summary>Gets the arguments.</summary>
        public IReadOnlyList<FormulaNode> Arguments { get; }
    }

    /// <summary>A unary operation: <c>-</c>, <c>+</c> or <c>not</c>.</summary>
    public sealed class UnaryNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public UnaryNode(string op, FormulaNode operand)
        {
            Operator = op;
            Operand = operand;
        }

        /// <summary>Gets the operator, lower case.</summary>
        public string Operator { get; }

        /// <summary>Gets the operand.</summary>
        public FormulaNode Operand { get; }
    }

    /// <summary>A binary operation.</summary>
    public sealed class BinaryNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public BinaryNode(string op, FormulaNode left, FormulaNode right)
        {
            Operator = op;
            Left = left;
            Right = right;
        }

        /// <summary>
        /// Gets the operator, lower case: <c>+ - * / \ ^ % mod &amp; = &lt;&gt; &lt; &gt; &lt;= &gt;= and or xor eqv imp like
        /// startswith in</c>.
        /// </summary>
        public string Operator { get; }

        /// <summary>Gets the left operand.</summary>
        public FormulaNode Left { get; }

        /// <summary>Gets the right operand.</summary>
        public FormulaNode Right { get; }
    }

    /// <summary>A range: <c>a to b</c> and its exclusive forms, or one-sided <c>UpFrom</c>/<c>UpTo</c>.</summary>
    public sealed class RangeNode : FormulaNode
    {
        /// <summary>Creates the node. Either bound may be null for a one-sided range.</summary>
        public RangeNode(FormulaNode low, FormulaNode high, bool lowExclusive, bool highExclusive)
        {
            Low = low;
            High = high;
            LowExclusive = lowExclusive;
            HighExclusive = highExclusive;
        }

        /// <summary>Gets the lower bound, or null.</summary>
        public FormulaNode Low { get; }

        /// <summary>Gets the upper bound, or null.</summary>
        public FormulaNode High { get; }

        /// <summary>Gets a value indicating whether the lower bound is excluded.</summary>
        public bool LowExclusive { get; }

        /// <summary>Gets a value indicating whether the upper bound is excluded.</summary>
        public bool HighExclusive { get; }
    }

    /// <summary>An array literal <c>[a, b, c]</c>.</summary>
    public sealed class ArrayNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public ArrayNode(IReadOnlyList<FormulaNode> items) { Items = items; }

        /// <summary>Gets the items; an item may be a <see cref="RangeNode"/>.</summary>
        public IReadOnlyList<FormulaNode> Items { get; }
    }

    /// <summary>An array subscript <c>a[i]</c>.</summary>
    public sealed class SubscriptNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public SubscriptNode(FormulaNode target, FormulaNode index)
        {
            Target = target;
            Index = index;
        }

        /// <summary>Gets the array.</summary>
        public FormulaNode Target { get; }

        /// <summary>Gets the 1-based index.</summary>
        public FormulaNode Index { get; }
    }

    /// <summary><c>if c then a [else b]</c>.</summary>
    public sealed class IfNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public IfNode(FormulaNode condition, FormulaNode then, FormulaNode otherwise)
        {
            Condition = condition;
            Then = then;
            Else = otherwise;
        }

        /// <summary>Gets the condition.</summary>
        public FormulaNode Condition { get; }

        /// <summary>Gets the value when the condition is true.</summary>
        public FormulaNode Then { get; }

        /// <summary>Gets the value when the condition is false, or null when there is no <c>else</c>.</summary>
        public FormulaNode Else { get; }
    }

    /// <summary>One <c>case</c> clause of a <c>select</c>.</summary>
    public sealed class CaseClause
    {
        /// <summary>Creates the clause.</summary>
        public CaseClause(IReadOnlyList<FormulaNode> values, FormulaNode result)
        {
            Values = values;
            Result = result;
        }

        /// <summary>Gets the values to match; a value may be a <see cref="RangeNode"/>.</summary>
        public IReadOnlyList<FormulaNode> Values { get; }

        /// <summary>Gets the result of the clause.</summary>
        public FormulaNode Result { get; }
    }

    /// <summary><c>select x case … default …</c>.</summary>
    public sealed class SelectNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public SelectNode(FormulaNode selector, IReadOnlyList<CaseClause> cases, FormulaNode defaultResult)
        {
            Selector = selector;
            Cases = cases;
            Default = defaultResult;
        }

        /// <summary>Gets the selector.</summary>
        public FormulaNode Selector { get; }

        /// <summary>Gets the case clauses in order.</summary>
        public IReadOnlyList<CaseClause> Cases { get; }

        /// <summary>Gets the default result, or null.</summary>
        public FormulaNode Default { get; }
    }

    /// <summary>A sequence of statements separated by <c>;</c>; its value is the value of the last one.</summary>
    public sealed class BlockNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public BlockNode(IReadOnlyList<FormulaNode> statements) { Statements = statements; }

        /// <summary>Gets the statements.</summary>
        public IReadOnlyList<FormulaNode> Statements { get; }
    }

    /// <summary>A variable declaration such as <c>shared numberVar total := 0</c>.</summary>
    public sealed class VariableDeclarationNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public VariableDeclarationNode(string scope, string variableType, string name, FormulaNode initialValue)
        {
            Scope = scope;
            VariableType = variableType;
            Name = name;
            InitialValue = initialValue;
        }

        /// <summary>Gets the scope keyword: local, global or shared (global when omitted).</summary>
        public string Scope { get; }

        /// <summary>Gets the type keyword, for example <c>numberVar</c>.</summary>
        public string VariableType { get; }

        /// <summary>Gets the variable name.</summary>
        public string Name { get; }

        /// <summary>Gets the initial value, or null.</summary>
        public FormulaNode InitialValue { get; }
    }

    /// <summary><c>For v := from To to [Step step] Do body</c>.</summary>
    public sealed class ForNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public ForNode(string variable, FormulaNode from, FormulaNode to, FormulaNode step, FormulaNode body)
        {
            Variable = variable;
            From = from;
            To = to;
            Step = step;
            Body = body;
        }

        /// <summary>Gets the loop variable.</summary>
        public string Variable { get; }

        /// <summary>Gets the start value.</summary>
        public FormulaNode From { get; }

        /// <summary>Gets the end value.</summary>
        public FormulaNode To { get; }

        /// <summary>Gets the step, or null for 1.</summary>
        public FormulaNode Step { get; }

        /// <summary>Gets the loop body.</summary>
        public FormulaNode Body { get; }
    }

    /// <summary><c>While cond Do body</c>, or <c>Do body While cond</c> when <see cref="TestAfterBody"/> is true.</summary>
    public sealed class WhileNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public WhileNode(FormulaNode condition, FormulaNode body, bool testAfterBody)
        {
            Condition = condition;
            Body = body;
            TestAfterBody = testAfterBody;
        }

        /// <summary>Gets the loop condition.</summary>
        public FormulaNode Condition { get; }

        /// <summary>Gets the loop body.</summary>
        public FormulaNode Body { get; }

        /// <summary>Gets a value indicating whether the condition is tested after the body (<c>Do … While</c>).</summary>
        public bool TestAfterBody { get; }
    }

    /// <summary><c>Exit For</c> or <c>Exit While</c>.</summary>
    public sealed class ExitNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public ExitNode(bool exitsFor) { ExitsFor = exitsFor; }

        /// <summary>Gets a value indicating whether this exits a For loop (otherwise a While/Do loop).</summary>
        public bool ExitsFor { get; }
    }

    /// <summary>An assignment <c>name := value</c>.</summary>
    public sealed class AssignmentNode : FormulaNode
    {
        /// <summary>Creates the node; <paramref name="index"/> is the (1-based) element of an array variable, or null.</summary>
        public AssignmentNode(string name, FormulaNode value, FormulaNode index = null)
        {
            Name = name;
            Value = value;
            Index = index;
        }

        /// <summary>Gets the variable name.</summary>
        public string Name { get; }

        /// <summary>Gets the assigned value.</summary>
        public FormulaNode Value { get; }

        /// <summary>Gets the array element assigned (1-based), or null for the whole variable.</summary>
        public FormulaNode Index { get; }
    }

    /// <summary><c>Redim [Preserve] name[size]</c>: an array variable gets <c>size</c> elements.</summary>
    public sealed class RedimNode : FormulaNode
    {
        /// <summary>Creates the node.</summary>
        public RedimNode(string name, FormulaNode size, bool preserve)
        {
            Name = name;
            Size = size;
            Preserve = preserve;
        }

        /// <summary>Gets the array variable.</summary>
        public string Name { get; }

        /// <summary>Gets the new number of elements.</summary>
        public FormulaNode Size { get; }

        /// <summary>Gets a value indicating whether the existing elements are kept.</summary>
        public bool Preserve { get; }
    }
}
