using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// Shared variables a subreport sets for the main report to read (Crystal's way of passing a subreport total up).
    /// An RDL subreport cannot hand a value back, so the main report computes it itself: the subreport's data set is
    /// copied into the main report, and the value is the aggregate over that data set's rows whose link fields equal the
    /// current record's (LookupSet), computed by a function of the report code. A variable is read this way when every
    /// assignment the subreport makes to it is one aggregate over its rows:
    /// <list type="bullet">
    /// <item><c>v := Sum({x})</c> (any summary of the whole subreport: Sum, Count, Maximum, Minimum, Average, DistinctCount);</item>
    /// <item><c>v := v + Sum({x}, {group})</c> or <c>v + Count(…)</c> (group subtotals added up: the total);</item>
    /// <item><c>v := v + {x}</c> (each record added up: the Sum).</item>
    /// </list>
    /// Assignments of a constant (a reset) do not change the value. Other assignments leave the variable to the report
    /// code, where the main report sees its own value (Crystal's would come from the subreport). A suppressed subreport
    /// is not run by Crystal, so it sets nothing.
    /// </summary>
    internal sealed class SubreportSharedValues
    {
        static readonly Dictionary<string, string> Operations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sum"] = "Sum", ["count"] = "Count", ["maximum"] = "Max", ["minimum"] = "Min", ["average"] = "Avg", ["distinctcount"] = "DistinctCount",
        };

        readonly MapContext _main;
        readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // The variables the subreport adds to (v := v + ...) rather than sets.
        readonly HashSet<string> _accumulated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public SubreportSharedValues(MapContext main)
        {
            _main = main;
        }

        /// <summary>
        /// The RDL expression (without '=') of a shared variable a subreport sets, where the item being translated reads
        /// it, or null. In the data region it is the value from the current record's subreport rows. After the data
        /// (report footer) it is what Crystal has there once every record ran the subreport: the total over all records
        /// for a variable the subreport adds to, else the last record's value. Before the data (report header) no
        /// subreport has run yet, so the report code's own value stands (null).
        /// </summary>
        public string Value(string variable)
        {
            if (variable == null || !_values.TryGetValue(variable, out string value))
            {
                return null;
            }
            switch (FormulaContext.ItemScope)
            {
                case FieldScopeMode.FirstRecord:
                    return null;
                case FieldScopeMode.LastRecord:
                    return (_accumulated.Contains(variable) ? "Sum(" : "Last(") + value + ", " + R.Quote(_main.DataSetName) + ")";
                default:
                    return value;
            }
        }

        /// <summary>Finds the variables and adds the subreports' data sets they need to <paramref name="dataSets"/>.</summary>
        public void Build(XElement dataSources, XElement dataSets)
        {
            XElement root = _main.Report.Element.Parent;
            if (root == null || dataSets == null || _main.DataSetName == null)
            {
                return;
            }
            foreach (XElement item in _main.Report.Element.Descendants("ReportItem").Where(r => (string)r.Attribute("kind") == "crReportObjectKindSubreport"))
            {
                string name = Value(item, "SubreportName");
                // Crystal does not run a suppressed subreport (or one in a suppressed section), so its variables keep their values.
                bool suppressed = new[] { item, item.Ancestors("Section").FirstOrDefault(), item.Ancestors("Area").FirstOrDefault() }
                    .Any(e => Value(e?.Elements("Object").FirstOrDefault(o => (string)o.Attribute("key") == "Format"), "EnableSuppress") == "true");
                if (name == null || Value(item, "EnableOnDemand") == "true" || suppressed)
                {
                    continue;
                }
                XElement sub = root.Elements("Subreport").FirstOrDefault(s => (string)s.Attribute("name") == name);
                List<(string main, string child, string parameter)> links = item.Elements("List").Where(l => (string)l.Attribute("key") == "SubreportLinks")
                    .SelectMany(l => l.Elements("Item")).Select(i => (Value(i, "MainReportFieldName"), Value(i, "SubreportFieldName"), Value(i, "LinkedParameterName")))
                    .Where(l => l.Item1 != null && l.Item2 != null).ToList();
                if (sub == null || links.Count == 0)
                {
                    continue;
                }
                Dictionary<string, (string operation, FormulaNode value)> variables = Variables(sub);
                if (variables.Count > 0)
                {
                    AddSubreport(name, sub, links, variables, dataSources, dataSets);
                }
            }
        }

        /// <summary>The subreport's shared variables whose every assignment is one aggregate over its rows.</summary>
        Dictionary<string, (string operation, FormulaNode value)> Variables(XElement sub)
        {
            var found = new Dictionary<string, (string operation, FormulaNode value)>(StringComparer.OrdinalIgnoreCase);
            var rejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement formula in sub.Elements("Formulas").Elements("FormulaField"))
            {
                string text = Value(formula, "Text");
                if (string.IsNullOrWhiteSpace(text) || (Value(formula, "Syntax") ?? string.Empty).EndsWith("Basic", StringComparison.Ordinal))
                {
                    continue;
                }
                FormulaNode parsed;
                try
                {
                    parsed = CrystalFormulaParser.Parse(text);
                }
                catch (Exception)
                {
                    continue;
                }
                var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (FormulaNode statement in parsed is BlockNode block ? block.Statements : new[] { parsed })
                {
                    string variable;
                    FormulaNode assigned;
                    if (statement is VariableDeclarationNode declaration)
                    {
                        if (!string.Equals(declaration.Scope, "shared", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        shared.Add(declaration.Name);
                        if (declaration.InitialValue == null)
                        {
                            continue;
                        }
                        variable = declaration.Name;
                        assigned = declaration.InitialValue;
                    }
                    else if (statement is AssignmentNode assignment && assignment.Index == null && shared.Contains(assignment.Name))
                    {
                        variable = assignment.Name;
                        assigned = assignment.Value;
                    }
                    else
                    {
                        continue;
                    }
                    if (assigned is LiteralNode)
                    {
                        continue;   // a reset
                    }
                    (string operation, FormulaNode value)? aggregate = Aggregate(variable, assigned);
                    if (aggregate == null || (found.TryGetValue(variable, out var earlier) && earlier.operation != aggregate.Value.operation))
                    {
                        rejected.Add(variable);
                    }
                    else
                    {
                        found[variable] = aggregate.Value;
                        if (assigned is BinaryNode)
                        {
                            _accumulated.Add(variable);
                        }
                    }
                }
            }
            foreach (string variable in rejected)
            {
                found.Remove(variable);
            }
            return found;
        }

        // The summarized value is a database field or a formula of the subreport.
        static bool Summarizable(FormulaNode node) =>
            node is ReferenceNode reference && (reference.Kind == ReferenceKind.Database || reference.Kind == ReferenceKind.Formula);

        static (string operation, FormulaNode value)? Aggregate(string variable, FormulaNode assigned)
        {
            if (assigned is CallNode call && call.Arguments.Count == 1 && Operations.TryGetValue(call.Name, out string operation) && Summarizable(call.Arguments[0]))
            {
                return (operation, call.Arguments[0]);
            }
            if (assigned is BinaryNode sum && sum.Operator == "+")
            {
                FormulaNode other = sum.Left is IdentifierNode left && string.Equals(left.Name, variable, StringComparison.OrdinalIgnoreCase) ? sum.Right
                    : sum.Right is IdentifierNode right && string.Equals(right.Name, variable, StringComparison.OrdinalIgnoreCase) ? sum.Left : null;
                if (other is CallNode added && added.Arguments.Count >= 1 && Operations.TryGetValue(added.Name, out string addedOperation) &&
                    (addedOperation == "Sum" || addedOperation == "Count") && Summarizable(added.Arguments[0]))
                {
                    return (addedOperation, added.Arguments[0]);
                }
                if (Summarizable(other))
                {
                    return ("Sum", other);
                }
            }
            return null;
        }

        void AddSubreport(string name, XElement sub, List<(string main, string child, string parameter)> links, Dictionary<string, (string operation, FormulaNode value)> variables,
                          XElement dataSources, XElement dataSets)
        {
            // The subreport's data set, built as its own conversion builds it (a throwaway ledger: the real one is the subreport's own mapping).
            var ledger = new Ledger();
            var context = new FormulaContext();
            var child = new MapContext { Ledger = ledger, Report = new CNode(sub, ledger), ReportName = name, IsSubreport = true, Formulas = new FormulaService(context, null) };
            foreach (XElement formula in sub.Elements("Formulas").Elements("FormulaField"))
            {
                context.WithFormula(Value(formula, "Name") ?? (string)formula.Attribute("name"), Value(formula, "Text") ?? string.Empty,
                    FormulaContext.ToFormulaType(Value(formula, "Type")), (Value(formula, "Syntax") ?? string.Empty).EndsWith("Basic", StringComparison.Ordinal));
            }
            var data = new DataMapper(child);
            if (!data.Build())
            {
                return;
            }
            child.Formulas.DataSetName = child.DataSetName;
            XElement dataSet = data.DataSets.Element(R.Ns + "DataSet");
            if (dataSet?.Element(R.Ns + "Query")?.Element(R.Ns + "QueryParameters") != null)
            {
                return;   // a command or procedure with parameters of the subreport's own
            }
            // The link is part of the subreport's selection ({child field} = {?Pm-main field}): the copy holds every
            // linked row (LookupSet picks the current record's), so each link comparison is True; the rest still selects.
            string selection = sub.Element("RecordSelectionFormula")?.Value;
            foreach ((string main, string child, string parameter) link in links.Where(l => l.parameter != null))
            {
                selection = Regex.Replace(selection ?? string.Empty, @"\{[^{}]+\}\s*=\s*" + Regex.Escape(link.parameter), "True", RegexOptions.IgnoreCase);
            }
            if (!string.IsNullOrWhiteSpace(selection) && Regex.Replace(selection, @"\(|\)|\bTrue\b|\bAnd\b|\s", string.Empty, RegexOptions.IgnoreCase).Length > 0)
            {
                if (selection.Contains("{?"))
                {
                    return;   // the selection reads other parameters of the subreport
                }
                data.AddRecordSelection(selection);
                if (dataSet.Element(R.Ns + "Filters") == null)
                {
                    return;
                }
            }
            data.Finish();

            // Link keys: the main record's fields and the subreport rows' fields, as text (a number field may be Int32
            // on one side and Int64 on the other).
            var parentKeys = new List<string>();
            var childKeys = new List<string>();
            foreach ((string main, string sub, string parameter) link in links)
            {
                string parent = _main.Formulas.TryTranslate(link.main, FieldScopeMode.Row, null);
                string row = child.Formulas.TryTranslate(link.sub, FieldScopeMode.Row, null);
                if (parent == null || row == null)
                {
                    return;
                }
                parentKeys.Add("CStr(" + R.Body(parent) + ")");
                childKeys.Add("CStr(" + R.Body(row) + ")");
            }

            // The copy: its own name, and the main report's data source when it is the same connection.
            string copyName = _main.Names.Unique(RdlNames.Identifier("Sub_" + name, "Subreport_Data"), "Subreport_Data");
            XElement source = data.DataSources.Element(R.Ns + "DataSource");
            string connect = source?.Descendants(R.Ns + "ConnectString").FirstOrDefault()?.Value;
            XElement same = dataSources?.Elements(R.Ns + "DataSource").FirstOrDefault(d => d.Descendants(R.Ns + "ConnectString").FirstOrDefault()?.Value == connect);
            string sourceName;
            if (same != null)
            {
                sourceName = (string)same.Attribute("Name");
            }
            else
            {
                sourceName = _main.Names.Unique((string)source.Attribute("Name"), "DataSource1");
                source.SetAttributeValue("Name", sourceName);
                dataSources?.Add(new XElement(source));
            }
            var copy = new XElement(dataSet);
            copy.SetAttributeValue("Name", copyName);
            copy.Element(R.Ns + "Query").SetElementValue(R.Ns + "DataSourceName", sourceName);
            dataSets.Add(copy);

            string parentKey = string.Join(" & ChrW(1) & ", parentKeys), childKey = string.Join(" & ChrW(1) & ", childKeys);
            bool used = false;
            foreach (KeyValuePair<string, (string operation, FormulaNode value)> variable in variables)
            {
                string value = child.Formulas.TryTranslate("{" + ((ReferenceNode)variable.Value.value).Raw + "}", FieldScopeMode.Row, null);
                if (value == null)
                {
                    continue;
                }
                _values[variable.Key] = "Code.crLinked(" + R.Quote(variable.Value.operation) + ", LookupSet(" + parentKey + ", " + childKey + ", " + R.Body(value) + ", " + R.Quote(copyName) + "))";
                used = true;
            }
            if (used)
            {
                _main.Context.RegisterHelpers("crLinked", LinkedCode);
            }
        }

        static string Value(XElement owner, string key) =>
            owner?.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == key)?.Value;

        const string LinkedCode = @"    ' A summary of the values a subreport's rows give (LookupSet over the subreport's data set).
    Public Function crLinked(ByVal operation As String, ByVal values As Object()) As Object
        Dim seen As New System.Collections.Generic.Dictionary(Of Object, Boolean)()
        Dim count As Integer = 0
        Dim total As Double = 0
        Dim best As Object = Nothing
        If values Is Nothing Then values = New Object() {}
        For Each v As Object In values
            If v Is Nothing OrElse IsDBNull(v) Then Continue For
            count += 1
            seen(v) = True
            If operation = ""Sum"" OrElse operation = ""Avg"" Then total += CDbl(v)
            If operation = ""Max"" AndAlso (best Is Nothing OrElse CType(v, IComparable).CompareTo(best) > 0) Then best = v
            If operation = ""Min"" AndAlso (best Is Nothing OrElse CType(v, IComparable).CompareTo(best) < 0) Then best = v
        Next
        Select Case operation
            Case ""Sum""
                Return total
            Case ""Avg""
                Return If(count = 0, CObj(0), CObj(total / count))
            Case ""Count""
                Return count
            Case ""DistinctCount""
                Return seen.Count
            Case Else
                Return best
        End Select
    End Function
";
    }
}
