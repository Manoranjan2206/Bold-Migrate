using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Translates a procedural Crystal formula (variables, assignments, loops, statement blocks) into a VB.NET function
    /// for the report's <c>&lt;Code&gt;</c> element, and returns the expression that calls it.
    /// </summary>
    /// <remarks>
    /// Custom code cannot read <c>Fields!</c>, <c>Parameters!</c>, <c>Globals!</c> or aggregates, so every such value is
    /// computed at the call site and passed in as an argument. Crystal <c>Local</c> variables become locals of the
    /// function; <c>Global</c> and <c>Shared</c> variables become fields of the report's code class, so formulas that
    /// share a variable see the same value. The formula's value is the value of the last expression evaluated, as in
    /// Crystal.
    /// </remarks>
    internal sealed class CodeFunctionBuilder
    {
        private const string ResultVariable = "crResult";

        private readonly VbExpressionEmitter _callSite;
        private readonly List<string> _arguments = new List<string>();
        private readonly Dictionary<string, string> _parameterByArgument = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Variable> _variables = new Dictionary<string, Variable>(StringComparer.OrdinalIgnoreCase);
        private readonly StringBuilder _body = new StringBuilder();
        private VbExpressionEmitter _inside;
        private FormulaContext _context;
        private int _indent = 2;

        private sealed class Variable
        {
            public string VbName;
            public string VbType;
            public FormulaType Type;
            public bool IsReportLevel;

            /// <summary>A parameter of a custom function: declared in the function's header, not in its body.</summary>
            public bool IsParameter;
        }

        /// <summary>
        /// Translates a custom function in Crystal syntax (<c>Function (StringVar a, NumberVar b)</c> followed by its
        /// formula) into a VB function of the report code. The parameters are Object parameters named after the
        /// Crystal ones; the function's value is the value of its last expression, as in Crystal.
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">The function cannot be translated or does not compile.</exception>
        internal static BasicSyntaxTranslator.CustomFunction BuildCustomFunction(string text, string name, FormulaContext context)
        {
            Match header = Regex.Match(text ?? string.Empty, @"(?is)\bFunction\s*\(([^)]*)\)");
            if (!header.Success)
                throw new FormulaNotTranslatableException("The custom function has no Function (…) header");
            var parameters = new List<(string name, FormulaType type)>();
            foreach (string raw in header.Groups[1].Value.Split(','))
            {
                if (raw.Trim().Length == 0)
                    continue;
                string[] words = raw.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length != 2 || words[0].Equals("range", StringComparison.OrdinalIgnoreCase) || words.Any(w => w.Equals("range", StringComparison.OrdinalIgnoreCase) || w.Equals("array", StringComparison.OrdinalIgnoreCase)))
                    throw new FormulaNotTranslatableException("The custom function has a range or array parameter ('" + raw.Trim() + "')");
                FormulaType type;
                switch (words[0].ToLowerInvariant())
                {
                    case "numbervar": case "currencyvar": type = FormulaType.Number; break;
                    case "booleanvar": type = FormulaType.Boolean; break;
                    case "datevar": type = FormulaType.Date; break;
                    case "timevar": type = FormulaType.Time; break;
                    case "datetimevar": type = FormulaType.DateTime; break;
                    default: type = FormulaType.Text; break;
                }
                parameters.Add((words[1], type));
            }
            FormulaNode body = CrystalFormulaParser.Parse(text.Substring(header.Index + header.Length));

            var builder = new CodeFunctionBuilder(null);
            builder._inside = new VbExpressionEmitter(context, null, false, FieldScopeMode.Row, builder);
            foreach ((string parameter, FormulaType type) in parameters)
                builder._variables[parameter] = new Variable { VbName = "p_" + RdlNames.Identifier(parameter, "x"), VbType = "Object", Type = type, IsParameter = true };
            builder.EmitStatements(body);

            var declarations = new StringBuilder();
            foreach (Variable local in builder._variables.Values.Where(v => !v.IsReportLevel && !v.IsParameter))
                declarations.AppendLine("        Dim " + local.VbName + " As " + local.VbType + " = " + DefaultOf(local.VbType));
            string list = string.Join(", ", builder._variables.Values.Where(v => v.IsParameter).Select(v => "ByVal " + v.VbName + " As Object"));
            string head = "    Public Function " + name + "(" + list + ") As Object" + Environment.NewLine;
            if (builder._variables.Values.Any(v => v.IsReportLevel))
                throw new FormulaNotTranslatableException("The custom function uses a global or shared variable");
            return new BasicSyntaxTranslator.CustomFunction
            {
                Name = name,
                Source = head + "        Dim " + ResultVariable + " As Object = Nothing" + Environment.NewLine + declarations + builder._body +
                         "        Return " + ResultVariable + Environment.NewLine + "    End Function" + Environment.NewLine,
                Stub = head + "        Return Nothing" + Environment.NewLine + "    End Function" + Environment.NewLine,
            };
        }

        private CodeFunctionBuilder(VbExpressionEmitter callSite)
        {
            _callSite = callSite;
        }

        /// <summary>
        /// Builds the function for <paramref name="formula"/>, registers it in <paramref name="context"/>, and returns the
        /// call expression (without '=').
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">A construct cannot be translated, or the generated function does not compile.</exception>
        public static string BuildCall(FormulaNode formula, string preferredName, FormulaContext context, VbExpressionEmitter callSite, Func<CodeFunctionBuilder, VbExpressionEmitter> insideEmitter)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            var builder = new CodeFunctionBuilder(callSite) { _context = context };
            builder._inside = insideEmitter(builder);
            builder.EmitStatements(formula);

            var declarations = new StringBuilder();
            foreach (Variable local in builder._variables.Values.Where(v => !v.IsReportLevel))
                declarations.AppendLine("        Dim " + local.VbName + " As " + local.VbType + " = " + DefaultOf(local.VbType));

            // "Block Address - Updated" → Formula_Block_Address_Updated
            string name = Regex.Replace(RdlNames.Identifier("Formula_" + (preferredName ?? "Expression"), "Formula_Expression"), "_{2,}", "_").TrimEnd('_');
            string parameters = string.Join(", ", builder._parameterByArgument.Values.Select(p => "ByVal " + p + " As Object"));
            string Source(string functionName) =>
                "    Public Function " + functionName + "(" + parameters + ") As Object" + Environment.NewLine +
                "        Dim " + ResultVariable + " As Object = Nothing" + Environment.NewLine +
                declarations +
                builder._body +
                "        Return " + ResultVariable + Environment.NewLine +
                "    End Function" + Environment.NewLine;

            var reportVariables = builder._variables.Values
                .Where(v => v.IsReportLevel)
                .Select(v => new KeyValuePair<string, string>(v.VbName, v.VbType))
                .ToList();

            // Check the function on its own (with the report-level variables and the helpers it uses) before it goes into the report.
            string check = string.Concat(reportVariables.Select(v => "    Private " + v.Key + " As " + v.Value + " = " + DefaultOf(v.Value) + Environment.NewLine)) +
                           context.HelperSource + Source(name);
            string error = SsrsExpressionCompiler.CheckCode(check);
            if (error != null)
                throw new FormulaNotTranslatableException("The generated report code does not compile: " + error);

            string registered = context.RegisterCodeFunction(name, Source, reportVariables);
            return "Code." + registered + "(" + string.Join(", ", builder._arguments) + ")";
        }

        /// <summary>
        /// Called by the inside emitter for every value custom code cannot compute itself: returns the parameter that
        /// receives it, adding one when this value is new.
        /// </summary>
        public string Parameter(FormulaNode node, out FormulaType type)
        {
            if (_callSite == null)
                throw new FormulaNotTranslatableException("A custom function cannot read fields, summaries or report values");
            string argument = _callSite.EmitArgument(node, out type);
            if (!_parameterByArgument.TryGetValue(argument, out string parameter))
            {
                parameter = "a" + (_parameterByArgument.Count + 1).ToString(CultureInfo.InvariantCulture);
                _parameterByArgument[argument] = parameter;
                _arguments.Add(argument);
            }
            return parameter;
        }

        /// <summary>The value of a shared variable a subreport sets, as the call site's item reads it, or null.</summary>
        private string SharedValue(string name)
        {
            using (FormulaContext.UseItemScope(_callSite.Scope))
            {
                return _context?.SharedVariableValue?.Invoke(name);
            }
        }

        /// <summary>The parameter that receives an RDL expression computed at the call site.</summary>
        private string ArgumentParameter(string argument)
        {
            if (!_parameterByArgument.TryGetValue(argument, out string parameter))
            {
                parameter = "a" + (_parameterByArgument.Count + 1).ToString(CultureInfo.InvariantCulture);
                _parameterByArgument[argument] = parameter;
                _arguments.Add(argument);
            }
            return parameter;
        }

        /// <summary>Returns the VB name and type of a declared Crystal variable.</summary>
        public bool TryVariable(string name, out string vbName, out FormulaType type)
        {
            if (_variables.TryGetValue(name, out Variable variable))
            {
                vbName = variable.VbName;
                type = variable.Type;
                return true;
            }
            vbName = null;
            type = FormulaType.Unknown;
            return false;
        }

        private void Line(string text) => _body.Append(' ', _indent * 4).AppendLine(text);

        private void EmitStatements(FormulaNode node)
        {
            if (node is BlockNode block)
            {
                foreach (FormulaNode statement in block.Statements)
                    EmitStatement(statement);
            }
            else
            {
                EmitStatement(node);
            }
        }

        private void EmitStatement(FormulaNode node)
        {
            switch (node)
            {
                case IdentifierNode directive when VbExpressionEmitter.IsEvaluationTimeDirective(directive.Name):
                case CallNode call when VbExpressionEmitter.IsEvaluationTimeDirective(call.Name):
                    return;

                case BlockNode block:
                    EmitStatements(block);
                    return;

                case VariableDeclarationNode declaration:
                    Variable variable = Declare(declaration);
                    if (declaration.InitialValue != null)
                    {
                        Line(variable.VbName + " = " + Expression(declaration.InitialValue));
                        Line(ResultVariable + " = " + variable.VbName);
                    }
                    else if (string.Equals(declaration.Scope, "shared", StringComparison.OrdinalIgnoreCase) && _callSite != null && SharedValue(declaration.Name) is string linked)
                    {
                        // A shared variable a subreport sets: its value where the item reads it (this record's subreport
                        // rows in the data region, all records' after it).
                        Line(variable.VbName + " = " + ArgumentParameter(linked));
                    }
                    return;

                case AssignmentNode assignment:
                    if (!_variables.TryGetValue(assignment.Name, out Variable target))
                        throw new FormulaNotTranslatableException("Assignment to undeclared variable " + assignment.Name);
                    if (assignment.Index != null)
                    {
                        // Crystal arrays count from 1, the code's arrays from 0.
                        string element = target.VbName + "(CInt(" + Expression(assignment.Index) + ") - 1)";
                        Line(element + " = " + Expression(assignment.Value));
                        Line(ResultVariable + " = " + element);
                        return;
                    }
                    Line(target.VbName + " = " + Expression(assignment.Value));
                    Line(ResultVariable + " = " + target.VbName);
                    return;

                case RedimNode redim:
                    if (!_variables.TryGetValue(redim.Name, out Variable array) || array.VbType != "Object()")
                        throw new FormulaNotTranslatableException("Redim of " + redim.Name + ", which is not an array variable");
                    Line("ReDim " + (redim.Preserve ? "Preserve " : string.Empty) + array.VbName + "(CInt(" + Expression(redim.Size) + ") - 1)");
                    return;

                case IfNode ifNode:
                    Line("If " + Expression(ifNode.Condition) + " Then");
                    Indented(() => EmitStatements(ifNode.Then));
                    Line("Else");
                    // Without an else, a false condition gives the formula no value (Crystal's type default).
                    Indented(() =>
                    {
                        if (ifNode.Else != null)
                            EmitStatements(ifNode.Else);
                        else
                            Line(ResultVariable + " = Nothing");
                    });
                    Line("End If");
                    return;

                case ForNode loop:
                    if (!_variables.TryGetValue(loop.Variable, out Variable counter))
                        throw new FormulaNotTranslatableException("For loop over undeclared variable " + loop.Variable);
                    Line("For " + counter.VbName + " = " + Expression(loop.From) + " To " + Expression(loop.To) +
                         (loop.Step != null ? " Step " + Expression(loop.Step) : string.Empty));
                    Indented(() => EmitStatements(loop.Body));
                    Line("Next");
                    return;

                case WhileNode loop when loop.TestAfterBody:
                    Line("Do");
                    Indented(() => EmitStatements(loop.Body));
                    Line("Loop While " + Expression(loop.Condition));
                    return;

                case WhileNode loop:
                    Line("Do While " + Expression(loop.Condition));
                    Indented(() => EmitStatements(loop.Body));
                    Line("Loop");
                    return;

                case ExitNode exit:
                    Line(exit.ExitsFor ? "Exit For" : "Exit Do");
                    return;

                case SelectNode select:
                    EmitSelect(select);
                    return;

                default:
                    Line(ResultVariable + " = " + Expression(node));
                    return;
            }
        }

        // A statement-form select: each case's result is a statement (or an expression whose value becomes the result).
        private void EmitSelect(SelectNode select)
        {
            string selector = Expression(select.Selector);
            string keyword = "If ";
            foreach (CaseClause clause in select.Cases)
            {
                string condition = string.Join(" OrElse ", clause.Values.Select(v => "(" + _inside.EmitCaseCondition(selector, select.Selector, v) + ")"));
                Line(keyword + condition + " Then");
                Indented(() => EmitStatements(clause.Result));
                keyword = "ElseIf ";
            }
            Line("Else");
            Indented(() =>
            {
                if (select.Default != null)
                    EmitStatements(select.Default);
                else
                    Line(ResultVariable + " = Nothing");
            });
            Line("End If");
        }

        private string Expression(FormulaNode node) => _inside.EmitArgument(node, out _);

        private void Indented(Action action)
        {
            _indent++;
            try
            {
                action();
            }
            finally
            {
                _indent--;
            }
        }

        private Variable Declare(VariableDeclarationNode declaration)
        {
            if (_variables.TryGetValue(declaration.Name, out Variable existing))
                return existing;

            bool reportLevel = !string.Equals(declaration.Scope, "local", StringComparison.OrdinalIgnoreCase);
            var variable = new Variable
            {
                VbName = (reportLevel ? "g_" : "v_") + RdlNames.Identifier(declaration.Name, "x"),
                IsReportLevel = reportLevel,
            };
            if (declaration.VariableType.EndsWith(" array", StringComparison.OrdinalIgnoreCase))
            {
                // A Crystal array (1-based) is a .NET object array (0-based); subscripts subtract 1.
                variable.VbType = "Object()";
                variable.Type = FormulaType.Array;
                _variables[declaration.Name] = variable;
                return variable;
            }
            switch (declaration.VariableType.ToLowerInvariant())
            {
                case "numbervar": variable.VbType = "Double"; variable.Type = FormulaType.Number; break;
                case "currencyvar": variable.VbType = "Decimal"; variable.Type = FormulaType.Number; break;
                case "booleanvar": variable.VbType = "Boolean"; variable.Type = FormulaType.Boolean; break;
                case "datevar": variable.VbType = "Date"; variable.Type = FormulaType.Date; break;
                case "timevar": variable.VbType = "Date"; variable.Type = FormulaType.Time; break;
                case "datetimevar": variable.VbType = "Date"; variable.Type = FormulaType.DateTime; break;
                default: variable.VbType = "String"; variable.Type = FormulaType.Text; break;
            }
            _variables[declaration.Name] = variable;
            return variable;
        }

        internal static string DefaultOf(string vbType)
        {
            switch (vbType)
            {
                case "String": return "\"\"";
                case "Boolean": return "False";
                case "Date": return "Nothing";
                case "Object()": return "New Object() {}";
                default: return "0";
            }
        }
    }
}
