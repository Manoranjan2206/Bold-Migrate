using System.Collections.Generic;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>A Crystal formula the translator could not turn into an SSRS expression.</summary>
    public sealed class FormulaFailure
    {
        public string Where { get; set; }
        public string Formula { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// Crystal formula text → SSRS expression for one report: the parser and VB emitter over the report's
    /// <see cref="FormulaContext"/> (formulas, fields, parameters, groups, running totals, SQL expressions).
    /// </summary>
    internal sealed class FormulaService
    {
        public FormulaService(FormulaContext context, string dataSetName)
        {
            Context = context;
            DataSetName = dataSetName;
        }

        public FormulaContext Context { get; }

        public string DataSetName { get; set; }

        public List<FormulaFailure> Failures { get; } = new List<FormulaFailure>();

        /// <summary>The reason the last call returned null, or null when the formula was empty.</summary>
        public string LastError { get; private set; }

        /// <summary>Why the last translation is only close to Crystal's meaning, or null when it is exact.</summary>
        public string LastApproximation { get; private set; }

        /// <summary>True when the formula holds nothing but comments and white space.</summary>
        public static bool IsBlank(string formula)
        {
            if (string.IsNullOrWhiteSpace(formula))
            {
                return true;
            }
            // Anything before a "//" other than white space (a string with "//" in it included) is content.
            for (int i = 0; i < formula.Length; i++)
            {
                char c = formula[i];
                if (c == '/' && i + 1 < formula.Length && formula[i + 1] == '/')
                {
                    int end = formula.IndexOf('\n', i);
                    i = end < 0 ? formula.Length : end;
                }
                else if (!char.IsWhiteSpace(c))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Translates a formula into an SSRS expression ("=..."). Returns null when the formula is blank (LastError null)
        /// or cannot be translated (LastError says why; the failure is also recorded in <see cref="Failures"/>).
        /// </summary>
        public string Translate(string formula, FieldScopeMode scope, string where, string formulaName = null)
        {
            LastError = null;
            LastApproximation = null;
            if (IsBlank(formula))
            {
                return null;
            }
            if (Given(formula, formulaName) is string given)
            {
                return given;
            }
            try
            {
                Context.ApproximationNotes.Clear();
                // A Basic-syntax formula field is translated through a reference to it (it becomes report code).
                FormulaNode tree = Context.IsBasicSyntax(formulaName) ? new ReferenceNode("@" + formulaName) : CrystalFormulaParser.Parse(formula);
                string expression = VbExpressionEmitter.Emit(tree, Context, DataSetName, hasLinkedTables: true, scope, formulaName);
                LastApproximation = Context.ApproximationNotes.Count == 0 ? null : string.Join("; ", Context.ApproximationNotes.Distinct());
                return expression;
            }
            catch (FormulaSyntaxException ex)
            {
                return Fail(where, formula, "Syntax: " + ex.Message);
            }
            catch (FormulaNotTranslatableException ex)
            {
                return Fail(where, formula, ex.Message);
            }
        }

        // The expression given for this formula field or this formula text (AI-assisted fixes), or null.
        string Given(string formula, string formulaName)
        {
            if (formulaName != null && Context.FormulaOverrides.TryGetValue(formulaName, out string byName))
            {
                return "=" + byName;
            }
            return Context.TextOverrides.TryGetValue(FormulaContext.NormalizeText(formula), out string byText) ? "=" + byText : null;
        }

        /// <summary>Translates without recording a failure (for probing whether a formula is a per-row value).</summary>
        public string TryTranslate(string formula, FieldScopeMode scope, string formulaName)
        {
            LastApproximation = null;
            if (IsBlank(formula))
            {
                return null;
            }
            if (Given(formula, formulaName) is string given)
            {
                return given;
            }
            try
            {
                Context.ApproximationNotes.Clear();
                FormulaNode tree = Context.IsBasicSyntax(formulaName) ? new ReferenceNode("@" + formulaName) : CrystalFormulaParser.Parse(formula);
                string expression = VbExpressionEmitter.Emit(tree, Context, DataSetName, hasLinkedTables: true, scope, formulaName);
                LastApproximation = Context.ApproximationNotes.Count == 0 ? null : string.Join("; ", Context.ApproximationNotes.Distinct());
                return expression;
            }
            catch (FormulaSyntaxException)
            {
                return null;
            }
            catch (FormulaNotTranslatableException)
            {
                return null;
            }
        }

        /// <summary>
        /// Translates a condition formula. <paramref name="defaultAttribute"/> is the VB value of the property it
        /// overrides, which Crystal's DefaultAttribute stands for.
        /// </summary>
        public string TranslateCondition(string formula, FieldScopeMode scope, string where, string defaultAttribute)
        {
            Context.DefaultAttribute = defaultAttribute;
            try
            {
                return Translate(formula, scope, where);
            }
            finally
            {
                Context.DefaultAttribute = null;
            }
        }

        string Fail(string where, string formula, string reason)
        {
            LastError = reason;
            Failures.Add(new FormulaFailure { Where = where, Formula = formula, Reason = reason });
            return null;
        }
    }
}
