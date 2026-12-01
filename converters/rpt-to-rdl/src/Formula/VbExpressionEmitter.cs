using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Emits an SSRS (VB.NET) expression from a parsed Crystal formula. References are resolved through the active
    /// <see cref="FormulaContext"/>; value types are tracked so Crystal semantics that differ from VB (date arithmetic,
    /// string <c>+</c>, <c>ToText</c>, rounding) are translated, not copied. Any construct without an equivalent throws
    /// <see cref="FormulaNotTranslatableException"/>; this class never returns text it knows to be wrong.
    /// </summary>
    /// <remarks>
    /// SSRS compiles expressions as VB.NET with <c>Microsoft.VisualBasic</c>, <c>System.Math</c> and
    /// <c>System.Convert</c> imported, which is why <c>Abs</c>, <c>Round</c> and <c>Sqrt</c> are written unqualified.
    /// </remarks>
    public sealed class VbExpressionEmitter
    {
        // VB.NET operator precedence, higher binds tighter.
        private const int PrimaryPrecedence = 100;
        private const int PowerPrecedence = 90;
        private const int UnaryPrecedence = 80;
        private const int MultiplyPrecedence = 70;
        private const int IntegerDividePrecedence = 65;
        private const int ModPrecedence = 60;
        private const int AddPrecedence = 50;
        private const int ConcatPrecedence = 40;
        private const int ComparePrecedence = 30;
        private const int AndPrecedence = 20;
        private const int OrPrecedence = 15;
        private const int XorPrecedence = 10;

        private static readonly Dictionary<string, string> ColorConstants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["crBlack"] = "#000000", ["crMaroon"] = "#800000", ["crGreen"] = "#008000", ["crOlive"] = "#808000",
            ["crNavy"] = "#000080", ["crPurple"] = "#800080", ["crTeal"] = "#008080", ["crGray"] = "#808080",
            ["crSilver"] = "#c0c0c0", ["crRed"] = "#ff0000", ["crLime"] = "#00ff00", ["crYellow"] = "#ffff00",
            ["crBlue"] = "#0000ff", ["crFuchsia"] = "#ff00ff", ["crAqua"] = "#00ffff", ["crWhite"] = "#ffffff",
            ["crNoColor"] = "Transparent",
            // Crystal also accepts the colour names without the cr prefix.
            ["Black"] = "#000000", ["Maroon"] = "#800000", ["Green"] = "#008000", ["Olive"] = "#808000",
            ["Navy"] = "#000080", ["Purple"] = "#800080", ["Teal"] = "#008080", ["Gray"] = "#808080",
            ["Silver"] = "#c0c0c0", ["Red"] = "#ff0000", ["Lime"] = "#00ff00", ["Yellow"] = "#ffff00",
            ["Blue"] = "#0000ff", ["Fuchsia"] = "#ff00ff", ["Aqua"] = "#00ffff", ["White"] = "#ffffff",
            ["NoColor"] = "Transparent",
        };

        private static readonly Dictionary<string, string> NamedConstants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Alignment
            ["crLeftAlign"] = "Left", ["crRightAlign"] = "Right", ["crCenteredAlign"] = "Center",
            ["crJustified"] = "Justify", ["crDefaultAlign"] = "General",
            // Font style
            ["crRegular"] = "Normal", ["crBold"] = "Bold", ["crItalic"] = "Italic", ["crBoldItalic"] = "BoldItalic",
            // Border/line style
            ["crNoLine"] = "None", ["crSingleLine"] = "Solid", ["crDoubleLine"] = "Double",
            ["crDashedLine"] = "Dashed", ["crDottedLine"] = "Dotted",
        };

        private static readonly HashSet<string> EvaluationTimeDirectives = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WhilePrintingRecords", "WhileReadingRecords", "BeforeReadingRecords", "EvaluateAfter",
        };

        // Values custom code cannot compute itself; inside a code function they are passed in as arguments.
        private static readonly HashSet<string> ContextDependentFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sum", "average", "avg", "maximum", "max", "minimum", "min", "count", "distinctcount", "stddev", "popstddev",
            "populationstddev", "variance", "popvariance", "populationvariance", "previous", "previousvalue", "previousisnull",
            "next", "nextvalue", "nextisnull",
            "PageNumber", "TotalPageCount", "PageNofM", "RecordNumber", "ReportTitle", "OnFirstRecord", "OnLastRecord", "GroupNumber",
            "median", "mode", "nthlargest", "nthsmallest", "nthmostfrequent", "pthpercentile", "correlation", "covariance",
            "weightedaverage",
        };

        private readonly FormulaContext _context;
        private readonly string _dataSetName;
        private readonly bool _hasLinkedTables;
        private readonly FieldScopeMode _scope;
        private readonly CodeFunctionBuilder _code;
        private readonly HashSet<string> _expanding = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal VbExpressionEmitter(FormulaContext context, string dataSetName, bool hasLinkedTables, FieldScopeMode scope, CodeFunctionBuilder code = null)
        {
            _context = context ?? FormulaContext.Empty;
            _dataSetName = string.IsNullOrWhiteSpace(dataSetName) ? null : dataSetName;
            _hasLinkedTables = hasLinkedTables;
            _scope = scope;
            _code = code;
        }

        /// <summary>
        /// Translates <paramref name="node"/> into an SSRS expression, including the leading '='. A procedural formula
        /// (variables, assignments, loops, statement blocks) becomes a function in the report's code and a call to it.
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">The formula uses a construct with no SSRS equivalent.</exception>
        public static string Emit(FormulaNode node, FormulaContext context, string dataSetName, bool hasLinkedTables, FieldScopeMode scope) =>
            Emit(node, context, dataSetName, hasLinkedTables, scope, null);

        /// <summary>
        /// Translates <paramref name="node"/>, the text of the Crystal formula field <paramref name="formulaName"/> (or
        /// null), into an SSRS expression; the name is used for the report-code function a procedural formula becomes.
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">The formula uses a construct with no SSRS equivalent.</exception>
        public static string Emit(FormulaNode node, FormulaContext context, string dataSetName, bool hasLinkedTables, FieldScopeMode scope, string formulaName)
        {
            var emitter = new VbExpressionEmitter(context, dataSetName, hasLinkedTables, scope);
            if (IsProcedural(node))
                return "=" + emitter.CodeCall(node, formulaName);
            return "=" + emitter.Visit(node).Text;
        }

        /// <summary>Returns true for Crystal's evaluation-time directives (WhilePrintingRecords and similar).</summary>
        public static bool IsEvaluationTimeDirective(string name) => name != null && EvaluationTimeDirectives.Contains(name);

        /// <summary>
        /// True when the formula needs statements: variables, assignments, loops, or a block of more than one statement.
        /// </summary>
        public static bool IsProcedural(FormulaNode node)
        {
            switch (node)
            {
                case VariableDeclarationNode _:
                case AssignmentNode _:
                case ForNode _:
                case WhileNode _:
                case ExitNode _:
                    return true;
                case BlockNode block:
                    int statements = block.Statements.Count(s =>
                        !(s is IdentifierNode i && IsEvaluationTimeDirective(i.Name)) && !(s is CallNode c && IsEvaluationTimeDirective(c.Name)));
                    return statements > 1 || block.Statements.Any(IsProcedural);
                case IfNode ifNode:
                    return IsProcedural(ifNode.Condition) || IsProcedural(ifNode.Then) || (ifNode.Else != null && IsProcedural(ifNode.Else));
                case SelectNode select:
                    return IsProcedural(select.Selector) || (select.Default != null && IsProcedural(select.Default)) ||
                           select.Cases.Any(c => IsProcedural(c.Result));
                case BinaryNode binary:
                    return IsProcedural(binary.Left) || IsProcedural(binary.Right);
                case UnaryNode unary:
                    return IsProcedural(unary.Operand);
                case CallNode call:
                    return call.Arguments.Any(IsProcedural);
                default:
                    return false;
            }
        }

        private string CodeCall(FormulaNode formula, string name) =>
            CodeFunctionBuilder.BuildCall(formula, name, _context, this,
                builder => new VbExpressionEmitter(_context, _dataSetName, _hasLinkedTables, _scope, builder));

        /// <summary>Where the item being translated reads its fields (the code builder's call-site values follow it).</summary>
        internal FieldScopeMode Scope => _scope;

        /// <summary>Emits one sub-expression (used by the code builder for call-site arguments and code statements).</summary>
        internal string EmitArgument(FormulaNode node, out FormulaType type)
        {
            Vb vb = Visit(node);
            type = vb.Type;
            return vb.Text;
        }

        /// <summary>The condition for one case value of a select whose selector emits as <paramref name="selector"/>.</summary>
        internal string EmitCaseCondition(string selector, FormulaNode selectorNode, FormulaNode value)
        {
            bool selectTrue = selectorNode is LiteralNode literal && literal.Type == FormulaType.Boolean && literal.Text == "True";
            if (selectTrue && !(value is RangeNode))
                return Visit(value).Text;
            return Membership(new Vb(selector, FormulaType.Unknown, PrimaryPrecedence), value, OrPrecedence + 1);
        }

        private Vb Hoisted(FormulaNode node)
        {
            string parameter = _code.Parameter(node, out FormulaType type);
            return Primary(parameter, type);
        }

        // A call that reads a formula variable (Maximum(x, y) of two variables) is computed inside the code.
        private bool UsesVariable(FormulaNode node)
        {
            switch (node)
            {
                case IdentifierNode identifier:
                    return _code.TryVariable(identifier.Name, out _, out _);
                case CallNode call:
                    return call.Arguments.Any(UsesVariable);
                case UnaryNode unary:
                    return UsesVariable(unary.Operand);
                case BinaryNode binary:
                    return UsesVariable(binary.Left) || UsesVariable(binary.Right);
                case RangeNode range:
                    return (range.Low != null && UsesVariable(range.Low)) || (range.High != null && UsesVariable(range.High));
                case ArrayNode array:
                    return array.Items.Any(UsesVariable);
                case SubscriptNode subscript:
                    return UsesVariable(subscript.Target) || UsesVariable(subscript.Index);
                case IfNode ifNode:
                    return UsesVariable(ifNode.Condition) || UsesVariable(ifNode.Then) || (ifNode.Else != null && UsesVariable(ifNode.Else));
                case BlockNode block:
                    return block.Statements.Any(UsesVariable);
                default:
                    return false;
            }
        }

        /// <summary>The emitted text of a sub-expression with its type and precedence.</summary>
        private struct Vb
        {
            public Vb(string text, FormulaType type, int precedence)
            {
                Text = text;
                Type = type;
                Precedence = precedence;
            }

            public string Text { get; }

            public FormulaType Type { get; }

            public int Precedence { get; }
        }

        private static Vb Primary(string text, FormulaType type) => new Vb(text, type, PrimaryPrecedence);

        private static string Wrap(Vb vb, int minimum) => vb.Precedence < minimum ? "(" + vb.Text + ")" : vb.Text;

        private static bool IsDate(FormulaType type) => type == FormulaType.Date || type == FormulaType.DateTime;

        private Vb Visit(FormulaNode node)
        {
            switch (node)
            {
                case LiteralNode literal: return VisitLiteral(literal);
                case ReferenceNode reference: return VisitReference(reference);
                case IdentifierNode identifier: return VisitIdentifier(identifier);
                case CallNode call: return VisitCall(call);
                case UnaryNode unary: return VisitUnary(unary);
                case BinaryNode binary: return VisitBinary(binary);
                case IfNode ifNode: return VisitIf(ifNode);
                case SelectNode select: return VisitSelect(select);
                case BlockNode block: return VisitBlock(block);
                case SubscriptNode subscript:
                    Vb target = Visit(subscript.Target);
                    Vb index = Visit(subscript.Index);
                    return Primary(Wrap(target, PrimaryPrecedence) + "(" + Wrap(index, AddPrecedence + 1) + " - 1)", FormulaType.Unknown);
                case RangeNode _:
                    throw new FormulaNotTranslatableException("A range is only translatable as the right side of 'in' or as a case value");
                case ArrayNode array:
                    // A Crystal array value ([3, x, 7]) is an object array (0-based; subscripts subtract 1).
                    return Primary("New Object() {" + string.Join(", ", array.Items.Select(i => Visit(i).Text)) + "}", FormulaType.Array);
                case VariableDeclarationNode _:
                case AssignmentNode _:
                case ForNode _:
                case WhileNode _:
                case ExitNode _:
                    throw new FormulaNotTranslatableException("A statement inside an expression");
                default:
                    throw new FormulaNotTranslatableException("Unsupported formula construct " + node?.GetType().Name);
            }
        }

        private static Vb VisitLiteral(LiteralNode literal)
        {
            switch (literal.Type)
            {
                case FormulaType.Text:
                    return Primary(Quote(literal.Text), FormulaType.Text);
                case FormulaType.Boolean:
                    return Primary(literal.Text, FormulaType.Boolean);
                case FormulaType.Number:
                    string number = literal.Text.StartsWith(".", StringComparison.Ordinal) ? "0" + literal.Text : literal.Text;
                    return Primary(number, FormulaType.Number);
                case FormulaType.DateTime:
                    if (DateTime.TryParse(literal.Text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value))
                    {
                        string date = string.Format(CultureInfo.InvariantCulture, "DateSerial({0}, {1}, {2})", value.Year, value.Month, value.Day);
                        if (value.TimeOfDay == TimeSpan.Zero)
                            return Primary(date, FormulaType.Date);
                        return Primary(date + string.Format(CultureInfo.InvariantCulture, ".Add(TimeSerial({0}, {1}, {2}).TimeOfDay)", value.Hour, value.Minute, value.Second), FormulaType.DateTime);
                    }
                    throw new FormulaNotTranslatableException("Unrecognised date literal #" + literal.Text + "#");
                default:
                    throw new FormulaNotTranslatableException("Unsupported literal");
            }
        }

        private static string Quote(string text) => "\"" + (text ?? string.Empty).Replace("\"", "\"\"") + "\"";

        // ----- References -------------------------------------------------------------------------------------------

        private Vb VisitReference(ReferenceNode reference)
        {
            if (_code != null)
                return Hoisted(reference);

            switch (reference.Kind)
            {
                case ReferenceKind.Database:
                    return Primary(FieldExpression(reference.Table, reference.Name), _context.GetFieldType(reference.Table, reference.Name));

                case ReferenceKind.Formula:
                    return ExpandFormula(reference.Name);

                case ReferenceKind.Parameter:
                    ParameterInfo parameter = _context.GetParameter(reference.Name);
                    if (parameter != null && parameter.IsRange)
                        return Primary("Parameters!" + parameter.RdlName + "_From.Value", parameter.Type);
                    string parameterName = parameter?.RdlName ?? RdlNames.Parameter(reference.Name);
                    return Primary("Parameters!" + parameterName + ".Value", parameter?.Type ?? FormulaType.Unknown);

                case ReferenceKind.RunningTotal:
                    return RunningTotal(reference.Name);

                case ReferenceKind.SqlExpression:
                    string sqlField = _context.GetSqlExpressionField(reference.Name, out FormulaType sqlType);
                    if (sqlField == null)
                        throw new FormulaNotTranslatableException("SQL expression field {%" + reference.Name + "} is not defined in this report");
                    return Primary(ScopedField(sqlField, null), sqlType);

                default:
                    throw new FormulaNotTranslatableException("Unknown reference {" + reference.Raw + "}");
            }
        }

        /// <summary>
        /// The RDL reference for a database field, scoped by where the owning item sits (see <see cref="FieldScopeMode"/>).
        /// </summary>
        private string FieldExpression(string table, string field) => ScopedField(_context.GetRdlFieldName(table, field), table);

        private string ScopedField(string rdlField, string table)
        {
            string value = "Fields!" + rdlField + ".Value";

            // A table the report's dataset cannot join is read from its own dataset: its last row after the data (report
            // and page footer), else its first row. In a row that is the joined value when the table has one row.
            string own = _context.GetTableDataSet(table);
            if (own != null)
            {
                if (_scope != FieldScopeMode.FirstRecord && _scope != FieldScopeMode.LastRecord)
                    _context.ApproximationNotes.Add(table + " is read from its own dataset " + own + " (the data source cannot join it): each row shows its first row");
                return (_scope == FieldScopeMode.LastRecord ? "Last(" : "First(") + value + ", " + Quote(own) + ")";
            }

            switch (_scope)
            {
                case FieldScopeMode.Row:
                    return value;
                case FieldScopeMode.GroupLast:
                    return "Last(" + value + ")";
                case FieldScopeMode.FirstRecord:
                case FieldScopeMode.LastRecord:
                    string aggregate = _scope == FieldScopeMode.FirstRecord ? "First" : "Last";
                    string dataSet = _hasLinkedTables || table == null || string.Equals(table, _dataSetName, StringComparison.OrdinalIgnoreCase)
                        ? (_dataSetName ?? table)
                        : table;
                    return dataSet == null ? value : aggregate + "(" + value + ", " + Quote(dataSet) + ")";
            }

            // Historical rules (no location known): a bare field or the current dataset's field is unscoped; another
            // table's field is the first value of that table's dataset (the consolidated dataset when tables are linked).
            if (string.IsNullOrWhiteSpace(table))
                return value;
            if (_dataSetName != null && string.Equals(table, _dataSetName, StringComparison.OrdinalIgnoreCase))
                return value;
            string scope = _hasLinkedTables && _dataSetName != null ? _dataSetName : table;
            return "First(" + value + ", " + Quote(scope) + ")";
        }

        private Vb ExpandFormula(string name)
        {
            // A formula with a given expression (an AI-assisted fix the conversion checks) is that expression.
            if (_context.FormulaOverrides.TryGetValue(name, out string given))
                return Primary("(" + given + ")", _context.GetFormulaType(name));
            string text = _context.GetFormulaText(name);
            if (text == null)
                throw new FormulaNotTranslatableException("Formula {@" + name + "} is not defined in this report");
            // A per-row formula is a calculated field of the dataset: read it rather than repeating its text.
            string calculated = _context.GetCalculatedField(name);
            if (calculated != null)
                return Primary(ScopedField(calculated, null), _context.GetFormulaType(name));

            if (!_expanding.Add(name))
                throw new FormulaNotTranslatableException("Formula {@" + name + "} refers to itself");
            try
            {
                // A Basic-syntax formula is a VB program: it becomes a function of the report code.
                if (_context.IsBasicSyntax(name))
                    return Primary(BasicSyntaxTranslator.BuildCall(text, name, _context, node => EmitArgument(node, out _)), _context.GetFormulaType(name));

                FormulaNode tree = CrystalFormulaParser.Parse(text);
                if (IsProcedural(tree))
                    return Primary(CodeCall(tree, name), _context.GetFormulaType(name));

                Vb expanded = Visit(tree);
                FormulaType declared = _context.GetFormulaType(name);
                FormulaType type = declared != FormulaType.Unknown ? declared : expanded.Type;
                // Wrap so the inlined formula keeps its own precedence wherever it is used.
                return Primary(expanded.Precedence == PrimaryPrecedence ? expanded.Text : "(" + expanded.Text + ")", type);
            }
            finally
            {
                _expanding.Remove(name);
            }
        }

        private Vb RunningTotal(string name)
        {
            RunningTotalInfo info = _context.GetRunningTotal(name);
            if (info == null)
                throw new FormulaNotTranslatableException("Running total {#" + name + "} is not defined in this report");

            string function = AggregateFunction(info.Operation);
            if (function == null)
                throw new FormulaNotTranslatableException("Running total {#" + name + "} uses " + info.Operation);

            // The summarized value and the evaluation condition are read per row, inside RunningValue.
            VbExpressionEmitter rows = RowScoped();
            Vb field = info.SummarizedFormulaName != null
                ? rows.Visit(CrystalFormulaParser.Parse(info.SummarizedFormulaName))
                : throw new FormulaNotTranslatableException("Running total {#" + name + "} has no summarized field");

            string value = field.Text;
            if (info.EvaluationType == RunningTotalCondition.OnFormula && !string.IsNullOrWhiteSpace(info.Evaluation))
            {
                Vb condition = rows.Visit(CrystalFormulaParser.Parse(info.Evaluation));
                value = "IIf(" + condition.Text + ", " + field.Text + ", Nothing)";
            }
            else if (info.EvaluationType == RunningTotalCondition.OnChangeOfField ||
                     info.EvaluationType == RunningTotalCondition.OnChangeOfGroup)
            {
                throw new FormulaNotTranslatableException("Running total {#" + name + "} evaluates on change of field/group");
            }

            string scope;
            switch (info.ResetType)
            {
                case RunningTotalCondition.NoCondition:
                    scope = "Nothing";
                    break;
                case RunningTotalCondition.OnChangeOfGroup:
                case RunningTotalCondition.OnChangeOfField:
                    if (info.ResetGroupName == null)
                        throw new FormulaNotTranslatableException("Running total {#" + name + "} resets on a field that is not a group");
                    if (_scope == FieldScopeMode.FirstRecord || _scope == FieldScopeMode.LastRecord)
                    {
                        // Outside the group's rows (report header/footer, page bands) a group cannot be the scope.
                        _context.ApproximationNotes.Add("running total shown outside the group it resets on: it counts all records");
                        scope = "Nothing";
                    }
                    else
                    {
                        scope = Quote(info.ResetGroupName);
                    }
                    break;
                default:
                    throw new FormulaNotTranslatableException("Running total {#" + name + "} resets on a formula");
            }

            return Primary("RunningValue(" + value + ", " + function + ", " + scope + ")", FormulaType.Number);
        }

        private static string AggregateFunction(SummaryOperation operation)
        {
            switch (operation)
            {
                case SummaryOperation.Sum: return "Sum";
                case SummaryOperation.Average: return "Avg";
                case SummaryOperation.Maximum: return "Max";
                case SummaryOperation.Minimum: return "Min";
                case SummaryOperation.Count: return "Count";
                case SummaryOperation.DistinctCount: return "CountDistinct";
                case SummaryOperation.SampleStandardDeviation: return "StDev";
                case SummaryOperation.PopStandardDeviation: return "StDevP";
                case SummaryOperation.SampleVariance: return "Var";
                case SummaryOperation.PopVariance: return "VarP";
                default: return null;
            }
        }

        // ----- Identifiers ------------------------------------------------------------------------------------------

        private Vb VisitIdentifier(IdentifierNode identifier)
        {
            string name = identifier.Name;
            if (_code != null)
            {
                if (_code.TryVariable(name, out string variable, out FormulaType variableType))
                    return Primary(variable, variableType);
                if (ContextDependentFunctions.Contains(name))
                    return Hoisted(identifier);
            }
            if (string.Equals(name, "CurrentFieldValue", StringComparison.OrdinalIgnoreCase) && _context.CurrentFieldValue != null)
                return Primary("(" + _context.CurrentFieldValue + ")", FormulaType.Unknown);
            if (string.Equals(name, "DefaultAttribute", StringComparison.OrdinalIgnoreCase))
            {
                if (_context.DefaultAttribute == null)
                    throw new FormulaNotTranslatableException("DefaultAttribute outside a condition formula");
                return Primary(_context.DefaultAttribute, FormulaType.Unknown);
            }
            if (ColorConstants.TryGetValue(name, out string color))
                return Primary(Quote(color), FormulaType.Text);
            if (NamedConstants.TryGetValue(name, out string constant))
                return Primary(Quote(constant), FormulaType.Text);

            // Zero-argument functions may be written without parentheses.
            if (ZeroArgumentFunctions.TryGetValue(name, out Vb zero))
                return zero.Text == "PI" ? Primary(MathName("PI"), FormulaType.Number) : zero;
            if (TryContextFunction(name, out Vb contextValue))
                return contextValue;

            throw new FormulaNotTranslatableException("Unknown name '" + name + "' (a formula variable or unsupported function)");
        }

        /// <summary>
        /// Zero-argument functions whose value depends on the report: GroupNumber counts the innermost groups so far
        /// (as the GroupNumber special field does), DrillDownGroupLevel is 0 in the printed (not drilled-into) view.
        /// </summary>
        /// <summary>
        /// Functions of a Crystal array (an array variable, an array value or Split): UBound is the number of elements
        /// (Crystal arrays count from 1), Count/Sum/Average/Maximum/Minimum work on the elements; and ToWords. The
        /// array functions and ToWords are helpers in the report code.
        /// </summary>
        private bool TryArrayFunction(string name, IReadOnlyList<FormulaNode> args, out Vb value)
        {
            value = default;
            string lower = name.ToLowerInvariant();
            string helper = _code != null ? string.Empty : "Code.";
            if (lower == "makearray")
            {
                value = Primary("New Object() {" + string.Join(", ", args.Select(a => Visit(a).Text)) + "}", FormulaType.Array);
                return true;
            }
            if (lower == "towords" && args.Count >= 1)
            {
                _context.RegisterHelpers("crArrays", ArrayHelperSource);
                value = Primary(helper + "crToWords(" + Visit(args[0]).Text + ", " + (args.Count > 1 ? Visit(args[1]).Text : "2") + ")", FormulaType.Text);
                return true;
            }
            if (lower == "ubound" && args.Count == 1 && args[0] is ReferenceNode parameter && parameter.Kind == ReferenceKind.Parameter)
            {
                ParameterInfo info = _context.GetParameter(parameter.Name);
                if (info != null && info.IsMultiValue)
                {
                    value = Primary("Parameters!" + info.RdlName + ".Count", FormulaType.Number);
                    return true;
                }
            }
            if (args.Count != 1 || !IsArray(args[0]))
                return false;
            string array = Visit(args[0]).Text;
            string function;
            switch (lower)
            {
                case "ubound": value = Primary("(UBound(" + array + ") + 1)", FormulaType.Number); return true;
                case "count": function = "crArrayCount"; break;
                case "sum": function = "crArraySum"; break;
                case "average":
                case "avg": function = "crArrayAverage"; break;
                case "maximum":
                case "max": function = "crArrayMax"; break;
                case "minimum":
                case "min": function = "crArrayMin"; break;
                default: return false;
            }
            _context.RegisterHelpers("crArrays", ArrayHelperSource);
            value = Primary(helper + function + "(" + array + ")", function == "crArrayMax" || function == "crArrayMin" ? FormulaType.Unknown : FormulaType.Number);
            return true;
        }

        private static readonly string[] WeekDays = { "crUseSystem", "crSunday", "crMonday", "crTuesday", "crWednesday", "crThursday", "crFriday", "crSaturday" };

        private bool IsArray(FormulaNode node)
        {
            switch (node)
            {
                case ArrayNode _:
                    return true;
                case CallNode call:
                    return string.Equals(call.Name, "split", StringComparison.OrdinalIgnoreCase);
                case IdentifierNode identifier:
                    return _code != null && _code.TryVariable(identifier.Name, out _, out FormulaType type) && type == FormulaType.Array;
                default:
                    return false;
            }
        }

        private const string ArrayHelperSource = @"
    Public Function crArrayCount(ByVal a As Object) As Integer
        If a Is Nothing Then Return 0
        Return CType(a, System.Array).Length
    End Function

    Private Function crArrayNumbers(ByVal a As Object) As System.Collections.Generic.List(Of Double)
        Dim result As New System.Collections.Generic.List(Of Double)
        If a Is Nothing Then Return result
        For Each v As Object In CType(a, System.Array)
            If Not (v Is Nothing OrElse IsDBNull(v)) AndAlso IsNumeric(v) Then result.Add(CDbl(v))
        Next
        Return result
    End Function

    Public Function crArraySum(ByVal a As Object) As Double
        Dim total As Double = 0
        For Each n As Double In crArrayNumbers(a)
            total += n
        Next
        Return total
    End Function

    Public Function crArrayAverage(ByVal a As Object) As Object
        Dim numbers As System.Collections.Generic.List(Of Double) = crArrayNumbers(a)
        If numbers.Count = 0 Then Return Nothing
        Return crArraySum(a) / numbers.Count
    End Function

    ' The largest (most > 0) or smallest (most < 0) element; numbers compare as numbers, anything else as it is.
    Private Function crArrayExtreme(ByVal a As Object, ByVal most As Integer) As Object
        Dim best As Object = Nothing
        If a Is Nothing Then Return Nothing
        For Each v As Object In CType(a, System.Array)
            If v Is Nothing OrElse IsDBNull(v) Then Continue For
            If best Is Nothing Then
                best = v
            ElseIf IsNumeric(v) AndAlso IsNumeric(best) AndAlso Not TypeOf v Is String Then
                If Math.Sign(CDbl(v).CompareTo(CDbl(best))) = most Then best = v
            ElseIf Math.Sign(System.Collections.Comparer.Default.Compare(v, best)) = most Then
                best = v
            End If
        Next
        Return best
    End Function

    Public Function crArrayMax(ByVal a As Object) As Object
        Return crArrayExtreme(a, 1)
    End Function

    Public Function crArrayMin(ByVal a As Object) As Object
        Return crArrayExtreme(a, -1)
    End Function

    Public Function crInArray(ByVal a As Object, ByVal x As Object) As Boolean
        If a Is Nothing Then Return False
        For Each v As Object In CType(a, System.Array)
            If Object.Equals(v, x) Then Return True
            If v IsNot Nothing AndAlso x IsNot Nothing AndAlso Not TypeOf v Is String AndAlso Not TypeOf x Is String AndAlso IsNumeric(v) AndAlso IsNumeric(x) AndAlso CDbl(v) = CDbl(x) Then Return True
        Next
        Return False
    End Function

    ' Crystal's ToWords: ""two hundred ninety-seven and 28 / 100"".
    Public Function crToWords(ByVal value As Object, ByVal places As Object) As String
        If value Is Nothing OrElse IsDBNull(value) Then Return """"
        Dim digits As Integer = If(places Is Nothing OrElse IsDBNull(places), 2, CInt(places))
        Dim n As Decimal = CDec(value)
        Dim negative As Boolean = n < 0
        n = Math.Abs(n)
        Dim scale As Decimal = CDec(10 ^ Math.Max(0, digits))
        Dim whole As Decimal = If(digits > 0, Decimal.Truncate(n), Math.Round(n, 0, MidpointRounding.AwayFromZero))
        Dim fraction As Decimal = Math.Round((n - whole) * scale, 0, MidpointRounding.AwayFromZero)
        If digits > 0 AndAlso fraction >= scale Then
            whole += 1
            fraction -= scale
        End If
        Dim text As String = crWords(whole)
        If negative Then text = ""minus "" & text
        If digits > 0 Then text &= "" and "" & fraction.ToString(""0"").PadLeft(digits, ""0""c) & "" / "" & scale.ToString(""0"")
        Return text
    End Function

    Private Function crWords(ByVal n As Decimal) As String
        If n = 0 Then Return ""zero""
        Dim ones() As String = {"""", ""one"", ""two"", ""three"", ""four"", ""five"", ""six"", ""seven"", ""eight"", ""nine"", ""ten"", ""eleven"", ""twelve"", ""thirteen"", ""fourteen"", ""fifteen"", ""sixteen"", ""seventeen"", ""eighteen"", ""nineteen""}
        Dim tens() As String = {"""", """", ""twenty"", ""thirty"", ""forty"", ""fifty"", ""sixty"", ""seventy"", ""eighty"", ""ninety""}
        Dim scales() As String = {"""", "" thousand"", "" million"", "" billion"", "" trillion"", "" quadrillion""}
        Dim parts As New System.Collections.Generic.List(Of String)
        Dim level As Integer = 0
        Do While n > 0 AndAlso level < scales.Length
            Dim chunk As Integer = CInt(n Mod 1000)
            If chunk > 0 Then
                Dim words As String = """"
                If chunk >= 100 Then
                    words = ones(chunk \ 100) & "" hundred""
                    chunk = chunk Mod 100
                    If chunk > 0 Then words &= "" ""
                End If
                If chunk >= 20 Then
                    words &= tens(chunk \ 10) & If(chunk Mod 10 > 0, ""-"" & ones(chunk Mod 10), """")
                ElseIf chunk > 0 Then
                    words &= ones(chunk)
                End If
                parts.Insert(0, words & scales(level))
            End If
            n = Decimal.Truncate(n / 1000)
            level += 1
        Loop
        Return String.Join("" "", parts)
    End Function
";

        private bool TryContextFunction(string name, out Vb value)
        {
            if (string.Equals(name, "GroupNumber", StringComparison.OrdinalIgnoreCase))
            {
                value = _context.InnermostGroupValue != null
                    ? Primary("RunningValue(" + _context.InnermostGroupValue + ", CountDistinct, Nothing)", FormulaType.Number)
                    : Primary("RowNumber(Nothing)", FormulaType.Number);
                return true;
            }
            if (string.Equals(name, "DrillDownGroupLevel", StringComparison.OrdinalIgnoreCase))
            {
                value = Primary("0", FormulaType.Number);
                return true;
            }
            // The first-day-of-week constants of DayOfWeek and DateDiff, as VB's FirstDayOfWeek values.
            int day = Array.FindIndex(WeekDays, d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));
            if (day >= 0)
            {
                value = Primary(day.ToString(CultureInfo.InvariantCulture), FormulaType.Number);
                return true;
            }
            value = default;
            return false;
        }

        private static readonly Dictionary<string, Vb> ZeroArgumentFunctions = new Dictionary<string, Vb>(StringComparer.OrdinalIgnoreCase)
        {
            ["Rnd"] = Primary("Rnd()", FormulaType.Number),
            ["Random"] = Primary("Rnd()", FormulaType.Number),
            ["CurrentDate"] = Primary("Today()", FormulaType.Date),
            ["Today"] = Primary("Today()", FormulaType.Date),
            ["CurrentDateTime"] = Primary("Now()", FormulaType.DateTime),
            ["Now"] = Primary("Now()", FormulaType.DateTime),
            ["CurrentTime"] = Primary("TimeValue(Now())", FormulaType.Time),
            ["DataDate"] = Primary("Today()", FormulaType.Date),
            ["PrintDate"] = Primary("Today()", FormulaType.Date),
            ["DataTime"] = Primary("TimeValue(Now())", FormulaType.Time),
            ["PrintTime"] = Primary("TimeValue(Now())", FormulaType.Time),
            ["PageNumber"] = Primary("Globals!PageNumber", FormulaType.Number),
            ["TotalPageCount"] = Primary("Globals!TotalPages", FormulaType.Number),
            ["PageNofM"] = new Vb("\"Page \" & Globals!PageNumber & \" of \" & Globals!TotalPages", FormulaType.Text, ConcatPrecedence),
            ["RecordNumber"] = Primary("RowNumber(Nothing)", FormulaType.Number),
            ["ReportTitle"] = Primary("Globals!ReportName", FormulaType.Text),
            ["OnFirstRecord"] = new Vb("RowNumber(Nothing) = 1", FormulaType.Boolean, ComparePrecedence),
            ["OnLastRecord"] = new Vb("RowNumber(Nothing) = CountRows()", FormulaType.Boolean, ComparePrecedence),
            ["Pi"] = Primary("PI", FormulaType.Number),
            ["crPi"] = Primary("PI", FormulaType.Number),
        };

        // ----- Calls ------------------------------------------------------------------------------------------------

        private Vb VisitCall(CallNode call)
        {
            string name = call.Name;
            IReadOnlyList<FormulaNode> args = call.Arguments;

            // A custom function of the report: a function of the report code, called by its name.
            if (_context.IsCustomFunction(name))
                return Primary((_code != null ? string.Empty : "Code.") + name + "(" + string.Join(", ", args.Select(a => Visit(a).Text)) + ")", FormulaType.Unknown);

            if (TryArrayFunction(name, args, out Vb arrayValue))
                return arrayValue;

            if (_code != null && ContextDependentFunctions.Contains(name) && !UsesVariable(call))
                return Hoisted(call);

            if (args.Count == 0 && ZeroArgumentFunctions.TryGetValue(name, out Vb zero))
                return zero;
            if (args.Count == 0 && TryContextFunction(name, out Vb contextValue))
                return contextValue;

            // Minimum({?Range}) / Maximum({?Range}) are the range's bounds.
            if (args.Count == 1 && args[0] is ReferenceNode bound && bound.Kind == ReferenceKind.Parameter &&
                (string.Equals(name, "minimum", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "maximum", StringComparison.OrdinalIgnoreCase)))
            {
                ParameterInfo range = _context.GetParameter(bound.Name);
                if (range != null && range.IsRange)
                    return Primary("Parameters!" + range.RdlName + (string.Equals(name, "minimum", StringComparison.OrdinalIgnoreCase) ? "_From" : "_To") + ".Value", range.Type);
            }

            switch (name.ToLowerInvariant())
            {
                case "groupname":
                    return GroupNameValue(args);

                // String functions
                case "length":
                case "len": return Call("Len", args, FormulaType.Number);
                case "uppercase":
                case "ucase": return Call("UCase", args, FormulaType.Text);
                case "lowercase":
                case "lcase": return Call("LCase", args, FormulaType.Text);
                case "trim": return Call("Trim", args, FormulaType.Text);
                case "trimleft":
                case "ltrim": return Call("LTrim", args, FormulaType.Text);
                case "trimright":
                case "rtrim": return Call("RTrim", args, FormulaType.Text);
                case "left": return Call("Left", args, FormulaType.Text);
                case "right": return Call("Right", args, FormulaType.Text);
                case "mid":
                case "substr": return Call("Mid", args, FormulaType.Text);
                case "instr": return Call("InStr", args, FormulaType.Number);
                case "instrrev": return Call("InStrRev", args, FormulaType.Number);
                case "replace": return Call("Replace", args, FormulaType.Text);
                case "strreverse": return Call("StrReverse", args, FormulaType.Text);
                case "space": return Call("Space", args, FormulaType.Text);
                case "chr":
                case "chrw":
                    // Crystal breaks the line at a carriage return; Bold Reports shows a lone Chr(13) as nothing, so it
                    // becomes a line break (and a Chr(10) right after it is dropped, see VisitBinary).
                    if (IsCharacter(args, 13))
                        return Primary("vbCrLf", FormulaType.Text);
                    return Call(name.Equals("chr", StringComparison.OrdinalIgnoreCase) ? "Chr" : "ChrW", args, FormulaType.Text);
                case "asc": return Call("Asc", args, FormulaType.Number);
                case "ascw": return Call("AscW", args, FormulaType.Number);
                case "propercase":
                    // Not StrConv: Bold Reports ignores VbStrConv.ProperCase and adds a trailing space with 3. Crystal
                    // capitalises each word and lowercases the rest, so the text is lowercased first.
                    return Primary("System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(LCase(" + Arg(args, 0) + "))", FormulaType.Text);
                case "replicatestring":
                    return Primary("Replace(Space(" + Arg(args, 1) + "), \" \", " + Arg(args, 0) + ")", FormulaType.Text);
                case "strcmp":
                    return Call("StrComp", args.Take(2).ToList(), FormulaType.Number);
                case "split": return Call("Split", args, FormulaType.Array);
                case "join": return Call("Join", args, FormulaType.Text);
                case "val": return Call("Val", args, FormulaType.Number);
                case "totext":
                case "cstr": return ToText(args);
                case "tonumber":
                case "cdbl": return Call("CDbl", args, FormulaType.Number);
                case "ccur":
                case "cdec": return Call("CDec", args, FormulaType.Number);
                case "toboolean":
                case "cbool": return Call("CBool", args, FormulaType.Boolean);
                case "numerictext":
                case "isnumeric": return Call("IsNumeric", args, FormulaType.Boolean);

                // Date and time
                case "year": return Call("Year", args, FormulaType.Number);
                case "month": return Call("Month", args, FormulaType.Number);
                case "day": return Call("Day", args, FormulaType.Number);
                case "hour": return Call("Hour", args, FormulaType.Number);
                case "minute": return Call("Minute", args, FormulaType.Number);
                case "second": return Call("Second", args, FormulaType.Number);
                case "dayofweek": return Call("Weekday", args, FormulaType.Number);
                case "weekdayname": return Call("WeekdayName", args, FormulaType.Text);
                case "monthname": return Call("MonthName", args, FormulaType.Text);
                case "dateadd": return Call("DateAdd", args, FormulaType.DateTime);
                case "datediff": return Call("DateDiff", args, FormulaType.Number);
                case "datepart": return Call("DatePart", args, FormulaType.Number);
                case "dateserial": return Call("DateSerial", args, FormulaType.Date);
                case "timeserial": return Call("TimeSerial", args, FormulaType.Time);
                case "timevalue": return Call("TimeValue", args, FormulaType.Time);
                case "date":
                    if (args.Count == 3) return Call("DateSerial", args, FormulaType.Date);
                    return Call("DateValue", args, FormulaType.Date);
                case "cdate":
                case "todate":
                case "todatetime":
                case "datevalue":
                case "datetimevalue":
                    return Call("CDate", args.Take(1).ToList(), FormulaType.DateTime);
                case "datetime":
                case "cdatetime":
                    return DateTimeFunction(args);
                case "time":
                case "ctime":
                    if (args.Count == 3) return Call("TimeSerial", args, FormulaType.Time);
                    return Call("TimeValue", args, FormulaType.Time);
                case "isdate":
                case "isdatetime":
                case "istime": return Call("IsDate", args, FormulaType.Boolean);

                // Math
                case "abs": return Call(MathName("Abs"), args, FormulaType.Number);
                case "round":
                    // Math.Round takes 0..15 digits; Crystal's negative digits round to tens, hundreds...
                    if (args.Count > 1 && !(args[1] is LiteralNode digitsLiteral && !digitsLiteral.Text.StartsWith("-", StringComparison.Ordinal)))
                    {
                        string digits = Arg(args, 1);
                        return Primary(MathName("Round") + "(CDbl(" + Arg(args, 0) + ") * 10 ^ (" + digits + "), 0, MidpointRounding.AwayFromZero) / 10 ^ (" + digits + ")", FormulaType.Number);
                    }
                    return Primary(MathName("Round") + "(" + Arg(args, 0) + ", " + (args.Count > 1 ? Arg(args, 1) : "0") + ", MidpointRounding.AwayFromZero)", FormulaType.Number);
                case "truncate":
                    if (args.Count > 1)
                        return Primary("Fix(" + Arg(args, 0) + " * 10 ^ " + Arg(args, 1) + ") / 10 ^ " + Arg(args, 1), FormulaType.Number);
                    return Call("Fix", args, FormulaType.Number);
                case "int": return Call("Int", args, FormulaType.Number);
                case "fix": return Call("Fix", args, FormulaType.Number);
                case "sqr":
                case "sqrt": return Call(MathName("Sqrt"), args, FormulaType.Number);
                case "exp": return Call(MathName("Exp"), args, FormulaType.Number);
                case "log": return Call(MathName("Log"), args, FormulaType.Number);
                case "sin": return Call(MathName("Sin"), args, FormulaType.Number);
                case "cos": return Call(MathName("Cos"), args, FormulaType.Number);
                case "tan": return Call(MathName("Tan"), args, FormulaType.Number);
                case "atn": return Call(MathName("Atan"), args, FormulaType.Number);
                case "sgn":
                case "sign": return Call(MathName("Sign"), args, FormulaType.Number);
                case "remainder":
                    return new Vb(Wrap(Visit(args[0]), ModPrecedence) + " Mod " + Wrap(Visit(args[1]), ModPrecedence + 1), FormulaType.Number, ModPrecedence);
                case "ceiling":
                    return args.Count > 1
                        ? Primary(MathName("Ceiling") + "(" + Arg(args, 0) + " / " + Arg(args, 1) + ") * " + Arg(args, 1), FormulaType.Number)
                        : Call(MathName("Ceiling"), args, FormulaType.Number);
                case "floor":
                    return args.Count > 1
                        ? Primary(MathName("Floor") + "(" + Arg(args, 0) + " / " + Arg(args, 1) + ") * " + Arg(args, 1), FormulaType.Number)
                        : Call(MathName("Floor"), args, FormulaType.Number);

                // Summaries. Maximum/Minimum of two plain values (not field + group) is the larger/smaller value.
                case "rnd":
                case "random": return Call("Rnd", args, FormulaType.Number);
                case "percentofsum":
                case "percentofcount":
                {
                    // The group's total as a percentage of the grand total, or of the total of a second (outer) group.
                    if (args.Count < 2)
                        throw new FormulaNotTranslatableException(name + " needs a group");
                    string function = name.Equals("percentofsum", StringComparison.OrdinalIgnoreCase) ? "Sum" : "Count";
                    Vb numerator = Aggregate(function, new[] { args[0], args[1] });
                    Vb denominator = Aggregate(function, args.Count >= 3 ? new[] { args[0], args[2] } : new[] { args[0] });
                    return Primary("IIf(" + denominator.Text + " = 0, 0, " + numerator.Text + " / " + denominator.Text + " * 100)", FormulaType.Number);
                }
                case "sum": return Aggregate("Sum", args);
                case "average":
                case "avg": return Aggregate("Avg", args);
                case "maximum":
                case "max":
                    return IsTwoValueForm(args) ? Larger(args, ">=") : Aggregate("Max", args);
                case "minimum":
                case "min":
                    return IsTwoValueForm(args) ? Larger(args, "<=") : Aggregate("Min", args);
                case "count": return Aggregate("Count", args);
                case "distinctcount": return Aggregate("CountDistinct", args);
                case "stddev": return Aggregate("StDev", args);
                case "popstddev":
                case "populationstddev": return Aggregate("StDevP", args);
                case "variance": return Aggregate("Var", args);
                case "popvariance":
                case "populationvariance": return Aggregate("VarP", args);
                case "median":
                case "mode":
                case "nthlargest":
                case "nthsmallest":
                case "nthmostfrequent":
                case "pthpercentile":
                case "correlation":
                case "covariance":
                case "weightedaverage":
                    return StatisticSummary(name.ToLowerInvariant(), args);

                // Logic and null handling
                case "iif":
                    return Primary("If(" + string.Join(", ", args.Select(a => Visit(a).Text)) + ")", args.Count > 1 ? Visit(args[1]).Type : FormulaType.Unknown);
                case "isnull": return Call("IsNothing", args, FormulaType.Boolean);
                case "hasvalue":
                    return Primary("(Not IsNothing(" + Arg(args, 0) + "))", FormulaType.Boolean);
                case "choose": return Call("Choose", args, FormulaType.Unknown);
                case "switch": return Call("Switch", args, FormulaType.Unknown);
                case "isstring":
                    return new Vb("TypeOf " + Wrap(Visit(args[0]), PrimaryPrecedence) + " Is String", FormulaType.Boolean, ComparePrecedence);
                case "isboolean":
                    return new Vb("TypeOf " + Wrap(Visit(args[0]), PrimaryPrecedence) + " Is Boolean", FormulaType.Boolean, ComparePrecedence);
                case "isarray": return Call("IsArray", args, FormulaType.Boolean);

                // Helpers common in hand-written formulas (not Crystal built-ins): translated to their VB meaning.
                case "substring": return Call("Mid", args, FormulaType.Text);
                case "concatenate":
                    return new Vb(string.Join(" & ", args.Select(a => Wrap(Visit(a), ConcatPrecedence + 1))), FormulaType.Text, ConcatPrecedence);
                case "padleft":
                    return Primary("CStr(" + Arg(args, 0) + ").PadLeft(" + Arg(args, 1) + (args.Count > 2 ? ", CChar(" + Arg(args, 2) + ")" : string.Empty) + ")", FormulaType.Text);
                case "padright":
                    return Primary("CStr(" + Arg(args, 0) + ").PadRight(" + Arg(args, 1) + (args.Count > 2 ? ", CChar(" + Arg(args, 2) + ")" : string.Empty) + ")", FormulaType.Text);
                case "quarter":
                    return Primary("DatePart(\"q\", " + Arg(args, 0) + ")", FormulaType.Number);

                // Print state
                case "previous":
                case "previousvalue": return Call("Previous", args, args.Count > 0 ? Visit(args[0]).Type : FormulaType.Unknown);
                case "previousisnull":
                    return Primary("IsNothing(Previous(" + Arg(args, 0) + "))", FormulaType.Boolean);
                case "next":
                case "nextvalue":
                {
                    Vb? next = NextValue(args);
                    if (next == null)
                        throw new FormulaNotTranslatableException("Next() needs the record order in the query (a SQL Server table query whose groups and sorts are database fields)");
                    return next.Value;
                }
                case "nextisnull":
                {
                    Vb? next = NextValue(args);
                    if (next != null)
                        return Primary("IsNothing(" + next.Value.Text + ")", FormulaType.Boolean);
                    // RDL cannot read the next record: true on the last record, which is exact when the field has a value.
                    _context.ApproximationNotes.Add("NextIsNull is true on the last record (RDL cannot read the next record)");
                    return new Vb("RowNumber(Nothing) = CountRows()", FormulaType.Boolean, ComparePrecedence);
                }

                // Scala (iScala) user function library: date and date-time in the system's short form.
                case "scaformatdate":
                    _context.ApproximationNotes.Add("Scala UFL ScaFormatDate: the date in short date form (the UFL's company date format is not available)");
                    return Primary("FormatDateTime(" + Arg(args, args.Count - 1) + ", DateFormat.ShortDate)", FormulaType.Text);
                case "scaformatdatetime":
                    _context.ApproximationNotes.Add("Scala UFL ScaFormatDateTime: the date and time in general form (the UFL's company format is not available)");
                    return Primary("FormatDateTime(" + Arg(args, args.Count - 1) + ", DateFormat.GeneralDate)", FormulaType.Text);

                // Colours
                case "color":
                case "rgb":
                    return ColorFunction(args);
            }

            if (EvaluationTimeDirectives.Contains(name))
                throw new FormulaNotTranslatableException(name + " has no value on its own");

            throw new FormulaNotTranslatableException("Function " + name + "() has no SSRS equivalent in this converter");
        }

        private string Arg(IReadOnlyList<FormulaNode> args, int index)
        {
            if (index >= args.Count)
                throw new FormulaNotTranslatableException("Missing argument " + (index + 1).ToString(CultureInfo.InvariantCulture));
            return Visit(args[index]).Text;
        }

        // SSRS imports System.Math for expressions; report code may not have it, so code qualifies Math members.
        private string MathName(string member) => _code != null ? "Math." + member : member;

        /// <summary>
        /// Maximum(a, b) / Minimum(a, b) of two values. In report code Math.Max/Min; in expressions IIf, because Bold
        /// Reports reads Max( and Min( as the aggregates.
        /// </summary>
        private Vb Larger(IReadOnlyList<FormulaNode> args, string comparison)
        {
            string a = "CDbl(" + Arg(args, 0) + ")", b = "CDbl(" + Arg(args, 1) + ")";
            if (_code != null)
                return Primary((comparison == ">=" ? "Math.Max(" : "Math.Min(") + a + ", " + b + ")", FormulaType.Number);
            return Primary("IIf(" + a + " " + comparison + " " + b + ", " + a + ", " + b + ")", FormulaType.Number);
        }

        private Vb Call(string function, IReadOnlyList<FormulaNode> args, FormulaType type) =>
            Primary(function + "(" + string.Join(", ", args.Select(a => Visit(a).Text)) + ")", type);

        /// <summary>
        /// True for <c>Maximum(a, b)</c> / <c>Minimum(a, b)</c> where b is a value, not the group field of a summary.
        /// </summary>
        private bool IsTwoValueForm(IReadOnlyList<FormulaNode> args) =>
            args.Count == 2 && !(args[1] is ReferenceNode group && _context.GetGroupName("{" + group.Raw + "}") != null) &&
            !(args[1] is ReferenceNode reference && reference.Kind == ReferenceKind.Database);

        private Vb Aggregate(string function, IReadOnlyList<FormulaNode> args)
        {
            if (args.Count == 0)
                throw new FormulaNotTranslatableException(function + " without a field");

            // The summarized value is evaluated per row inside the aggregate.
            string value = RowScoped().Visit(args[0]).Text;
            const FormulaType type = FormulaType.Number;

            // Sum({field}) is the grand total in Crystal wherever it is placed: the whole dataset.
            if (args.Count == 1)
                return Primary(function + "(" + value + (_dataSetName != null ? ", " + Quote(_dataSetName) : string.Empty) + ")", type);

            // Sum({field}, {group condition field}[, "date interval"]) is scoped to that group.
            string groupName = GroupFor(args, 1);
            if (groupName == null)
                throw new FormulaNotTranslatableException(function + " over a field that is not a report group");
            return Primary(function + "(" + value + ", " + Quote(groupName) + ")", type);
        }

        /// <summary>
        /// Crystal summaries RDL has no aggregate for (median, mode, Nth largest/smallest/most frequent, percentile,
        /// correlation, covariance, weighted average): the values of the summarized field(s) in the summary's group are
        /// collected with LookupSet, keyed by the values of the groups down to that group (or every row for a grand
        /// total), and a function of the report code computes the statistic.
        /// </summary>
        private Vb StatisticSummary(string name, IReadOnlyList<FormulaNode> args)
        {
            if (_dataSetName == null)
                throw new FormulaNotTranslatableException(name + " needs the report's dataset");
            bool counted = name == "nthlargest" || name == "nthsmallest" || name == "nthmostfrequent" || name == "pthpercentile";
            bool pair = name == "correlation" || name == "covariance" || name == "weightedaverage";
            int field = counted ? 1 : 0;
            int groupIndex = field + (pair ? 2 : 1);
            if (args.Count < groupIndex)
                throw new FormulaNotTranslatableException(name + " without its field");

            string key = "1";
            if (args.Count > groupIndex)
            {
                string group = GroupFor(args, groupIndex) ?? throw new FormulaNotTranslatableException(name + " over a field that is not a report group");
                var parts = new List<string>();
                foreach (string g in _context.GroupNames)
                {
                    string value = _context.GetGroupValue(g) ?? throw new FormulaNotTranslatableException(name + ": group " + g + " has no value expression");
                    parts.Add("CStr(" + value + ")");
                    if (g == group)
                        break;
                }
                key = string.Join(" & ChrW(1) & ", parts);
            }
            string Values(FormulaNode f) => "LookupSet(" + key + ", " + key + ", " + RowScoped().Visit(f).Text + ", " + Quote(_dataSetName) + ")";

            _context.RegisterCodeFunction("crStatistics", n => "    ' Crystal summary statistics (" + n + ")" + StatisticsSource, null);
            string call;
            switch (name)
            {
                case "median": call = "crMedian(" + Values(args[0]) + ")"; break;
                case "mode": call = "crMode(" + Values(args[0]) + ")"; break;
                case "nthlargest": call = "crNthLargest(" + Arg(args, 0) + ", " + Values(args[1]) + ")"; break;
                case "nthsmallest": call = "crNthSmallest(" + Arg(args, 0) + ", " + Values(args[1]) + ")"; break;
                case "nthmostfrequent": call = "crNthMostFrequent(" + Arg(args, 0) + ", " + Values(args[1]) + ")"; break;
                case "pthpercentile": call = "crPercentile(" + Arg(args, 0) + ", " + Values(args[1]) + ")"; break;
                case "correlation": call = "crCorrelation(" + Values(args[0]) + ", " + Values(args[1]) + ")"; break;
                case "covariance": call = "crCovariance(" + Values(args[0]) + ", " + Values(args[1]) + ")"; break;
                default: call = "crWeightedAverage(" + Values(args[0]) + ", " + Values(args[1]) + ")"; break;
            }
            return Primary("Code." + call, name == "mode" || name == "nthmostfrequent" || name == "nthlargest" || name == "nthsmallest" ? Visit(args[field]).Type : FormulaType.Number);
        }

        private const string StatisticsSource = @"
    Private Function crNumbers(ByVal values As Object()) As System.Collections.Generic.List(Of Double)
        Dim result As New System.Collections.Generic.List(Of Double)
        If values Is Nothing Then Return result
        For Each v As Object In values
            If Not (v Is Nothing OrElse IsDBNull(v)) AndAlso IsNumeric(v) Then result.Add(CDbl(v))
        Next
        Return result
    End Function

    ' Distinct non-null values, most frequent first (ties in the order they occur).
    Private Function crByFrequency(ByVal values As Object()) As System.Collections.Generic.List(Of Object)
        Dim counts As New System.Collections.Generic.Dictionary(Of Object, Integer)
        Dim order As New System.Collections.Generic.List(Of Object)
        If values IsNot Nothing Then
            For Each v As Object In values
                If v Is Nothing OrElse IsDBNull(v) Then Continue For
                If counts.ContainsKey(v) Then
                    counts(v) += 1
                Else
                    counts(v) = 1
                    order.Add(v)
                End If
            Next
        End If
        Dim position As New System.Collections.Generic.Dictionary(Of Object, Integer)
        For i As Integer = 0 To order.Count - 1
            position(order(i)) = i
        Next
        order.Sort(Function(a, b) If(counts(a) <> counts(b), counts(b).CompareTo(counts(a)), position(a).CompareTo(position(b))))
        Return order
    End Function

    ' Distinct non-null values in ascending order.
    Private Function crSortedDistinct(ByVal values As Object()) As System.Collections.Generic.List(Of Object)
        Dim result As New System.Collections.Generic.List(Of Object)
        If values Is Nothing Then Return result
        For Each v As Object In values
            If Not (v Is Nothing OrElse IsDBNull(v)) AndAlso Not result.Contains(v) Then result.Add(v)
        Next
        result.Sort(Function(a, b) System.Collections.Comparer.Default.Compare(a, b))
        Return result
    End Function

    Public Function crMedian(ByVal values As Object()) As Object
        Dim n As System.Collections.Generic.List(Of Double) = crNumbers(values)
        If n.Count = 0 Then Return Nothing
        n.Sort()
        Dim m As Integer = n.Count \ 2
        If n.Count Mod 2 = 1 Then Return n(m)
        Return (n(m - 1) + n(m)) / 2
    End Function

    Public Function crMode(ByVal values As Object()) As Object
        Return crNthMostFrequent(1, values)
    End Function

    Public Function crNthMostFrequent(ByVal n As Object, ByVal values As Object()) As Object
        Dim ranked As System.Collections.Generic.List(Of Object) = crByFrequency(values)
        Dim i As Integer = CInt(n)
        If i < 1 OrElse i > ranked.Count Then Return Nothing
        Return ranked(i - 1)
    End Function

    Public Function crNthLargest(ByVal n As Object, ByVal values As Object()) As Object
        Dim sorted As System.Collections.Generic.List(Of Object) = crSortedDistinct(values)
        Dim i As Integer = CInt(n)
        If i < 1 OrElse i > sorted.Count Then Return Nothing
        Return sorted(sorted.Count - i)
    End Function

    Public Function crNthSmallest(ByVal n As Object, ByVal values As Object()) As Object
        Dim sorted As System.Collections.Generic.List(Of Object) = crSortedDistinct(values)
        Dim i As Integer = CInt(n)
        If i < 1 OrElse i > sorted.Count Then Return Nothing
        Return sorted(i - 1)
    End Function

    Public Function crPercentile(ByVal p As Object, ByVal values As Object()) As Object
        Dim n As System.Collections.Generic.List(Of Double) = crNumbers(values)
        If n.Count = 0 Then Return Nothing
        n.Sort()
        Dim rank As Double = CDbl(p) / 100 * (n.Count - 1)
        Dim low As Integer = CInt(Math.Floor(rank))
        Dim high As Integer = CInt(Math.Ceiling(rank))
        Return n(low) + (n(high) - n(low)) * (rank - low)
    End Function

    Private Sub crPairs(ByVal xs As Object(), ByVal ys As Object(), ByVal x As System.Collections.Generic.List(Of Double), ByVal y As System.Collections.Generic.List(Of Double))
        If xs Is Nothing OrElse ys Is Nothing Then Return
        For i As Integer = 0 To Math.Min(xs.Length, ys.Length) - 1
            If Not (xs(i) Is Nothing OrElse IsDBNull(xs(i)) OrElse ys(i) Is Nothing OrElse IsDBNull(ys(i))) AndAlso IsNumeric(xs(i)) AndAlso IsNumeric(ys(i)) Then
                x.Add(CDbl(xs(i)))
                y.Add(CDbl(ys(i)))
            End If
        Next
    End Sub

    Public Function crCovariance(ByVal xs As Object(), ByVal ys As Object()) As Object
        Dim x As New System.Collections.Generic.List(Of Double), y As New System.Collections.Generic.List(Of Double)
        crPairs(xs, ys, x, y)
        If x.Count = 0 Then Return Nothing
        Dim mx As Double = 0, my As Double = 0, s As Double = 0
        For i As Integer = 0 To x.Count - 1
            mx += x(i) : my += y(i)
        Next
        mx /= x.Count : my /= y.Count
        For i As Integer = 0 To x.Count - 1
            s += (x(i) - mx) * (y(i) - my)
        Next
        Return s / x.Count
    End Function

    Public Function crCorrelation(ByVal xs As Object(), ByVal ys As Object()) As Object
        Dim x As New System.Collections.Generic.List(Of Double), y As New System.Collections.Generic.List(Of Double)
        crPairs(xs, ys, x, y)
        If x.Count < 2 Then Return Nothing
        Dim mx As Double = 0, my As Double = 0, sxy As Double = 0, sxx As Double = 0, syy As Double = 0
        For i As Integer = 0 To x.Count - 1
            mx += x(i) : my += y(i)
        Next
        mx /= x.Count : my /= y.Count
        For i As Integer = 0 To x.Count - 1
            sxy += (x(i) - mx) * (y(i) - my) : sxx += (x(i) - mx) ^ 2 : syy += (y(i) - my) ^ 2
        Next
        If sxx = 0 OrElse syy = 0 Then Return Nothing
        Return sxy / Math.Sqrt(sxx * syy)
    End Function

    Public Function crWeightedAverage(ByVal xs As Object(), ByVal ws As Object()) As Object
        Dim x As New System.Collections.Generic.List(Of Double), w As New System.Collections.Generic.List(Of Double)
        crPairs(xs, ws, x, w)
        Dim total As Double = 0, weights As Double = 0
        For i As Integer = 0 To x.Count - 1
            total += x(i) * w(i) : weights += w(i)
        Next
        If weights = 0 Then Return Nothing
        Return total / weights
    End Function
";

        /// <summary>
        /// Next({field}): the field's value on the next record of the report's record order. The query numbers its rows in
        /// Crystal's record order (groups, then record sorts: the NextRowField column); LookupSet gives every row of the
        /// data set as RDL filters it (the record selection), and a function of the report code finds the row numbered
        /// after the current one. Null when the order cannot be written in the query.
        /// </summary>
        private Vb? NextValue(IReadOnlyList<FormulaNode> args)
        {
            if (args.Count == 0 || _dataSetName == null)
                return null;
            string row = _context.NextRowField?.Invoke();
            if (row == null)
                return null;
            Vb value = RowScoped().Visit(args[0]);
            string rows = "LookupSet(1, 1, Fields!" + row + ".Value, " + Quote(_dataSetName) + ")";
            string values = "LookupSet(1, 1, " + value.Text + ", " + Quote(_dataSetName) + ")";
            _context.RegisterHelpers("crNextValue", NextValueSource);
            return Primary("Code.crNextValue(" + rows + ", " + values + ", Fields!" + row + ".Value)", value.Type);
        }

        private const string NextValueSource = @"    Private crNextRows As System.Collections.Generic.Dictionary(Of Long, Object)

    Function crNextValue(ByVal rows As Object(), ByVal values As Object(), ByVal current As Object) As Object
        If crNextRows Is Nothing OrElse crNextRows.Count <> rows.Length Then
            Dim order(rows.Length - 1) As Long
            Dim index(rows.Length - 1) As Integer
            For i As Integer = 0 To rows.Length - 1
                order(i) = CLng(rows(i))
                index(i) = i
            Next
            Array.Sort(order, index)
            crNextRows = New System.Collections.Generic.Dictionary(Of Long, Object)()
            For i As Integer = 0 To order.Length - 1
                crNextRows(order(i)) = If(i + 1 < order.Length, values(index(i + 1)), Nothing)
            Next
        End If
        Dim result As Object = Nothing
        If current IsNot Nothing AndAlso Not IsDBNull(current) AndAlso crNextRows.TryGetValue(CLng(current), result) Then Return result
        Return Nothing
    End Function
";

        // The RDL group for a (condition field[, date interval]) pair of arguments starting at index.
        private string GroupFor(IReadOnlyList<FormulaNode> args, int index)
        {
            if (index >= args.Count || !(args[index] is ReferenceNode groupField))
                return null;
            string key = "{" + groupField.Raw + "}";
            if (args.Count > index + 1 && args[index + 1] is LiteralNode interval)
                return _context.GetGroupName(key + "|" + interval.Text.ToLowerInvariant()) ?? _context.GetGroupName(key);
            return _context.GetGroupName(key);
        }

        // GroupName({field}[, "interval"]): the value the group shows.
        private Vb GroupNameValue(IReadOnlyList<FormulaNode> args)
        {
            var all = new List<FormulaNode> { null };
            all.AddRange(args);
            string group = GroupFor(all, 1);
            string value = _context.GetGroupDisplayName(group);
            if (value != null)
                return Primary("(" + value + ")", FormulaType.Text);
            if (args.Count > 0)
                return Visit(args[0]);
            throw new FormulaNotTranslatableException("GroupName without a field");
        }

        /// <summary>An emitter for the same formula whose field references read the current row (inside aggregates).</summary>
        private VbExpressionEmitter RowScoped()
        {
            if (_scope == FieldScopeMode.Row)
                return this;
            var rowScoped = new VbExpressionEmitter(_context, _dataSetName, _hasLinkedTables, FieldScopeMode.Row);
            foreach (string name in _expanding)
                rowScoped._expanding.Add(name);
            return rowScoped;
        }

        private Vb ToText(IReadOnlyList<FormulaNode> args)
        {
            if (args.Count == 0)
                throw new FormulaNotTranslatableException("ToText without a value");

            Vb value = Visit(args[0]);
            if (args.Count == 1)
            {
                switch (value.Type)
                {
                    case FormulaType.Text:
                        return value;
                    case FormulaType.Number:
                        return Primary("FormatNumber(" + value.Text + ", 2)", FormulaType.Text);
                    case FormulaType.Date:
                        return Primary("FormatDateTime(" + value.Text + ", DateFormat.ShortDate)", FormulaType.Text);
                    // Crystal's default time text is hh:mm:ss with AM/PM straight after it ("10:12:02PM").
                    case FormulaType.Time:
                        return Primary("Format(" + value.Text + ", \"hh:mm:sstt\")", FormulaType.Text);
                    case FormulaType.DateTime:
                        return Primary("(FormatDateTime(" + value.Text + ", DateFormat.ShortDate) & \" \" & Format(" + value.Text + ", \"hh:mm:sstt\"))", FormulaType.Text);
                    default:
                        return Primary("CStr(" + value.Text + ")", FormulaType.Text);
                }
            }

            Vb second = Visit(args[1]);
            if (second.Type == FormulaType.Number)
            {
                if (args.Count >= 3 && args[2] is LiteralNode separator && separator.Type == FormulaType.Text && separator.Text.Length == 0)
                {
                    // ToText(x, n, "") : no thousands separator.
                    return Primary("Format(" + value.Text + ", \"0" + (second.Text == "0" ? string.Empty : "." + new string('0', ParseInt(second.Text))) + "\")", FormulaType.Text);
                }
                return Primary("FormatNumber(" + value.Text + ", " + second.Text + ")", FormulaType.Text);
            }
            if (second.Type == FormulaType.Text)
                return Primary("Format(" + value.Text + ", " + second.Text + ")", FormulaType.Text);

            throw new FormulaNotTranslatableException("ToText with a format of unknown type");
        }

        private static int ParseInt(string text) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

        private Vb DateTimeFunction(IReadOnlyList<FormulaNode> args)
        {
            switch (args.Count)
            {
                case 1:
                    return Call("CDate", args, FormulaType.DateTime);
                case 2:
                    return Primary("CDate(" + Arg(args, 0) + ").Date.Add(CDate(" + Arg(args, 1) + ").TimeOfDay)", FormulaType.DateTime);
                case 3:
                    return Call("DateSerial", args, FormulaType.Date);
                case 6:
                    return Primary("DateSerial(" + Arg(args, 0) + ", " + Arg(args, 1) + ", " + Arg(args, 2) + ").Add(TimeSerial(" +
                                   Arg(args, 3) + ", " + Arg(args, 4) + ", " + Arg(args, 5) + ").TimeOfDay)", FormulaType.DateTime);
                default:
                    throw new FormulaNotTranslatableException("DateTime with " + args.Count.ToString(CultureInfo.InvariantCulture) + " arguments");
            }
        }

        private Vb ColorFunction(IReadOnlyList<FormulaNode> args)
        {
            if (args.Count != 3)
                throw new FormulaNotTranslatableException("Color needs red, green and blue");
            if (args.All(a => a is LiteralNode l && l.Type == FormulaType.Number))
            {
                int[] rgb = args.Select(a => ParseInt(((LiteralNode)a).Text)).ToArray();
                return Primary(Quote(string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", rgb[0], rgb[1], rgb[2])), FormulaType.Text);
            }
            return Primary("String.Format(\"#{0:x2}{1:x2}{2:x2}\", CInt(" + Arg(args, 0) + "), CInt(" + Arg(args, 1) + "), CInt(" + Arg(args, 2) + "))", FormulaType.Text);
        }

        // ----- Operators --------------------------------------------------------------------------------------------

        private Vb VisitUnary(UnaryNode unary)
        {
            Vb operand = Visit(unary.Operand);
            // Bold Reports' parser reads "Not a = b" as "(Not a) = b", where VB reads "Not (a = b)", and fails on a Not
            // that follows a binary operator ("a And Not b"), so both the operand and the whole are parenthesised.
            if (unary.Operator == "not")
            {
                // not (not x) / not HasValue(x): the double negation is dropped (Bold Reports fails on "Not (Not x)").
                string inner = Negated(operand.Text);
                return inner != null ? Primary("(" + inner + ")", FormulaType.Boolean) : Primary("(Not " + Wrap(operand, PrimaryPrecedence) + ")", FormulaType.Boolean);
            }
            return new Vb("-" + Wrap(operand, UnaryPrecedence), operand.Type, UnaryPrecedence);
        }

        /// <summary>True when the arguments are the single number literal <paramref name="code"/>.</summary>
        private static bool IsCharacter(IReadOnlyList<FormulaNode> args, int code) =>
            args.Count == 1 && args[0] is LiteralNode literal && literal.Type == FormulaType.Number &&
            double.TryParse(literal.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value == code;

        /// <summary>x when text is "(Not x)" as a whole, otherwise null.</summary>
        internal static string Negated(string text)
        {
            if (!text.StartsWith("(Not ", StringComparison.Ordinal) || !text.EndsWith(")", StringComparison.Ordinal))
                return null;
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"')
                    inString = !inString;
                else if (!inString && c == '(')
                    depth++;
                else if (!inString && c == ')' && --depth == 0 && i < text.Length - 1)
                    return null;
            }
            return text.Substring(5, text.Length - 6);
        }

        private Vb VisitBinary(BinaryNode binary)
        {
            if (binary.Operator == "in")
                return InExpression(binary);

            // x like [p1, p2] / x startswith [p1, p2]: true when any pattern matches.
            if ((binary.Operator == "like" || binary.Operator == "startswith") && binary.Right is ArrayNode patterns)
            {
                if (patterns.Items.Count == 0)
                    return Primary("False", FormulaType.Boolean);
                return Primary("(" + string.Join(" Or ", patterns.Items.Select(p => Visit(new BinaryNode(binary.Operator, binary.Left, p)).Text)) + ")", FormulaType.Boolean);
            }

            // {field} = {?MultiValueParameter}: the field is one of the parameter's values.
            if (binary.Operator == "=" || binary.Operator == "<>")
            {
                ParameterInfo multiRight = MultiValueParameter(binary.Right), multiLeft = multiRight == null ? MultiValueParameter(binary.Left) : null;
                if (multiRight != null || multiLeft != null)
                {
                    Vb single = Visit(multiRight != null ? binary.Left : binary.Right);
                    string member = MultiValueMember(single.Text, (multiRight ?? multiLeft).RdlName);
                    return binary.Operator == "="
                        ? new Vb(member, FormulaType.Boolean, ComparePrecedence)
                        : Primary("(Not (" + member + "))", FormulaType.Boolean);
                }
            }

            Vb left = Visit(binary.Left);
            // Chr(13) + Chr(10): the carriage return is already a whole line break (vbCrLf).
            if ((binary.Operator == "+" || binary.Operator == "&") && binary.Right is CallNode lineFeed &&
                (lineFeed.Name.Equals("chr", StringComparison.OrdinalIgnoreCase) || lineFeed.Name.Equals("chrw", StringComparison.OrdinalIgnoreCase)) &&
                IsCharacter(lineFeed.Arguments, 10) && left.Text.EndsWith("vbCrLf", StringComparison.Ordinal))
                return left;
            Vb right = binary.Operator == "like" && binary.Right is LiteralNode pattern && pattern.Type == FormulaType.Text
                ? Primary(Quote(LikePattern(pattern.Text)), FormulaType.Text)
                : Visit(binary.Right);

            switch (binary.Operator)
            {
                case "+":
                    if (left.Type == FormulaType.Text || right.Type == FormulaType.Text)
                        return Infix(left, "&", right, ConcatPrecedence, FormulaType.Text);
                    if (IsDate(left.Type) && right.Type == FormulaType.Number)
                        return Primary("DateAdd(\"d\", " + right.Text + ", " + left.Text + ")", left.Type);
                    if (left.Type == FormulaType.Number && IsDate(right.Type))
                        return Primary("DateAdd(\"d\", " + left.Text + ", " + right.Text + ")", right.Type);
                    return Infix(left, "+", right, AddPrecedence, Numeric(left, right));
                case "-":
                    if (IsDate(left.Type) && right.Type == FormulaType.Number)
                        return Primary("DateAdd(\"d\", -" + Wrap(right, UnaryPrecedence) + ", " + left.Text + ")", left.Type);
                    if (IsDate(left.Type) && IsDate(right.Type))
                        return Primary("DateDiff(\"d\", " + right.Text + ", " + left.Text + ")", FormulaType.Number);
                    return Infix(left, "-", right, AddPrecedence, Numeric(left, right));
                case "*": return Infix(left, "*", right, MultiplyPrecedence, FormulaType.Number);
                case "/": return Infix(left, "/", right, MultiplyPrecedence, FormulaType.Number);
                case "%": return new Vb(Wrap(left, MultiplyPrecedence) + " / " + Wrap(right, MultiplyPrecedence + 1) + " * 100", FormulaType.Number, MultiplyPrecedence);
                case "\\": return Infix(left, "\\", right, IntegerDividePrecedence, FormulaType.Number);
                case "^": return Infix(left, "^", right, PowerPrecedence, FormulaType.Number);
                case "mod": return Infix(left, "Mod", right, ModPrecedence, FormulaType.Number);
                case "&": return Infix(left, "&", right, ConcatPrecedence, FormulaType.Text);
                case "=" when IsEmptyText(binary.Right) && IsDataReference(binary.Left):
                    // {field} = "": an empty or a null value, said explicitly (VB also takes Nothing = "" as True).
                    return Primary("(" + Infix(left, "=", right, ComparePrecedence, FormulaType.Boolean).Text + " Or IsNothing(" + left.Text + "))", FormulaType.Boolean);
                case "=" when IsEmptyText(binary.Left) && IsDataReference(binary.Right):
                    return Primary("(" + Infix(left, "=", right, ComparePrecedence, FormulaType.Boolean).Text + " Or IsNothing(" + right.Text + "))", FormulaType.Boolean);
                case "=":
                case "<>":
                case "<":
                case ">":
                case "<=":
                case ">=":
                    return Infix(left, binary.Operator, right, ComparePrecedence, FormulaType.Boolean);
                case "like": return Infix(left, "Like", right, ComparePrecedence, FormulaType.Boolean);
                case "startswith":
                    return new Vb("Left(" + left.Text + ", Len(" + right.Text + ")) = " + Wrap(right, ComparePrecedence + 1), FormulaType.Boolean, ComparePrecedence);
                case "and": return Infix(left, "And", right, AndPrecedence, FormulaType.Boolean);
                case "or": return Infix(left, "Or", right, OrPrecedence, FormulaType.Boolean);
                case "xor": return Infix(left, "Xor", right, XorPrecedence, FormulaType.Boolean);
                case "eqv": return Infix(left, "=", right, ComparePrecedence, FormulaType.Boolean);
                case "imp":
                    return new Vb("(Not " + Wrap(left, PrimaryPrecedence) + ") Or " + Wrap(right, OrPrecedence + 1), FormulaType.Boolean, OrPrecedence);
                default:
                    throw new FormulaNotTranslatableException("Operator " + binary.Operator);
            }
        }

        // Crystal patterns know only * and ?; VB's Like also treats # and [ as special, so those are made literal.
        private static string LikePattern(string pattern) =>
            (pattern ?? string.Empty).Replace("[", "[[]").Replace("#", "[#]");

        private static FormulaType Numeric(Vb left, Vb right) =>
            left.Type == FormulaType.Number || right.Type == FormulaType.Number ? FormulaType.Number : FormulaType.Unknown;

        // Left-associative infix: the right operand needs parentheses at equal precedence.
        private static Vb Infix(Vb left, string op, Vb right, int precedence, FormulaType type) =>
            new Vb(Wrap(left, precedence) + " " + op + " " + Wrap(right, precedence + 1), type, precedence);

        private Vb InExpression(BinaryNode binary)
        {
            Vb value = Visit(binary.Left);
            switch (binary.Right)
            {
                case ArrayNode array:
                    if (array.Items.Count == 0)
                        return Primary("False", FormulaType.Boolean);
                    return Primary("(" + string.Join(" Or ", array.Items.Select(item => Membership(value, item, OrPrecedence + 1))) + ")", FormulaType.Boolean);
                case RangeNode range:
                    return Primary("(" + RangeCondition(value, range) + ")", FormulaType.Boolean);
                case ReferenceNode reference when reference.Kind == ReferenceKind.Parameter:
                    ParameterInfo parameter = _context.GetParameter(reference.Name);
                    string name = parameter?.RdlName ?? RdlNames.Parameter(reference.Name);
                    if (parameter != null && parameter.IsRange)
                        return Primary("(" + value.Text + " >= Parameters!" + name + "_From.Value And " + value.Text + " <= Parameters!" + name + "_To.Value)", FormulaType.Boolean);
                    if (parameter != null && !parameter.IsMultiValue)
                        return Infix(value, "=", Primary("Parameters!" + name + ".Value", parameter.Type), ComparePrecedence, FormulaType.Boolean);
                    return new Vb(MultiValueMember(value.Text, name), FormulaType.Boolean, ComparePrecedence);
                default:
                    throw new FormulaNotTranslatableException("'in' with an unsupported right side");
            }
        }

        /// <summary>
        /// "value is one of the values of a multi-value parameter" (Crystal's = and in with such a parameter). Written
        /// with Join and InStr: Bold Reports cannot compare a value with a parameter's array of values.
        /// </summary>
        private static string MultiValueMember(string value, string parameterName) =>
            "InStr(Chr(1) & Join(Parameters!" + parameterName + ".Value, Chr(1)) & Chr(1), Chr(1) & CStr(" + value + ") & Chr(1)) > 0";

        /// <summary>The multi-value parameter a node refers to, or null.</summary>
        private ParameterInfo MultiValueParameter(FormulaNode node) =>
            node is ReferenceNode reference && reference.Kind == ReferenceKind.Parameter &&
            _context.GetParameter(reference.Name) is ParameterInfo p && p.IsMultiValue && !p.IsRange ? p : null;

        private string Membership(Vb value, FormulaNode item, int minimum)
        {
            if (item is RangeNode range)
                return "(" + RangeCondition(value, range) + ")";
            if (!(item is ArrayNode) && IsArray(item))
            {
                // x in arrayVariable (or in Split(...)): any element equal.
                _context.RegisterHelpers("crArrays", ArrayHelperSource);
                return (_code != null ? string.Empty : "Code.") + "crInArray(" + Visit(item).Text + ", " + value.Text + ")";
            }
            Vb candidate = Visit(item);
            Vb comparison = Infix(value, "=", candidate, ComparePrecedence, FormulaType.Boolean);
            return Wrap(comparison, minimum);
        }

        private string RangeCondition(Vb value, RangeNode range)
        {
            var parts = new List<string>();
            if (range.Low != null)
                parts.Add(Infix(value, range.LowExclusive ? ">" : ">=", Visit(range.Low), ComparePrecedence, FormulaType.Boolean).Text);
            if (range.High != null)
                parts.Add(Infix(value, range.HighExclusive ? "<" : "<=", Visit(range.High), ComparePrecedence, FormulaType.Boolean).Text);
            return string.Join(" And ", parts);
        }

        // ----- Control flow -----------------------------------------------------------------------------------------

        private Vb VisitIf(IfNode node)
        {
            Vb condition = Visit(node.Condition);
            Vb then = Visit(node.Then);
            Vb otherwise = node.Else != null ? Visit(node.Else) : DefaultValue(then.Type);
            FormulaType type = then.Type == otherwise.Type ? then.Type : (then.Type == FormulaType.Unknown ? otherwise.Type : then.Type);
            // IIf, the report function, when both results are safe to evaluate (IIf evaluates both: literals, database
            // fields, parameters and conditions of those); otherwise VB's If, which evaluates only the result it returns
            // (a division, a conversion or a function on a value that may not be there).
            string function = SafeResult(node.Then) && (node.Else == null || SafeResult(node.Else)) ? "IIf(" : "If(";
            return Primary(function + condition.Text + ", " + then.Text + ", " + otherwise.Text + ")", type);
        }

        /// <summary>A result that cannot fail when it is evaluated though not returned: a literal, a field, a parameter, or a condition of those.</summary>
        private static bool SafeResult(FormulaNode node) =>
            node is LiteralNode || IsDataReference(node) ||
            (node is IfNode inner && SafeResult(inner.Then) && (inner.Else == null || SafeResult(inner.Else)));

        /// <summary>A database field or parameter reference ({table.field}, {?parameter}).</summary>
        private static bool IsDataReference(FormulaNode node) =>
            node is ReferenceNode r && (r.Kind == ReferenceKind.Database || r.Kind == ReferenceKind.Parameter);

        /// <summary>The empty text literal "".</summary>
        private static bool IsEmptyText(FormulaNode node) => node is LiteralNode l && l.Type == FormulaType.Text && l.Text.Length == 0;

        private static Vb DefaultValue(FormulaType type)
        {
            switch (type)
            {
                case FormulaType.Number: return Primary("0", FormulaType.Number);
                case FormulaType.Boolean: return Primary("False", FormulaType.Boolean);
                case FormulaType.Date:
                case FormulaType.DateTime:
                case FormulaType.Time: return Primary("Nothing", type);
                default: return Primary("\"\"", FormulaType.Text);
            }
        }

        private Vb VisitSelect(SelectNode select)
        {
            Vb selector = Visit(select.Selector);
            bool selectTrue = select.Selector is LiteralNode literal && literal.Type == FormulaType.Boolean && literal.Text == "True";
            var parts = new List<string>();
            FormulaType type = FormulaType.Unknown;

            foreach (CaseClause clause in select.Cases)
            {
                var conditions = new List<string>();
                foreach (FormulaNode value in clause.Values)
                {
                    if (selectTrue && !(value is RangeNode))
                        conditions.Add(Wrap(Visit(value), OrPrecedence + 1));
                    else
                        conditions.Add(Membership(selector, value, OrPrecedence + 1));
                }
                Vb result = Visit(clause.Result);
                if (type == FormulaType.Unknown)
                    type = result.Type;
                parts.Add(string.Join(" Or ", conditions) + ", " + result.Text);
            }

            Vb fallback = select.Default != null ? Visit(select.Default) : DefaultValue(type);
            parts.Add("True, " + fallback.Text);
            return Primary("Switch(" + string.Join(", ", parts) + ")", type);
        }

        private Vb VisitBlock(BlockNode block)
        {
            var statements = new List<FormulaNode>();
            foreach (FormulaNode statement in block.Statements)
            {
                if (statement is IdentifierNode directive && EvaluationTimeDirectives.Contains(directive.Name))
                    continue;
                if (statement is CallNode call && EvaluationTimeDirectives.Contains(call.Name))
                    continue;
                statements.Add(statement);
            }

            // Procedural blocks are routed to report code before they get here; this is a block nested in an expression.
            if (statements.Count != 1)
                throw new FormulaNotTranslatableException("A formula with " + statements.Count.ToString(CultureInfo.InvariantCulture) + " statements");
            return Visit(statements[0]);
        }
    }
}
