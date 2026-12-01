using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Crystal parameter fields → RDL report parameters (range parameters become a From/To pair).</summary>
    internal sealed class ParameterMapper
    {
        static readonly Regex DateLiteral = new Regex(@"^\s*(?:Date|DateTime|CDate|CDateTime)?\s*\(\s*(\d{4})\s*,\s*(\d{1,2})\s*,\s*(\d{1,2})(?:\s*,\s*(\d{1,2})\s*,\s*(\d{1,2})\s*,\s*(\d{1,2}))?\s*\)\s*$", RegexOptions.Compiled);

        readonly MapContext _ctx;
        readonly List<CNode> _parameters = new List<CNode>();

        public ParameterMapper(MapContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>Registers this report's parameters in the formula context (before any formula is translated).</summary>
        public void Register()
        {
            foreach (CNode parameter in _ctx.Report.ListOf("Parameters", "Parameter"))
            {
                string owner = parameter.Peek("ReportName");
                // The main report lists every parameter; ReportName says which subreport one belongs to.
                bool mine = string.IsNullOrEmpty(owner) || (_ctx.IsSubreport && string.Equals(owner, _ctx.ReportName, StringComparison.OrdinalIgnoreCase));
                if (!mine)
                {
                    parameter.Rest(MapStatus.Mapped, "subreport RDL", "parameter of subreport " + owner + "; written to that subreport's RDL");
                    continue;
                }
                _parameters.Add(parameter);
                string name = parameter.Peek("Name") ?? parameter.Name;
                _ctx.Context.WithParameter(name, FormulaContext.ToFormulaType(parameter.Peek("Type")),
                    parameter.PeekBool("AllowMultiValue"),
                    (parameter.Peek("ValueRangeKind") ?? string.Empty).EndsWith("Range", StringComparison.Ordinal));
            }
        }

        public XElement Build(out XElement layout)
        {
            layout = null;
            var result = new List<XElement>();
            foreach (CNode parameter in ParentsFirst())
            {
                result.AddRange(Map(parameter));
            }
            if (result.Count == 0)
            {
                return null;
            }
            // A parent whose value filters a cascading prompt's list of values is used in that list's query.
            foreach (XElement parent in result.Where(p => _filteringParents.Contains((string)p.Attribute("Name")) && p.Element(R.Ns + "UsedInQuery") == null))
            {
                XElement multi = parent.Element(R.Ns + "MultiValue");
                if (multi != null)
                {
                    multi.AddBeforeSelf(R.E("UsedInQuery", "True"));
                }
                else
                {
                    parent.Add(R.E("UsedInQuery", "True"));
                }
            }
            const int columns = 4;
            int rows = (result.Count + columns - 1) / columns;
            layout = R.E("ReportParametersLayout", R.E("GridLayoutDefinition",
                R.E("NumberOfColumns", columns.ToString(CultureInfo.InvariantCulture)),
                R.E("NumberOfRows", rows.ToString(CultureInfo.InvariantCulture)),
                R.E("CellDefinitions", result.Select((p, i) => R.E("CellDefinition",
                    R.E("ColumnIndex", (i % columns).ToString(CultureInfo.InvariantCulture)),
                    R.E("RowIndex", (i / columns).ToString(CultureInfo.InvariantCulture)),
                    R.E("ParameterName", (string)p.Attribute("Name")))))));
            return R.E("ReportParameters", result);
        }

        IEnumerable<XElement> Map(CNode p)
        {
            string crystalName = p.Take("Name", "ReportParameter/@Name") ?? p.Name;
            string name = RdlNames.Parameter(crystalName);
            string crystalType = p.Take("Type", "ReportParameter/DataType");
            FormulaType type = FormulaContext.ToFormulaType(crystalType);
            string dataType = DataType(crystalType);
            string prompt = p.Take("Description", "ReportParameter/Prompt");
            if (string.IsNullOrWhiteSpace(prompt))
            {
                prompt = crystalName;
            }
            bool multi = p.TakeBool("AllowMultiValue", "ReportParameter/MultiValue");
            bool allowNull = p.TakeBool("AllowNullValue", "ReportParameter/Nullable");
            bool optional = p.TakeBool("IsOptionalPrompt", "ReportParameter/Nullable", note: "an optional prompt may be left empty");
            bool prompted = p.TakeBool("PromptToUser", "ReportParameter/Hidden", true);
            bool linked = crystalName.StartsWith("Pm-", StringComparison.OrdinalIgnoreCase);
            bool hidden = !prompted || linked;
            p.Take("ReportName", "RDL file", "parameter of this report");
            p.Take("FormulaForm", "Parameters!" + name + ".Value");
            p.Take("ParameterType", "ReportParameter", "report parameter");
            string range = p.Take("ValueRangeKind", "ReportParameter (From/To pair for ranges)") ?? string.Empty;
            bool isRange = range.EndsWith("Range", StringComparison.Ordinal) && !range.EndsWith("DiscreteAndRange", StringComparison.Ordinal);
            if (range.EndsWith("DiscreteAndRange", StringComparison.Ordinal))
            {
                p.Approx("ValueRangeKind", "ReportParameter", "discrete-and-range parameter mapped as discrete values");
            }

            // Pick list and defaults
            var listValues = p.Items("DefaultValues").Select(v => (value: v.Take("Value", "ValidValues/ParameterValue/Value"), label: v.Take("Description", "ValidValues/ParameterValue/Label")))
                .Where(v => v.value != null).ToList();
            foreach (CNode v in p.Items("DefaultValues"))
            {
                v.Rest(MapStatus.Mapped, "ValidValues/ParameterValue", "pick-list value");
            }
            string sortMethod = p.Take("DefaultValueSortMethod", "ValidValues order") ?? string.Empty;
            string sortOrder = p.Take("DefaultValueSortOrder", "ValidValues order") ?? string.Empty;
            if (!sortOrder.EndsWith("NoSort", StringComparison.Ordinal))
            {
                bool byDescription = sortMethod.EndsWith("Description", StringComparison.Ordinal);
                Func<(string value, string label), string> key = v => byDescription ? v.label ?? v.value : v.value;
                listValues = sortOrder.EndsWith("Descending", StringComparison.Ordinal)
                    ? listValues.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase).ToList()
                    : listValues.OrderBy(key, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
            string display = p.Take("DefaultValueDisplayType", "ValidValues/ParameterValue/Label") ?? string.Empty;
            bool showBoth = display.EndsWith("DescriptionAndValue", StringComparison.Ordinal);

            // A pick list read from a database field (browse field) becomes a dataset of its distinct values; a cascading
            // prompt's values are those that go with its parents' values.
            string browse = Browse(p);
            List<DataMapper.ParentPrompt> parents = Prerequisites(p).Select(Parent).ToList();
            string valuesDataSet = browse == null ? null : _ctx.Data?.ValuesDataSet(browse, name, parents);
            if (browse != null)
            {
                if (valuesDataSet != null)
                {
                    p.RecordObject("BrowseField", MapStatus.Mapped, "ReportParameter/ValidValues/DataSetReference", "values of " + browse);
                    p.Take("BrowseField", "ReportParameter/ValidValues/DataSetReference", "values of " + browse);
                }
                else
                {
                    p.RecordObject("BrowseField", MapStatus.NoEquivalent, null, "the browse field is not a column of a table query");
                    p.None("BrowseField", "the browse field is not a column of a table query");
                }
            }
            p.NotApplicable("HeadingText", "Crystal parameter panel heading");
            RecordPrerequisites(p, crystalName, valuesDataSet, parents);

            bool custom = p.PeekBool("AllowCustomCurrentValues", true);
            if (listValues.Count > 0 && custom)
            {
                p.Approx("AllowCustomCurrentValues", "ReportParameter/ValidValues", "Crystal also lets the user type a value that is not in the list; RDL offers the list");
            }
            else
            {
                p.Take("AllowCustomCurrentValues", "ReportParameter/ValidValues", listValues.Count > 0 ? "list only" : "free entry");
            }

            var defaults = p.Items("InitialValues").Select(v => v.Take("Value", "ReportParameter/DefaultValue")).Where(v => v != null).ToList();
            p.RecordObject("InitialValues", MapStatus.Mapped, "ReportParameter/DefaultValue", "default value");
            // Values saved with the report (its last run): without an initial value they are the value Crystal starts with.
            if (defaults.Count == 0)
            {
                defaults = p.Items("CurrentValues").Select(v => v.Take("Value", "ReportParameter/DefaultValue", "value saved with the report")).Where(v => v != null).ToList();
            }
            p.RecordObject("CurrentValues", MapStatus.NotApplicable, null, "value saved with the report's last run; the initial value is the default");
            p.RecordObject("Values", MapStatus.NotApplicable, null, "current values saved with the report's last run");

            p.NotApplicable("AllowHierarchyValues", "hierarchical (BusinessObjects) parameter option");
            p.NotApplicable("Attributes", "Crystal parameter attributes");
            p.NotApplicable("IsDataFoundationParameter", "BusinessObjects data foundation option");
            p.NotApplicable("IsEditableOnPanel", "Crystal viewer parameter panel");
            p.NotApplicable("IsShownOnPanel", "Crystal viewer parameter panel");
            p.NotApplicable("KeepLastValueSelected", "Crystal viewer prompt behaviour");
            p.NotApplicable("InitialValuesFunction", "Crystal prompt function with no formula");
            p.NotApplicable("Usage", "Crystal usage flags");
            p.NotApplicable("UseCount", "Crystal bookkeeping");
            p.NotApplicable("Length", "Crystal bookkeeping");
            p.NotApplicable("Kind", "parameter field kind");
            p.NotApplicable("IsRecurring", "Crystal bookkeeping");
            if (p.Has("EditMask"))
            {
                p.None("EditMask", "RDL has no input mask for parameters");
            }
            if (p.Has("MinimumValue") || p.Has("MaximumValue"))
            {
                p.None("MinimumValue", "RDL parameters have no minimum/maximum check");
                p.None("MaximumValue", "RDL parameters have no minimum/maximum check");
            }

            XElement Parameter(string rdlName, string promptText, IList<string> values)
            {
                var element = R.E("ReportParameter", new XAttribute("Name", rdlName), R.E("DataType", dataType));
                // RDL does not allow a multi-value parameter to be nullable.
                if ((allowNull || optional) && !multi)
                {
                    element.Add(R.E("Nullable", "true"));
                }
                if (values.Count > 0)
                {
                    element.Add(R.E("DefaultValue", R.E("Values", values.Select(v => R.E("Value", Value(v, type))))));
                }
                else if (hidden && multi)
                {
                    // A hidden parameter needs a default; Crystal fills linked parameters from the main report. A
                    // multi-value parameter cannot be null, so its default is an empty value of its type.
                    string empty = dataType == "String" ? string.Empty : dataType == "Boolean" ? "false" : dataType == "DateTime" ? "1900-01-01" : "0";
                    element.Add(R.E("DefaultValue", R.E("Values", R.E("Value", empty))));
                }
                else if (hidden)
                {
                    // A hidden parameter needs a default; Crystal fills linked parameters from the main report.
                    element.Add(R.E("DefaultValue", R.E("Values", R.E("Value", new XAttribute(XNamespace.Get("http://www.w3.org/2001/XMLSchema-instance") + "nil", "true")))));
                    if (element.Element(R.Ns + "Nullable") == null)
                    {
                        element.Add(R.E("Nullable", "true"));
                    }
                }
                if (dataType == "String" && (optional || allowNull || (hidden && multi && values.Count == 0)))
                {
                    element.Add(R.E("AllowBlank", "true"));
                }
                element.Add(R.E("Prompt", promptText));
                if (listValues.Count > 0 && valuesDataSet == null)
                {
                    element.Add(R.E("ValidValues", R.E("ParameterValues", listValues.Select(v => R.E("ParameterValue",
                        R.E("Value", Value(v.value, type)),
                        R.E("Label", showBoth && v.label != null ? v.value + " - " + v.label : v.label ?? v.value))))));
                }
                if (valuesDataSet != null)
                {
                    element.Add(R.E("ValidValues", R.E("DataSetReference", R.E("DataSetName", valuesDataSet), R.E("ValueField", "Value"), R.E("LabelField", "Value"))));
                }
                if (hidden)
                {
                    element.Add(R.E("Hidden", "true"));
                }
                if (_ctx.QueryParameterNames.Contains(rdlName))
                {
                    element.Add(R.E("UsedInQuery", "True"));
                }
                if (multi)
                {
                    element.Add(R.E("MultiValue", "true"));
                }
                return element;
            }

            if (isRange)
            {
                ParameterInfo info = _ctx.Context.GetParameter(crystalName);
                string baseName = info?.RdlName ?? name;
                yield return Parameter(baseName + "_From", prompt + " (from)", defaults.Take(1).ToList());
                yield return Parameter(baseName + "_To", prompt + " (to)", defaults.Skip(1).Take(1).ToList());
            }
            else
            {
                yield return Parameter(name, prompt, defaults);
            }
        }

        /// <summary>The RDL names of the parents whose values filter a cascading prompt's list of values.</summary>
        readonly HashSet<string> _filteringParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The database field a parameter's pick list is read from ({Table.Field}), or null.</summary>
        static string Browse(CNode p) => p.Peek("BrowseField/FormulaForm") ?? p.Peek("BrowseField");

        /// <summary>
        /// The parents a cascading prompt depends on (DirectPrerequisiteParameterNames: a list of names, or one value), each
        /// with the extraction value that names it.
        /// </summary>
        static List<(CNode node, string name)> Prerequisites(CNode p)
        {
            XElement names = p.Find("DirectPrerequisiteParameterNames");
            if (names == null)
            {
                return new List<(CNode, string)>();
            }
            IEnumerable<CNode> values = names.HasElements ? p.Items("DirectPrerequisiteParameterNames") : new[] { new CNode(names, p.Ledger) };
            return values.SelectMany(v => (v.Text ?? string.Empty).Split(',').Select(n => (v, Regex.Replace(n.Trim(), @"^\{\?(.*)\}$", "$1").Trim())))
                .Where(x => x.Item2.Length > 0).ToList();
        }

        /// <summary>This report's parameter of a Crystal name, or null.</summary>
        CNode Find(string crystalName) =>
            _parameters.FirstOrDefault(x => string.Equals(x.Peek("Name") ?? x.Name, crystalName, StringComparison.OrdinalIgnoreCase));

        /// <summary>A parent of a cascading prompt, as the values dataset filters by it.</summary>
        DataMapper.ParentPrompt Parent((CNode node, string name) prerequisite)
        {
            CNode parent = Find(prerequisite.name);
            if (parent == null)
            {
                return new DataMapper.ParentPrompt { Name = prerequisite.name, Problem = "parent " + prerequisite.name + " is not a parameter of this report" };
            }
            string range = parent.Peek("ValueRangeKind") ?? string.Empty;
            return new DataMapper.ParentPrompt
            {
                Name = parent.Peek("Name") ?? parent.Name,
                BrowseField = Browse(parent),
                MultiValue = parent.PeekBool("AllowMultiValue"),
                Range = range.EndsWith("Range", StringComparison.Ordinal) && !range.EndsWith("DiscreteAndRange", StringComparison.Ordinal),
            };
        }

        /// <summary>
        /// The parameters in Crystal's order, except that a cascading prompt's parents come before it: RDL evaluates a
        /// parameter's list of values from the parameters listed before it.
        /// </summary>
        List<CNode> ParentsFirst()
        {
            var ordered = new List<CNode>();
            var visiting = new HashSet<CNode>();
            void Add(CNode p)
            {
                if (ordered.Contains(p) || !visiting.Add(p))
                {
                    return;
                }
                foreach ((CNode _, string name) in Prerequisites(p))
                {
                    CNode parent = Find(name);
                    if (parent != null)
                    {
                        Add(parent);
                    }
                }
                ordered.Add(p);
            }
            _parameters.ForEach(Add);
            return ordered;
        }

        /// <summary>What became of each parent of a cascading prompt, in the ledger.</summary>
        void RecordPrerequisites(CNode p, string crystalName, string valuesDataSet, List<DataMapper.ParentPrompt> parents)
        {
            List<(CNode node, string name)> prerequisites = Prerequisites(p);
            for (int i = 0; i < prerequisites.Count; i++)
            {
                DataMapper.ParentPrompt parent = parents[i];
                CNode node = prerequisites[i].node;
                const string Order = "ReportParameters (parent listed first)";
                if (valuesDataSet == null)
                {
                    node.Approx(null, Order, "listed after parent " + parent.Name + "; the list of values of " + crystalName + " is not read from a table query, so it is not filtered by " + parent.Name);
                }
                else if (parent.Condition != null)
                {
                    string rdlParent = RdlNames.Parameter(parent.Name);
                    _filteringParents.Add(rdlParent);
                    node.Take(null, "DataSet[" + valuesDataSet + "]/Query/QueryParameters/QueryParameter (=Parameters!" + rdlParent + ".Value)",
                        "parent " + parent.Name + ", listed first: the list of values of " + crystalName + " keeps the rows where " +
                        Regex.Replace(parent.Condition, @"\{\?[^{}]+\}", "the value of " + parent.Name));
                }
                else
                {
                    node.Approx(null, Order, "listed after parent " + parent.Name + "; the list of values of " + crystalName + " is not filtered by it: " + parent.Problem);
                }
            }
        }

        static string DataType(string crystalType)
        {
            switch ((crystalType ?? string.Empty).Replace("crFieldValueType", string.Empty))
            {
                case "BooleanField": return "Boolean";
                case "DateField":
                case "DateTimeField":
                case "TimeField": return "DateTime";
                case "Int8sField":
                case "Int8uField":
                case "Int16sField":
                case "Int16uField":
                case "Int32sField":
                case "Int32uField": return "Integer";
                case "NumberField":
                case "CurrencyField": return "Float";
                default: return "String";
            }
        }

        /// <summary>A Crystal parameter value as RDL writes it: dates as ISO text, booleans as true/false.</summary>
        static string Value(string value, FormulaType type)
        {
            if (value == null)
            {
                return null;
            }
            if (type == FormulaType.Date || type == FormulaType.DateTime || type == FormulaType.Time)
            {
                Match m = DateLiteral.Match(value);
                if (m.Success)
                {
                    var date = new DateTime(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                        m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0,
                        m.Groups[5].Success ? int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0,
                        m.Groups[6].Success ? int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) : 0);
                    return date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                }
                if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed) ||
                    DateTime.TryParse(value, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out parsed))
                {
                    return parsed.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                }
            }
            if (type == FormulaType.Boolean)
            {
                return value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || value.Trim() == "1" ? "true" : "false";
            }
            return value;
        }
    }
}
