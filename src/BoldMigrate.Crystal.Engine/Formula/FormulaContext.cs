using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>The value type of a formula expression, as far as the translator can tell.</summary>
    public enum FormulaType
    {
        /// <summary>Not known.</summary>
        Unknown,
        /// <summary>Text.</summary>
        Text,
        /// <summary>Number or currency.</summary>
        Number,
        /// <summary>Boolean.</summary>
        Boolean,
        /// <summary>Date without time.</summary>
        Date,
        /// <summary>Time of day.</summary>
        Time,
        /// <summary>Date and time.</summary>
        DateTime,
        /// <summary>Array.</summary>
        Array,
    }

    /// <summary>
    /// Where the report item that owns a formula sits, which decides how a database field reference is scoped in RDL.
    /// </summary>
    public enum FieldScopeMode
    {
        /// <summary>Not set: the converter keeps its historical scoping rules.</summary>
        Unspecified,
        /// <summary>Inside the data region (group header, detail, group footer): fields are read from the current row.</summary>
        Row,
        /// <summary>Outside the data region before the data (report header): the first record's value.</summary>
        FirstRecord,
        /// <summary>Outside the data region after the data (report footer, page footer): the last record's value.</summary>
        LastRecord,
        /// <summary>Inside the data region after a group's rows (group footer): the group's last record.</summary>
        GroupLast,
    }

    /// <summary>A Crystal summary operation (CrSummaryOperationEnum without the "crSummaryOperation" prefix).</summary>
    public enum SummaryOperation
    {
        /// <summary>Sum.</summary>
        Sum,
        /// <summary>Average.</summary>
        Average,
        /// <summary>Maximum.</summary>
        Maximum,
        /// <summary>Minimum.</summary>
        Minimum,
        /// <summary>Count.</summary>
        Count,
        /// <summary>Distinct count.</summary>
        DistinctCount,
        /// <summary>Sample standard deviation.</summary>
        SampleStandardDeviation,
        /// <summary>Population standard deviation.</summary>
        PopStandardDeviation,
        /// <summary>Sample variance.</summary>
        SampleVariance,
        /// <summary>Population variance.</summary>
        PopVariance,
        /// <summary>An operation with no RDL aggregate (median, mode, Nth largest, percentage...).</summary>
        Other,
    }

    /// <summary>When a Crystal running total is evaluated or reset (CrRunningTotalConditionEnum).</summary>
    public enum RunningTotalCondition
    {
        /// <summary>Every record / never reset.</summary>
        NoCondition,
        /// <summary>On change of a field.</summary>
        OnChangeOfField,
        /// <summary>On change of a group.</summary>
        OnChangeOfGroup,
        /// <summary>When a formula is true.</summary>
        OnFormula,
    }

    /// <summary>A Crystal running total as the translator needs it.</summary>
    public sealed class RunningTotalInfo
    {
        /// <summary>Gets or sets the Crystal summary operation.</summary>
        public SummaryOperation Operation { get; set; }

        /// <summary>Gets or sets the summarized field's formula name, for example <c>{emmain.number}</c> or <c>{@Due Date}</c>.</summary>
        public string SummarizedFormulaName { get; set; }

        /// <summary>Gets or sets when the total is evaluated.</summary>
        public RunningTotalCondition EvaluationType { get; set; }

        /// <summary>Gets or sets the evaluation formula text or field formula name, depending on <see cref="EvaluationType"/>.</summary>
        public string Evaluation { get; set; }

        /// <summary>Gets or sets when the total resets.</summary>
        public RunningTotalCondition ResetType { get; set; }

        /// <summary>Gets or sets the RDL group the total resets on, when it resets on a group.</summary>
        public string ResetGroupName { get; set; }
    }

    /// <summary>A Crystal parameter as the translator needs it.</summary>
    public sealed class ParameterInfo
    {
        /// <summary>Gets or sets the RDL parameter name.</summary>
        public string RdlName { get; set; }

        /// <summary>Gets or sets the value type.</summary>
        public FormulaType Type { get; set; }

        /// <summary>Gets or sets a value indicating whether the parameter accepts several values.</summary>
        public bool IsMultiValue { get; set; }

        /// <summary>Gets or sets a value indicating whether the parameter is a range.</summary>
        public bool IsRange { get; set; }
    }

    /// <summary>
    /// Report-level facts the formula translator needs to resolve references: formula definitions, field types,
    /// parameters, running totals and RDL group names. One context is active per conversion (see <see cref="Use"/>).
    /// </summary>
    public sealed class FormulaContext
    {
        /// <summary>
        /// Formula, parameter, running total and SQL expression names: Crystal keeps a name's trailing spaces (a formula
        /// saved as "Code128Native ") while a reference to it ({@Code128Native }) reads trimmed, so names compare trimmed.
        /// </summary>
        internal static readonly StringComparer NameComparer = new TrimmedNameComparer();

        private sealed class TrimmedNameComparer : StringComparer
        {
            public override int Compare(string x, string y) => StringComparer.OrdinalIgnoreCase.Compare(x?.Trim(), y?.Trim());
            public override bool Equals(string x, string y) => StringComparer.OrdinalIgnoreCase.Equals(x?.Trim(), y?.Trim());
            public override int GetHashCode(string obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj?.Trim() ?? string.Empty);
        }

        [ThreadStatic]
        private static FormulaContext _current;

        [ThreadStatic]
        private static FieldScopeMode _itemScope;

        private readonly Dictionary<string, string> _formulaTexts = new Dictionary<string, string>(NameComparer);
        private readonly Dictionary<string, FormulaType> _formulaTypes = new Dictionary<string, FormulaType>(NameComparer);
        private readonly HashSet<string> _basicFormulas = new HashSet<string>(NameComparer);
        private readonly Dictionary<string, FormulaType> _fieldTypes = new Dictionary<string, FormulaType>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ParameterInfo> _parameters = new Dictionary<string, ParameterInfo>(NameComparer);
        private readonly Dictionary<string, RunningTotalInfo> _runningTotals = new Dictionary<string, RunningTotalInfo>(NameComparer);
        private readonly Dictionary<string, string> _groupNamesByCondition = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _groupNames = new List<string>();
        private readonly Dictionary<string, string> _fieldNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _sqlExpressions = new Dictionary<string, string>(NameComparer);
        private readonly Dictionary<string, FormulaType> _sqlExpressionTypes = new Dictionary<string, FormulaType>(NameComparer);
        private readonly Dictionary<string, string> _groupValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _calculatedFields = new Dictionary<string, string>(NameComparer);
        private readonly Dictionary<string, string> _codeFunctionByShape = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _codeFunctions = new List<string>();
        private readonly HashSet<string> _codeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<KeyValuePair<string, string>> _codeFields = new List<KeyValuePair<string, string>>();
        private readonly bool _isShared;

        /// <summary>Creates an empty context for one conversion.</summary>
        public FormulaContext()
        {
        }

        private FormulaContext(bool isShared)
        {
            _isShared = isShared;
        }

        /// <summary>Gets the context of the conversion running on this thread, or an empty context.</summary>
        public static FormulaContext Current => _current ?? Empty;

        /// <summary>Gets an empty context (no definitions known). It cannot hold report code.</summary>
        public static FormulaContext Empty { get; } = new FormulaContext(isShared: true);

        /// <summary>
        /// Gets the VB.NET code for the report's <c>&lt;Code&gt;</c> element: the variables shared between formulas and
        /// the functions generated for procedural formulas. Null when no formula needed code.
        /// </summary>
        public string CodeBlock
        {
            get
            {
                if (_codeFunctions.Count == 0)
                    return null;
                var code = new StringBuilder();
                foreach (KeyValuePair<string, string> variable in _codeFields)
                    code.Append("    Private ").Append(variable.Key).Append(" As ").Append(variable.Value).Append(" = ")
                        .AppendLine(CodeFunctionBuilder.DefaultOf(variable.Value));
                foreach (string function in _codeFunctions)
                    code.AppendLine().Append(function);
                return code.ToString();
            }
        }

        private readonly List<string> _helperSources = new List<string>();

        /// <summary>
        /// Adds a block of fixed helper functions (arrays, ToWords) to the report code once, under the given name.
        /// Generated functions are compiled together with the helpers added so far.
        /// </summary>
        public void RegisterHelpers(string name, string source)
        {
            string text = "    ' " + name + Environment.NewLine + source;
            if (_helperSources.Contains(text))
                return;
            _helperSources.Add(text);
            RegisterCodeFunction(name, n => text, null);
        }

        /// <summary>Gets the helper functions added so far (see <see cref="RegisterHelpers"/>).</summary>
        public string HelperSource => string.Concat(_helperSources);

        /// <summary>
        /// Adds a generated function to the report code and returns its name. <paramref name="source"/> produces the
        /// function's source for a given name; a function identical to one already added is not added twice.
        /// <paramref name="reportVariables"/> are the report-level variables (name, VB type) the function uses.
        /// </summary>
        /// <exception cref="FormulaNotTranslatableException">This is the shared empty context, which has no report to hold code.</exception>
        /// <summary>
        /// The VB source of a function already registered in the report code, or null. The barcode mapping reads the
        /// generator formula's own source to recover the value it encodes.
        /// </summary>
        public string CodeFunctionSource(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            foreach (string function in _codeFunctions)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(
                        function, @"\bFunction\s+" + System.Text.RegularExpressions.Regex.Escape(name) + @"\s*\("))
                {
                    return function;
                }
            }
            return null;
        }

        public string RegisterCodeFunction(string name, Func<string, string> source, IEnumerable<KeyValuePair<string, string>> reportVariables)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (_isShared)
                throw new FormulaNotTranslatableException("A procedural formula outside a report conversion");

            string shape = source("\u0001");
            if (_codeFunctionByShape.TryGetValue(shape, out string existing))
                return existing;

            string unique = RdlNames.Unique(name, _codeNames);
            _codeFunctionByShape[shape] = unique;
            _codeFunctions.Add(source(unique));
            foreach (KeyValuePair<string, string> variable in reportVariables ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                if (!_codeFields.Any(f => string.Equals(f.Key, variable.Key, StringComparison.OrdinalIgnoreCase)))
                    _codeFields.Add(variable);
            }
            return unique;
        }

        /// <summary>
        /// Gets the location of the report item whose formulas are being translated on this thread.
        /// </summary>
        public static FieldScopeMode ItemScope => _itemScope;

        /// <summary>Gets the RDL group names in Crystal group order.</summary>
        public IReadOnlyList<string> GroupNames => _groupNames;

        /// <summary>
        /// Makes <paramref name="context"/> the active context on this thread until the returned object is disposed.
        /// </summary>
        public static IDisposable Use(FormulaContext context)
        {
            FormulaContext previous = _current;
            _current = context;
            return new Restore(() => _current = previous);
        }

        /// <summary>
        /// Sets the location of the report items being built until the returned object is disposed.
        /// </summary>
        public static IDisposable UseItemScope(FieldScopeMode scope)
        {
            FieldScopeMode previous = _itemScope;
            _itemScope = scope;
            return new Restore(() => _itemScope = previous);
        }

        /// <summary>Returns the text of formula field <paramref name="name"/>, or null when the report has none.</summary>
        public string GetFormulaText(string name) => name != null && _formulaTexts.TryGetValue(name, out string text) ? text : null;

        /// <summary>Returns the result type of formula field <paramref name="name"/>.</summary>
        public FormulaType GetFormulaType(string name) => name != null && _formulaTypes.TryGetValue(name, out FormulaType t) ? t : FormulaType.Unknown;

        /// <summary>Returns the type of database field <paramref name="table"/>.<paramref name="field"/>.</summary>
        public FormulaType GetFieldType(string table, string field)
        {
            if (table != null && _fieldTypes.TryGetValue(table + "." + field, out FormulaType typed))
                return typed;
            return field != null && _fieldTypes.TryGetValue(field, out FormulaType bare) ? bare : FormulaType.Unknown;
        }

        /// <summary>Returns parameter <paramref name="name"/>, or null.</summary>
        public ParameterInfo GetParameter(string name) => name != null && _parameters.TryGetValue(name, out ParameterInfo p) ? p : null;

        /// <summary>Returns running total <paramref name="name"/>, or null.</summary>
        public RunningTotalInfo GetRunningTotal(string name) => name != null && _runningTotals.TryGetValue(name, out RunningTotalInfo r) ? r : null;

        /// <summary>
        /// Returns the RDL group name of the Crystal group whose condition field has formula name
        /// <paramref name="conditionFormulaName"/> (for example <c>{emmain.number}</c>), or null.
        /// </summary>
        public string GetGroupName(string conditionFormulaName) =>
            conditionFormulaName != null && _groupNamesByCondition.TryGetValue(conditionFormulaName, out string name) ? name : null;

        /// <summary>Returns the RDL group name of the Crystal group at <paramref name="index"/>, or null.</summary>
        public string GetGroupName(int index) => index >= 0 && index < _groupNames.Count ? _groupNames[index] : null;

        /// <summary>Registers a formula definition (used by tests and by subreport contexts).</summary>
        public FormulaContext WithFormula(string name, string text, FormulaType type = FormulaType.Unknown, bool basicSyntax = false)
        {
            _formulaTexts[name] = text;
            _formulaTypes[name] = type;
            if (basicSyntax)
                _basicFormulas.Add(name);
            else
                _basicFormulas.Remove(name);
            return this;
        }

        /// <summary>
        /// Notes the emitter adds when a translation is only close to Crystal's meaning (a user function library call,
        /// a look at the next record); the caller records the formula as approximated with these notes.
        /// </summary>
        public List<string> ApproximationNotes { get; } = new List<string>();

        /// <summary>True when formula field <paramref name="name"/> is written in Crystal's Basic syntax.</summary>
        public bool IsBasicSyntax(string name) => name != null && _basicFormulas.Contains(name);

        /// <summary>Registers a database field type (used by tests).</summary>
        public FormulaContext WithField(string table, string field, FormulaType type)
        {
            if (table != null)
                _fieldTypes[table + "." + field] = type;
            _fieldTypes[field] = type;
            return this;
        }

        /// <summary>Registers a parameter (used by tests).</summary>
        public FormulaContext WithParameter(string name, FormulaType type, bool isMultiValue = false, bool isRange = false)
        {
            _parameters[name] = new ParameterInfo { RdlName = RdlNames.Parameter(name), Type = type, IsMultiValue = isMultiValue, IsRange = isRange };
            return this;
        }

        /// <summary>Registers a group (used by tests).</summary>
        public FormulaContext WithGroup(string conditionFormulaName, string rdlName)
        {
            if (!_groupNames.Contains(rdlName))
                _groupNames.Add(rdlName);
            if (!_groupNamesByCondition.ContainsKey(conditionFormulaName))
                _groupNamesByCondition[conditionFormulaName] = rdlName;
            return this;
        }

        /// <summary>Returns the name of the formula field whose text is <paramref name="text"/>, or null.</summary>
        public string FindFormulaName(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            string trimmed = text.Trim();
            foreach (KeyValuePair<string, string> formula in _formulaTexts)
            {
                if (string.Equals(formula.Value.Trim(), trimmed, StringComparison.Ordinal))
                    return formula.Key;
            }
            return null;
        }

        /// <summary>Registers a running total (used by tests).</summary>
        public FormulaContext WithRunningTotal(string name, RunningTotalInfo info)
        {
            _runningTotals[name] = info;
            return this;
        }

        /// <summary>
        /// Gets or sets the value Crystal's <c>DefaultAttribute</c> stands for in the condition formula being translated
        /// (a VB expression, for example <c>"#000000"</c>), or null outside condition formulas.
        /// </summary>
        public string DefaultAttribute { get; set; }

        /// <summary>
        /// Gets or sets the expression Crystal's <c>CurrentFieldValue</c> stands for (the value of the field whose
        /// display string or format is being computed), or null.
        /// </summary>
        public string CurrentFieldValue { get; set; }

        /// <summary>
        /// Gets or sets the expression of the innermost group's value (for <c>GroupNumber</c>), or null when the report
        /// has no groups or they are not known yet.
        /// </summary>
        public string InnermostGroupValue { get; set; }

        private readonly HashSet<string> _customFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Registers a custom function that is in the report code under its own name.</summary>
        public void AddCustomFunction(string name) => _customFunctions.Add(name);

        /// <summary>Gets a value indicating whether <paramref name="name"/> is a custom function of the report code.</summary>
        public bool IsCustomFunction(string name) => _customFunctions.Contains(name);

        /// <summary>Registers the RDL dataset field that holds database field <paramref name="table"/>.<paramref name="field"/>.</summary>
        public FormulaContext WithFieldName(string table, string field, string rdlName)
        {
            if (table != null)
                _fieldNames[table + "." + field] = rdlName;
            if (!_fieldNames.ContainsKey(field))
                _fieldNames[field] = rdlName;
            return this;
        }

        /// <summary>Returns the RDL dataset field name of a database field; the field name itself when none is registered.</summary>
        public string GetRdlFieldName(string table, string field)
        {
            if (table != null && _fieldNames.TryGetValue(table + "." + field, out string qualified))
                return qualified;
            return field != null && _fieldNames.TryGetValue(field, out string bare) ? bare : field;
        }

        private readonly Dictionary<string, string> _tableDataSets = new Dictionary<string, string>(NameComparer);

        /// <summary>
        /// Registers a table whose fields the report's dataset cannot hold (its data source cannot join it, as Bold
        /// Reports' XML data source cannot join sibling elements): they are read from the table's own dataset.
        /// </summary>
        public FormulaContext WithTableDataSet(string table, string dataSet)
        {
            if (table != null && dataSet != null)
                _tableDataSets[table] = dataSet;
            return this;
        }

        /// <summary>The own dataset of a table registered with <see cref="WithTableDataSet"/>, or null.</summary>
        public string GetTableDataSet(string table) => table != null && _tableDataSets.TryGetValue(table, out string dataSet) ? dataSet : null;

        /// <summary>Registers a SQL expression field and the RDL dataset field that holds its value.</summary>
        public FormulaContext WithSqlExpression(string name, string rdlFieldName, FormulaType type)
        {
            _sqlExpressions[name] = rdlFieldName;
            _sqlExpressionTypes[name] = type;
            return this;
        }

        /// <summary>Returns the RDL dataset field of SQL expression field <paramref name="name"/>, or null.</summary>
        public string GetSqlExpressionField(string name, out FormulaType type)
        {
            type = name != null && _sqlExpressionTypes.TryGetValue(name, out FormulaType t) ? t : FormulaType.Unknown;
            return name != null && _sqlExpressions.TryGetValue(name, out string field) ? field : null;
        }

        /// <summary>
        /// Registers a group with the expression of its value (what <c>GroupName</c> shows), without '='.
        /// <paramref name="key"/> is the condition field's formula name, followed by "|" and the date condition when the
        /// group is on a date interval.
        /// </summary>
        public FormulaContext WithGroup(string key, string rdlName, string valueExpression)
        {
            WithGroup(key, rdlName);
            _groupValues[rdlName] = valueExpression;
            return this;
        }

        /// <summary>Registers the dataset calculated field that holds formula field <paramref name="formulaName"/>.</summary>
        public FormulaContext WithCalculatedField(string formulaName, string rdlFieldName)
        {
            _calculatedFields[formulaName] = rdlFieldName;
            return this;
        }

        /// <summary>Returns the dataset calculated field of a formula field, or null when the formula is inlined where used.</summary>
        public string GetCalculatedField(string formulaName) =>
            !BuildingCalculatedField && formulaName != null && _calculatedFields.TryGetValue(formulaName, out string field) ? field : null;

        /// <summary>
        /// True while a calculated field's own value is translated: Bold Reports cannot evaluate a calculated field that
        /// reads another calculated field, so formulas it uses are written out in full rather than read from their fields.
        /// </summary>
        public bool BuildingCalculatedField { get; set; }

        /// <summary>Returns the value expression (without '=') of RDL group <paramref name="rdlName"/>, or null.</summary>
        public string GetGroupValue(string rdlName) => rdlName != null && _groupValues.TryGetValue(rdlName, out string value) ? value : null;

        /// <summary>
        /// Gets or sets the source of the data set field that numbers the rows in Crystal's record order (for Next); it
        /// returns null when the query cannot number them.
        /// </summary>
        public Func<string> NextRowField { get; set; }

        /// <summary>Formula fields whose SSRS expression (without '=') is given (AI-assisted fixes), by formula name.</summary>
        public Dictionary<string, string> FormulaOverrides { get; } = new Dictionary<string, string>(NameComparer);

        /// <summary>Formula texts whose SSRS expression (without '=') is given, by their text with white space collapsed.</summary>
        public Dictionary<string, string> TextOverrides { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>A formula text with its white space collapsed, the key of <see cref="TextOverrides"/>.</summary>
        public static string NormalizeText(string text) => System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();

        /// <summary>
        /// Gets or sets the source of the value of a shared variable a subreport sets (an RDL expression without '=',
        /// computed from the subreport's rows of the current record), or null for a variable no subreport sets this way.
        /// </summary>
        public Func<string, string> SharedVariableValue { get; set; }

        private readonly Dictionary<string, string> _groupDisplayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Registers what <c>GroupName</c> shows for RDL group <paramref name="rdlName"/> when the group has its own name formula.</summary>
        public void WithGroupDisplayName(string rdlName, string expression) => _groupDisplayNames[rdlName] = expression;

        /// <summary>Returns what <c>GroupName</c> shows for the group (its name formula, else its value), or null.</summary>
        public string GetGroupDisplayName(string rdlName) => rdlName != null && _groupDisplayNames.TryGetValue(rdlName, out string name) ? name : GetGroupValue(rdlName);

        /// <summary>
        /// What a translation of this report's formulas refers to, Crystal name to RDL (--ai-context): the database
        /// fields, the parameters, the groups, the formulas held in calculated fields and the custom functions.
        /// </summary>
        public Dictionary<string, object> Describe(string dataSetName)
        {
            bool qualified = _fieldTypes.Keys.Any(k => k.Contains("."));
            var fields = new List<Dictionary<string, object>>();
            foreach (KeyValuePair<string, FormulaType> field in _fieldTypes.Where(f => f.Key.Contains(".") == qualified))
            {
                int dot = field.Key.LastIndexOf('.');
                string rdl = dot < 0 ? GetRdlFieldName(null, field.Key) : GetRdlFieldName(field.Key.Substring(0, dot), field.Key.Substring(dot + 1));
                fields.Add(new Dictionary<string, object> { ["crystal"] = "{" + field.Key + "}", ["rdl"] = "Fields!" + rdl + ".Value", ["type"] = field.Value.ToString() });
            }
            var groups = new List<Dictionary<string, object>>();
            for (int i = 0; i < _groupNames.Count; i++)
            {
                string name = _groupNames[i];
                groups.Add(new Dictionary<string, object>
                {
                    ["level"] = i + 1,
                    ["rdlGroup"] = name,
                    ["crystalCondition"] = _groupNamesByCondition.FirstOrDefault(g => g.Value == name).Key,
                    ["value"] = GetGroupValue(name),
                });
            }
            return new Dictionary<string, object>
            {
                ["dataSet"] = dataSetName,
                ["fields"] = fields,
                ["parameters"] = _parameters.Select(p => new Dictionary<string, object>
                {
                    ["crystal"] = "{?" + p.Key + "}", ["rdl"] = "Parameters!" + p.Value.RdlName + ".Value", ["type"] = p.Value.Type.ToString(),
                    ["multiValue"] = p.Value.IsMultiValue, ["range"] = p.Value.IsRange,
                }).ToList(),
                ["groups"] = groups,
                ["calculatedFields"] = _calculatedFields.Select(c => new Dictionary<string, object> { ["formula"] = "{@" + c.Key + "}", ["rdl"] = "Fields!" + c.Value + ".Value" }).ToList(),
                ["sqlExpressions"] = _sqlExpressions.Select(s => new Dictionary<string, object> { ["crystal"] = "{%" + s.Key + "}", ["rdl"] = "Fields!" + s.Value + ".Value" }).ToList(),
                ["runningTotals"] = _runningTotals.Keys.Select(k => "{#" + k + "}").ToList(),
                ["customFunctions"] = _customFunctions.ToList(),
            };
        }

        /// <summary>
        /// Maps a Crystal field value type as the extraction writes it (for example <c>crFieldValueTypeInt32sField</c>)
        /// to a <see cref="FormulaType"/>.
        /// </summary>
        public static FormulaType ToFormulaType(string crystalType)
        {
            switch ((crystalType ?? string.Empty).Replace("crFieldValueType", string.Empty))
            {
                case "Int8sField":
                case "Int8uField":
                case "Int16sField":
                case "Int16uField":
                case "Int32sField":
                case "Int32uField":
                case "NumberField":
                case "CurrencyField":
                    return FormulaType.Number;
                case "BooleanField":
                    return FormulaType.Boolean;
                case "DateField":
                    return FormulaType.Date;
                case "TimeField":
                    return FormulaType.Time;
                case "DateTimeField":
                    return FormulaType.DateTime;
                case "StringField":
                case "TransientMemoField":
                case "PersistentMemoField":
                    return FormulaType.Text;
                default:
                    return FormulaType.Unknown;
            }
        }

        private sealed class Restore : IDisposable
        {
            private Action _restore;

            public Restore(Action restore) { _restore = restore; }

            public void Dispose()
            {
                _restore?.Invoke();
                _restore = null;
            }
        }
    }

    /// <summary>
    /// RDL naming rules: report item, group, field and parameter names must be CLS-compliant identifiers — a letter first,
    /// then letters, digits or underscores.
    /// </summary>
    public static class RdlNames
    {
        /// <summary>
        /// Turns <paramref name="name"/> into a valid RDL identifier: invalid characters become '_', and a name that does
        /// not start with a letter gets a leading 'F_'. Returns <paramref name="fallback"/> for an empty name.
        /// </summary>
        public static string Identifier(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name))
                return fallback;
            var builder = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            string result = builder.ToString();
            if (!char.IsLetter(result[0]))
                result = "F_" + result;
            return result;
        }

        /// <summary>
        /// The RDL parameter name for a Crystal parameter: a leading '@' or '?' is dropped and the rest made a valid
        /// identifier.
        /// </summary>
        public static string Parameter(string crystalName)
        {
            string name = (crystalName ?? string.Empty).Trim().TrimStart('@', '?');
            return Identifier(name, "Parameter");
        }

        /// <summary>
        /// Returns <paramref name="name"/>, or <paramref name="name"/>_2, _3… when it is already in <paramref name="used"/>,
        /// and records the result.
        /// </summary>
        public static string Unique(string name, ISet<string> used)
        {
            if (used == null)
                throw new ArgumentNullException(nameof(used));
            string candidate = name;
            for (int n = 2; used.Contains(candidate); n++)
                candidate = name + "_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            used.Add(candidate);
            return candidate;
        }
    }
}
