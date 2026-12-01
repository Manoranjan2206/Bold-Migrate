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
    /// <summary>
    /// Crystal areas and sections → RDL page header/footer, body rectangles (report header/footer) and one tablix whose row
    /// hierarchy is the Crystal group structure: each group is a row group, each group header/detail/footer section a row.
    /// </summary>
    internal sealed class LayoutMapper
    {
        readonly MapContext _ctx;
        readonly ItemMapper _items;
        readonly List<GroupInfo> _groups = new List<GroupInfo>();
        readonly List<SectionSlot> _slots = new List<SectionSlot>();
        readonly List<CNode> _recordSorts = new List<CNode>();

        /// <summary>Width (twips) of the drill-down toggle column at the data tablix's left, or 0 when it has none.</summary>
        public double ToggleColumn { get; private set; }

        public LayoutMapper(MapContext ctx)
        {
            _ctx = ctx;
            _items = new ItemMapper(ctx);
        }

        sealed class GroupInfo
        {
            public CNode Node;
            public string Name;
            public string Expression;
            public string SortExpression;
            public string DisplayName;   // the group name formula (what the group tree and GroupName show), or null
            public List<XElement> Sorts;  // the group's sort expressions when it is sorted by a summary (TopN, BottomN, sort all), or null
            public XElement TopFilter;    // a TopN/BottomN (TopPercent/BottomPercent) group filter when the other groups are discarded
            public string Direction = "Ascending";
            // How the groups are ranked when a page holds N of them (see GroupPages), when sorted by a summary: the
            // value ranked (before the "others" group), the summarized field, the aggregate, the direction, and the
            // top/bottom N (a percentage when RankPercent; -1: all groups).
            public string RankValue;
            public string RankKeys;
            public string RankOperation;
            public bool RankDescending;
            public int RankCount = -1;
            public bool RankPercent;
            public bool DiscardOthers;
            public CNode HeaderArea;
            public CNode FooterArea;
            public List<SectionSlot> Headers = new List<SectionSlot>();
            public List<SectionSlot> Footers = new List<SectionSlot>();
        }

        static readonly Dictionary<string, string> DateIntervals = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Daily"] = "daily", ["Weekly"] = "weekly", ["BiWeekly"] = "biweekly", ["SemiMonthly"] = "semimonthly",
            ["Monthly"] = "monthly", ["Quarterly"] = "quarterly", ["SemiAnnually"] = "semiannually", ["Annually"] = "annually",
            ["BySecond"] = "by second", ["ByMinute"] = "by minute", ["ByHour"] = "by hour", ["ByAMPM"] = "by am/pm",
        };

        // ----- Groups and sorts (registered before any item is translated) ------------------------------------------------

        /// <summary>Registers the Crystal groups (RDL group names and value expressions) in the formula context.</summary>
        public void RegisterGroups()
        {
            List<CNode> sorts = _ctx.Report.ListOf("Sorts", "Sort").ToList();
            int index = 0;
            foreach (CNode group in _ctx.Report.ListOf("Groups", "Group"))
            {
                index++;
                string condition = group.Peek("ConditionField/FormulaForm");
                string conditionName = group.Peek("ConditionField/Name") ?? condition;
                string name = _ctx.Names.Unique(RdlNames.Identifier((conditionName ?? string.Empty).Trim('{', '}', '@', '?', '#'), "Group" + index), "Group" + index);
                var info = new GroupInfo { Node = group, Name = name };
                string value = _ctx.Formulas.Translate(condition, FieldScopeMode.Row, "group " + name);
                if (value == null)
                {
                    group.None("ConditionField/FormulaForm", "group field not translated: " + _ctx.Formulas.LastError);
                    value = "=1";
                }
                else
                {
                    group.Take("ConditionField/FormulaForm", "Group/GroupExpressions/GroupExpression", value);
                }
                group.RecordObject("ConditionField", MapStatus.Mapped, "Group/GroupExpressions", "group field definition");

                string body = R.Body(value);
                string sortBody = body;
                string key = condition;

                // Date grouping: the group is the period the date falls in.
                string dateCondition = group.Peek("Options/DateCondition");
                if (dateCondition != null)
                {
                    string interval = dateCondition.Replace("crDateCondition", string.Empty);
                    (string expression, bool exact) = DatePeriod(interval, body);
                    body = expression;
                    sortBody = expression;
                    if (DateIntervals.TryGetValue(interval, out string keyword))
                    {
                        key = condition + "|" + keyword;
                    }
                    if (condition != null)
                    {
                        if (!_ctx.GroupPeriods.TryGetValue(condition, out var periods))
                        {
                            _ctx.GroupPeriods[condition] = periods = new List<(string keyword, string expression)>();
                        }
                        periods.Add((keyword ?? interval.ToLowerInvariant(), "=" + expression));
                    }
                    if (exact)
                    {
                        group.Take("Options/DateCondition", "Group/GroupExpressions", body);
                    }
                    else
                    {
                        group.Approx("Options/DateCondition", "Group/GroupExpressions", "period approximated: " + body);
                    }
                }

                // Specified order: named groups defined by conditions, in the given order.
                List<CNode> specified = group.Items("Options/SpecifiedValueFilters").ToList();
                if (specified.Count > 0)
                {
                    var cases = new List<string>();
                    var order = new List<string>();
                    int position = 0;
                    foreach (CNode named in specified)
                    {
                        position++;
                        string groupName = named.Take("Name", "Group/GroupExpressions (named group)");
                        string test = named.Peek("FreeEditingText");
                        string testExpression = _ctx.Formulas.Translate(test, FieldScopeMode.Row, "group " + name + " " + groupName);
                        if (testExpression == null)
                        {
                            named.Rest(MapStatus.NoEquivalent, null, "named group condition not translated: " + _ctx.Formulas.LastError);
                            continue;
                        }
                        named.Take("FreeEditingText", "Group/GroupExpressions", testExpression);
                        named.Rest(MapStatus.Mapped, "Group/GroupExpressions", "named group condition (same as FreeEditingText)");
                        cases.Add(R.Body(testExpression) + ", " + R.Quote(groupName));
                        order.Add(R.Body(testExpression) + ", " + position.ToString(CultureInfo.InvariantCulture));
                    }
                    string unspecified = (group.Take("Options/UnspecifiedValuesType", "Group/GroupExpressions (other values)") ?? string.Empty).Replace("crUnspecifiedValuesType", string.Empty);
                    string othersName = group.Take("Options/UnspecifiedValuesName", "Group/GroupExpressions (other values)") ?? "Others";
                    string others;
                    switch (unspecified)
                    {
                        case "DiscardValues":
                            others = "Nothing";
                            info.DiscardOthers = true;
                            break;
                        case "LeaveInOwnGroups":
                            others = "CStr(" + body + ")";
                            break;
                        default:
                            others = R.Quote(othersName);
                            break;
                    }
                    body = "Switch(" + string.Join(", ", cases) + ", True, " + others + ")";
                    sortBody = "Switch(" + string.Join(", ", order) + ", True, " + (specified.Count + 1).ToString(CultureInfo.InvariantCulture) + ")";
                }
                group.RecordObject("Options", MapStatus.Mapped, "Group", "group options");

                info.Expression = "=" + body;
                info.SortExpression = "=" + sortBody;

                // The sort for this group is the Sort entry on the same field.
                CNode sort = sorts.FirstOrDefault(s => string.Equals(s.Peek("SortField/FormulaForm"), condition, StringComparison.OrdinalIgnoreCase));
                if (sort != null)
                {
                    sorts.Remove(sort);
                    string direction = (sort.Peek("Direction") ?? string.Empty).Replace("crSortDirection", string.Empty);
                    switch (direction)
                    {
                        case "DescendingOrder":
                            info.Direction = "Descending";
                            sort.Take("Direction", "TablixMember/SortExpressions/SortExpression/Direction", "Descending");
                            break;
                        case "SpecifiedOrder":
                        case "AscendingOrder":
                            sort.Take("Direction", "TablixMember/SortExpressions/SortExpression/Direction", "Ascending");
                            break;
                        case "NoSortOrder":
                        case "OriginalOrder":
                            info.SortExpression = null;
                            sort.Take("Direction", "TablixMember/SortExpressions", "no sort: groups in data order");
                            break;
                        default:
                            sort.Approx("Direction", "TablixMember/SortExpressions", direction + " sorted ascending");
                            break;
                    }
                    sort.Rest(MapStatus.Mapped, "TablixMember/SortExpressions/SortExpression/Value", info.SortExpression);
                }

                // A sort on a summary of this group (TopN, BottomN, or all groups by the summary) orders the group itself.
                CNode summarySort = sorts.FirstOrDefault(s => string.Equals(SummarySortGroup(s.Peek("SortField/FormulaForm")), condition, StringComparison.OrdinalIgnoreCase));
                if (summarySort != null)
                {
                    sorts.Remove(summarySort);
                    string ranked = SummarySort(info, summarySort, body, _groups.Select(g => R.Body(g.Expression)).ToList());
                    if (ranked != null)
                    {
                        body = ranked;
                        info.Expression = "=" + body;
                        _ctx.Context.WithGroupDisplayName(name, body);
                    }
                    _ctx.GroupOrders[condition] = (info.Expression, info.Sorts);
                }

                _ctx.Context.WithGroup(key, name, body);
                if (key != condition)
                {
                    _ctx.Context.WithGroup(condition, name, body);
                }
                // GroupName shows the group's own name formula when it has one (Customize Group Name Field), else its value.
                string nameFormula = group.Peek("Options/ConditionFormulas/crGroupName/Text");
                if (!string.IsNullOrWhiteSpace(nameFormula))
                {
                    string translated = _ctx.Formulas.Translate(nameFormula, FieldScopeMode.Row, "group " + name + " name");
                    if (translated != null)
                    {
                        _ctx.Context.WithGroupDisplayName(name, R.Body(translated));
                        info.DisplayName = translated;
                    }
                }
                group.Rest(MapStatus.Mapped, "Group", "group definition");
                _groups.Add(info);
            }
            _recordSorts.AddRange(sorts);

            // Crystal's record order (for Next): the groups, then the record sorts. Named groups (specified order) and
            // groups or sorts on anything but a database field cannot be written in the query.
            var recordOrder = new List<(string field, string interval, bool descending)>();
            bool known = true;
            foreach (GroupInfo g in _groups)
            {
                known &= !g.Node.Items("Options/SpecifiedValueFilters").Any() && g.SortExpression != null && g.Sorts == null;
                recordOrder.Add((g.Node.Peek("ConditionField/FormulaForm"), g.Node.Peek("Options/DateCondition"), g.Direction == "Descending"));
            }
            foreach (CNode s in _recordSorts)
            {
                string direction = s.Peek("Direction") ?? string.Empty;
                known &= direction.EndsWith("AscendingOrder", StringComparison.Ordinal) || direction.EndsWith("DescendingOrder", StringComparison.Ordinal);
                recordOrder.Add((s.Peek("SortField/FormulaForm"), null, direction.EndsWith("DescendingOrder", StringComparison.Ordinal)));
            }
            if (known)
            {
                _ctx.Data?.SetRecordOrder(recordOrder);
            }

            if (_groups.Count > 0)
            {
                // Crystal numbers the innermost group's instances, so the key is every group's value together: the same
                // inner value under two outer groups is two groups.
                _ctx.InnermostGroupValue = _groups.Count == 1 ? R.Body(_groups[0].Expression)
                    : string.Join(" & Chr(1) & ", _groups.Select(g => "CStr(" + R.Body(g.Expression) + ")"));
                _ctx.Context.InnermostGroupValue = _ctx.InnermostGroupValue;
            }
        }

        static readonly Dictionary<string, string> SummaryAggregates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sum"] = "Sum", ["count"] = "Count", ["maximum"] = "Max", ["minimum"] = "Min", ["average"] = "Avg", ["distinctcount"] = "CountDistinct",
        };

        // The group field of a summary sort field (Sum ({x}, {group})), or null.
        static string SummarySortGroup(string formulaForm)
        {
            try
            {
                return CrystalFormulaParser.Parse(formulaForm ?? string.Empty) is CallNode call && call.Arguments.Count >= 2 &&
                       SummaryAggregates.ContainsKey(call.Name) && call.Arguments[1] is ReferenceNode group
                    ? "{" + group.Raw + "}" : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// A group sorted by one of its summaries: all groups by the summary, or the top/bottom N (or N percent of the
        /// groups). Discarded other groups are a TopN/BottomN (TopPercent/BottomPercent) group filter; kept ones become
        /// one group with Crystal's "others" name: the group value is the value when it is among the N of its parent
        /// group (report code over LookupSet ranks the groups), else that name, and the others group sorts last. Returns
        /// the new group value expression (without '='), or null when the group keeps its own.
        /// </summary>
        string SummarySort(GroupInfo info, CNode sort, string body, List<string> outerGroups)
        {
            var call = (CallNode)CrystalFormulaParser.Parse(sort.Peek("SortField/FormulaForm"));
            string aggregate = SummaryAggregates[call.Name];
            string field = call.Arguments[0] is ReferenceNode reference ? _ctx.Formulas.Translate("{" + reference.Raw + "}", FieldScopeMode.Row, "group sort") : null;
            if (field == null)
            {
                sort.Rest(MapStatus.NoEquivalent, null, "summary sort field not translated: " + _ctx.Formulas.LastError);
                return null;
            }
            string summary = aggregate + "(" + R.Body(field) + ")";
            string direction = (sort.Peek("Direction") ?? string.Empty).Replace("crSortDirection", string.Empty);
            bool top = direction.StartsWith("TopN", StringComparison.Ordinal), bottom = direction.StartsWith("BottomN", StringComparison.Ordinal);
            bool descending = top || direction == "DescendingOrder";
            XElement bySummary = R.E("SortExpression", R.E("Value", "=" + summary), descending ? R.E("Direction", "Descending") : null);
            sort.Take("SortField/FormulaForm", "TablixMember/SortExpressions/SortExpression/Value", "=" + summary);
            info.RankValue = body;
            info.RankKeys = R.Body(field);
            info.RankOperation = aggregate;
            info.RankDescending = descending;
            if (!top && !bottom)
            {
                info.Sorts = new List<XElement> { bySummary };
                sort.Take("Direction", "TablixMember/SortExpressions/SortExpression/Direction", descending ? "Descending" : "Ascending");
                sort.Rest(MapStatus.Mapped, "TablixMember/SortExpressions", "groups sorted by their summary");
                return null;
            }
            // Top/Bottom N percentage (crSortDirectionTopNPercentage/BottomNPercentage): RAS's TopNSort has no number but
            // NIndividualGroups, which then holds the percentage.
            bool percent = direction.EndsWith("Percentage", StringComparison.Ordinal);
            int n = (int)(sort.PeekNumber("NIndividualGroups") ?? 5);
            string count = n.ToString(CultureInfo.InvariantCulture);
            string which = (top ? "largest" : "smallest") + " groups";
            string groups = percent ? "the " + count + " percent " + which : "the " + count + " " + which;
            info.RankCount = n;
            info.RankPercent = percent;
            if (percent)
            {
                sort.Approx("NIndividualGroups", "Group/Filters/Filter/FilterValues (TopPercent/BottomPercent value)", "the percentage of the groups; " + PercentRounding);
            }
            else
            {
                sort.Take("NIndividualGroups", "Group/Filters (TopN count)");
            }
            sort.Take("Direction", "TablixMember/SortExpressions + Group", percent ? (top ? "TopPercent: largest summary first" : "BottomPercent: smallest summary first")
                                                                                  : (top ? "TopN: largest summary first" : "BottomN: smallest summary first"));
            if (sort.PeekBool("WithTies"))
            {
                sort.Approx("WithTies", "Group", "groups tied with the last of the N are not added");
            }
            else
            {
                sort.Take("WithTies", "Group", "no ties");
            }
            if (sort.TakeBool("DiscardOthers", "Group/Filters"))
            {
                info.TopFilter = R.E("Filter", R.E("FilterExpression", "=" + summary),
                    R.E("Operator", top ? (percent ? "TopPercent" : "TopN") : (percent ? "BottomPercent" : "BottomN")),
                    R.E("FilterValues", R.E("FilterValue", new XAttribute("DataType", "Integer"), count)));
                info.Sorts = new List<XElement> { bySummary };
                sort.NotApplicable("NotInTopBottomName", "the other groups are discarded");
                sort.Rest(percent ? MapStatus.Approximated : MapStatus.Mapped, percent ? "Group/Filters (TopPercent/BottomPercent)" : "Group/Filters (TopN/BottomN)",
                    groups + (percent ? "; " + PercentRounding : string.Empty));
                return null;
            }
            string others = sort.Take("NotInTopBottomName", "Group/GroupExpressions (the others group)") ?? "Others";
            string parent = outerGroups.Count == 0 ? "\"\"" : string.Join(" & ChrW(1) & ", outerGroups.Select(g => "CStr(" + g + ")"));
            string member = "Code.crTopGroup(" + parent + ", LookupSet(" + parent + ", " + parent + ", CStr(" + body + "), " + R.Quote(_ctx.DataSetName) + "), " +
                            "LookupSet(" + parent + ", " + parent + ", " + R.Body(field) + ", " + R.Quote(_ctx.DataSetName) + "), CStr(" + body + "), " +
                            count + ", " + (top ? "True" : "False") + ", " + R.Quote(aggregate) + (percent ? ", True" : string.Empty) + ")";
            info.Sorts = new List<XElement> { R.E("SortExpression", R.E("Value", "=IIf(" + member + ", 0, 1)")), bySummary };
            _ctx.Context.RegisterHelpers("crTopGroup", TopGroupCode);
            sort.Rest(percent ? MapStatus.Approximated : MapStatus.Mapped, "Group/GroupExpressions + SortExpressions",
                groups + ", the rest in one group named " + others + (percent ? "; " + PercentRounding : string.Empty));
            return "IIf(" + member + ", CStr(" + body + "), " + R.Quote(others) + ")";
        }

        // A top/bottom percentage keeps that percentage of the parent group's groups (of their number, not of the summary's
        // total). A fractional number of groups is rounded up - at least one group when the percentage is above 0 - by
        // crTopGroup and crGroupRank: (percent * groups + 99) \ 100 in integers, which is Ceiling(percent * groups / 100)
        // without floating-point error. RDL's TopPercent/BottomPercent filter rounds by the renderer's own rule. Crystal's
        // rounding has not been measured against its runtime, hence Approximated.
        const string PercentRounding = "a fractional number of groups is rounded up (Crystal's own rounding not confirmed)";

        const string TopGroupCode = @"    Private crTopCache As New System.Collections.Generic.Dictionary(Of String, System.Collections.Generic.Dictionary(Of String, Boolean))

    ' Whether the current group value is among the n largest (top) or smallest groups of its parent group, by a summary.
    ' With percent, n is a percentage of the groups, rounded up: (n * groups + 99) \ 100.
    Public Function crTopGroup(ByVal parent As String, ByVal groups As Object(), ByVal values As Object(), ByVal current As String, ByVal n As Integer, ByVal top As Boolean, ByVal operation As String, Optional ByVal percent As Boolean = False) As Boolean
        Dim key As String = parent & ChrW(2) & CStr(n) & ChrW(2) & CStr(top) & ChrW(2) & operation & ChrW(2) & CStr(groups.Length) & ChrW(2) & CStr(percent)
        Dim members As System.Collections.Generic.Dictionary(Of String, Boolean) = Nothing
        If Not crTopCache.TryGetValue(key, members) Then
            Dim totals As New System.Collections.Generic.Dictionary(Of String, Double)()
            Dim counts As New System.Collections.Generic.Dictionary(Of String, Integer)()
            Dim distinct As New System.Collections.Generic.Dictionary(Of String, System.Collections.Generic.Dictionary(Of Object, Boolean))()
            For i As Integer = 0 To groups.Length - 1
                Dim g As String = CStr(groups(i))
                If Not totals.ContainsKey(g) Then
                    totals(g) = If(operation = ""Max"", Double.MinValue, If(operation = ""Min"", Double.MaxValue, 0))
                    counts(g) = 0
                    distinct(g) = New System.Collections.Generic.Dictionary(Of Object, Boolean)()
                End If
                Dim v As Object = values(i)
                If v Is Nothing OrElse IsDBNull(v) Then Continue For
                counts(g) = counts(g) + 1
                distinct(g)(v) = True
                If operation = ""Sum"" OrElse operation = ""Avg"" Then totals(g) = totals(g) + CDbl(v)
                If operation = ""Max"" AndAlso CDbl(v) > totals(g) Then totals(g) = CDbl(v)
                If operation = ""Min"" AndAlso CDbl(v) < totals(g) Then totals(g) = CDbl(v)
            Next
            Dim names(totals.Count - 1) As String
            totals.Keys.CopyTo(names, 0)
            Dim scores(names.Length - 1) As Double
            For i As Integer = 0 To names.Length - 1
                Select Case operation
                    Case ""Count""
                        scores(i) = counts(names(i))
                    Case ""CountDistinct""
                        scores(i) = distinct(names(i)).Count
                    Case ""Avg""
                        scores(i) = If(counts(names(i)) = 0, 0, totals(names(i)) / counts(names(i)))
                    Case Else
                        scores(i) = totals(names(i))
                End Select
            Next
            Array.Sort(scores, names)
            members = New System.Collections.Generic.Dictionary(Of String, Boolean)()
            Dim kept As Integer = If(percent, (n * names.Length + 99) \ 100, n)
            For i As Integer = 0 To Math.Min(kept, names.Length) - 1
                members(names(If(top, names.Length - 1 - i, i))) = True
            Next
            crTopCache(key) = members
        End If
        Return members.ContainsKey(current)
    End Function
";

        const string GroupRankCode = @"    Private crRankCache As New System.Collections.Generic.Dictionary(Of String, System.Collections.Generic.Dictionary(Of String, Integer))

    ' The place (from 1) of the current group among the groups of its parent group, in the group's sort order: by each
    ' group's first sort key (operation """"), in data order (""None""), or by a summary of its values (Sum, Count, ...;
    ' ordered as crTopGroup orders them). With n >= 0 only the first n groups (n percent of them, rounded up, when
    ' percent) keep their place; the others are one place after them (others) or place 0 (discarded). A group without
    ' a value is place 0 when skipNothing (its group is discarded).
    Public Function crGroupRank(ByVal name As String, ByVal parent As String, ByVal groups As Object(), ByVal keys As Object(), ByVal current As Object, ByVal operation As String, ByVal descending As Boolean, ByVal n As Integer, ByVal percent As Boolean, ByVal others As Boolean, ByVal skipNothing As Boolean) As Integer
        If skipNothing AndAlso (current Is Nothing OrElse IsDBNull(current)) Then Return 0
        Dim cacheKey As String = name & ChrW(2) & parent & ChrW(2) & CStr(groups.Length)
        Dim ranks As System.Collections.Generic.Dictionary(Of String, Integer) = Nothing
        If Not crRankCache.TryGetValue(cacheKey, ranks) Then
            Dim names As New System.Collections.Generic.List(Of String)()
            Dim firstKeys As New System.Collections.Generic.Dictionary(Of String, Object)()
            Dim totals As New System.Collections.Generic.Dictionary(Of String, Double)()
            Dim counts As New System.Collections.Generic.Dictionary(Of String, Integer)()
            Dim distinct As New System.Collections.Generic.Dictionary(Of String, System.Collections.Generic.Dictionary(Of Object, Boolean))()
            Dim summary As Boolean = operation <> """" AndAlso operation <> ""None""
            For i As Integer = 0 To groups.Length - 1
                If skipNothing AndAlso (groups(i) Is Nothing OrElse IsDBNull(groups(i))) Then Continue For
                Dim g As String = crRankName(groups(i))
                If Not firstKeys.ContainsKey(g) Then
                    names.Add(g)
                    firstKeys(g) = keys(i)
                    totals(g) = If(operation = ""Max"", Double.MinValue, If(operation = ""Min"", Double.MaxValue, 0))
                    counts(g) = 0
                    distinct(g) = New System.Collections.Generic.Dictionary(Of Object, Boolean)()
                End If
                Dim v As Object = keys(i)
                If Not summary OrElse v Is Nothing OrElse IsDBNull(v) Then Continue For
                counts(g) = counts(g) + 1
                distinct(g)(v) = True
                If operation = ""Sum"" OrElse operation = ""Avg"" Then totals(g) = totals(g) + CDbl(v)
                If operation = ""Max"" AndAlso CDbl(v) > totals(g) Then totals(g) = CDbl(v)
                If operation = ""Min"" AndAlso CDbl(v) < totals(g) Then totals(g) = CDbl(v)
            Next
            Dim ordered As New System.Collections.Generic.List(Of String)()
            If summary Then
                Dim sorted As String() = names.ToArray()
                Dim scores(sorted.Length - 1) As Double
                For i As Integer = 0 To sorted.Length - 1
                    Select Case operation
                        Case ""Count""
                            scores(i) = counts(sorted(i))
                        Case ""CountDistinct""
                            scores(i) = distinct(sorted(i)).Count
                        Case ""Avg""
                            scores(i) = If(counts(sorted(i)) = 0, 0, totals(sorted(i)) / counts(sorted(i)))
                        Case Else
                            scores(i) = totals(sorted(i))
                    End Select
                Next
                Array.Sort(scores, sorted)
                For i As Integer = 0 To sorted.Length - 1
                    ordered.Add(sorted(If(descending, sorted.Length - 1 - i, i)))
                Next
            ElseIf operation = ""None"" Then
                ordered.AddRange(names)
            Else
                ' A stable insertion: groups with the same sort key keep their order in the data.
                For Each g As String In names
                    Dim at As Integer = ordered.Count
                    While at > 0 AndAlso crRankCompare(firstKeys(ordered(at - 1)), firstKeys(g), descending) > 0
                        at = at - 1
                    End While
                    ordered.Insert(at, g)
                Next
            End If
            Dim kept As Integer = ordered.Count
            If n >= 0 Then kept = Math.Min(ordered.Count, If(percent, (n * ordered.Count + 99) \ 100, n))
            ranks = New System.Collections.Generic.Dictionary(Of String, Integer)()
            For i As Integer = 0 To ordered.Count - 1
                ranks(ordered(i)) = If(i < kept, i + 1, If(others, kept + 1, 0))
            Next
            crRankCache(cacheKey) = ranks
        End If
        Dim rank As Integer = 0
        ranks.TryGetValue(crRankName(current), rank)
        Return rank
    End Function

    Private Function crRankName(ByVal value As Object) As String
        If value Is Nothing OrElse IsDBNull(value) Then Return ChrW(0)
        Return CStr(value)
    End Function

    ' Compares two sort keys as the group sort does: no value first, then numbers, dates and text by their kind.
    Private Function crRankCompare(ByVal a As Object, ByVal b As Object, ByVal descending As Boolean) As Integer
        Dim result As Integer
        Dim aNull As Boolean = a Is Nothing OrElse IsDBNull(a)
        Dim bNull As Boolean = b Is Nothing OrElse IsDBNull(b)
        If aNull OrElse bNull Then
            result = If(aNull, If(bNull, 0, -1), 1)
        ElseIf TypeOf a Is String OrElse TypeOf b Is String Then
            result = String.Compare(CStr(a), CStr(b), StringComparison.CurrentCultureIgnoreCase)
        ElseIf TypeOf a Is Boolean AndAlso TypeOf b Is Boolean Then
            result = CBool(a).CompareTo(CBool(b))
        ElseIf TypeOf a Is Date AndAlso TypeOf b Is Date Then
            result = Date.Compare(CDate(a), CDate(b))
        ElseIf IsNumeric(a) AndAlso IsNumeric(b) Then
            result = CDbl(a).CompareTo(CDbl(b))
        Else
            result = String.Compare(CStr(a), CStr(b), StringComparison.CurrentCultureIgnoreCase)
        End If
        Return If(descending, -result, result)
    End Function
";

        internal static (string expression, bool exact) DatePeriod(string interval, string value)
        {
            string v = "CDate(" + value + ")";
            switch (interval)
            {
                case "Daily": return (v + ".Date", true);
                case "Weekly": return ("DateAdd(\"d\", 1 - Weekday(" + v + "), " + v + ".Date)", true);
                case "BiWeekly": return ("DateAdd(\"d\", -((DateDiff(\"d\", DateSerial(Year(" + v + "), 1, 1), " + v + ".Date)) Mod 14), " + v + ".Date)", false);
                case "SemiMonthly": return ("DateSerial(Year(" + v + "), Month(" + v + "), IIf(Day(" + v + ") <= 15, 1, 16))", true);
                case "Monthly": return ("DateSerial(Year(" + v + "), Month(" + v + "), 1)", true);
                case "Quarterly": return ("DateSerial(Year(" + v + "), (DatePart(\"q\", " + v + ") - 1) * 3 + 1, 1)", true);
                case "SemiAnnually": return ("DateSerial(Year(" + v + "), IIf(Month(" + v + ") <= 6, 1, 7), 1)", true);
                case "Annually": return ("DateSerial(Year(" + v + "), 1, 1)", true);
                case "BySecond": return (v + ".AddMilliseconds(-" + v + ".Millisecond)", true);
                case "ByMinute": return (v + ".Date.AddHours(" + v + ".Hour).AddMinutes(" + v + ".Minute)", true);
                case "ByHour": return (v + ".Date.AddHours(" + v + ".Hour)", true);
                case "ByAMPM": return (v + ".Date.AddHours(IIf(" + v + ".Hour < 12, 0, 12))", true);
                default: return (value, false);
            }
        }

        // ----- Sections -----------------------------------------------------------------------------------------------

        static string AreaKind(string kind) => (kind ?? string.Empty).Replace("crAreaSectionKind", string.Empty);

        /// <summary>Creates a slot per section, matches group areas to groups, then maps every report item into its slot.</summary>
        public void MapSections()
        {
            var headerAreas = new List<CNode>();
            var footerAreas = new List<CNode>();
            int bodyOrder = 0;
            foreach (CNode area in _ctx.Report.ListOf("ReportItems", "Area"))
            {
                string kind = AreaKind(area.Kind);
                if (kind == "GroupHeader")
                {
                    headerAreas.Add(area);
                }
                else if (kind == "GroupFooter")
                {
                    footerAreas.Add(area);
                }
                foreach (CNode section in area.Children("Section"))
                {
                    var slot = new SectionSlot
                    {
                        Section = section,
                        Area = area,
                        AreaKind = kind,
                        Height = section.PeekNumber("Height") ?? 0,
                        Width = section.PeekNumber("Width") ?? 0,
                        Scope = Scope(kind),
                    };
                    if (kind != "PageHeader" && kind != "PageFooter")
                    {
                        slot.BodyOrder = bodyOrder++;
                    }
                    _slots.Add(slot);
                }
            }

            // Group header areas are in group order; footer areas are innermost first.
            footerAreas.Reverse();
            for (int i = 0; i < _groups.Count; i++)
            {
                GroupInfo g = _groups[i];
                g.HeaderArea = headerAreas.ElementAtOrDefault(i);
                g.FooterArea = footerAreas.ElementAtOrDefault(i);
                g.Headers = _slots.Where(s => g.HeaderArea != null && s.Area.Element == g.HeaderArea.Element).ToList();
                g.Footers = _slots.Where(s => g.FooterArea != null && s.Area.Element == g.FooterArea.Element).ToList();
            }

            List<SectionSlot> body = _slots.Where(s => s.BodyOrder >= 0).OrderBy(s => s.BodyOrder).ToList();
            _ctx.Slots = _slots;
            foreach (SectionSlot slot in _slots)
            {
                foreach (CNode item in slot.Section.Children("ReportItem"))
                {
                    _items.Map(item, slot, body);
                }
            }
        }

        FieldScopeMode Scope(string areaKind)
        {
            if (_ctx.DataSetName == null)
            {
                return FieldScopeMode.FirstRecord;
            }
            switch (areaKind)
            {
                case "GroupHeader":
                case "Detail":
                    return FieldScopeMode.Row;
                case "GroupFooter":
                    return FieldScopeMode.GroupLast;
                case "PageFooter":
                case "ReportFooter":
                    return FieldScopeMode.LastRecord;
                default:
                    return FieldScopeMode.FirstRecord;
            }
        }

        // ----- Section and area properties -------------------------------------------------------------------------------

        sealed class SectionFormat
        {
            public string Hidden;
            public bool BreakBefore;
            public bool BreakAfter;
            public string BreakBeforeCondition;
            public string BreakAfterCondition;
            public bool ResetPageNumber;
            public bool KeepTogether = true;
        }

        /// <summary>Reads a section's own format: suppression, colour, page breaks; records each property.</summary>
        SectionFormat ReadSection(SectionSlot slot, XElement rectangleStyle)
        {
            CNode s = slot.Section;
            var format = new SectionFormat();
            s.Take("Name", "Rectangle/@Name");
            s.Take("Kind", "section placement");
            s.Take("SectionCode", "section placement");
            s.Take("Height", "TablixRow/Height or Rectangle/Height");
            s.Take("Width", "Rectangle/Width");

            if (s.TakeBool("Format/EnableSuppress", "Visibility/Hidden"))
            {
                format.Hidden = "true";
            }
            Styles.Set(rectangleStyle, "BackgroundColor", R.Color(s.Take("Format/BackgroundColor", "Rectangle/Style/BackgroundColor")));
            format.KeepTogether = s.TakeBool("Format/EnableKeepTogether", "Rectangle/KeepTogether", true);
            format.BreakBefore = s.PeekBool("Format/EnableNewPageBefore");
            format.BreakAfter = s.PeekBool("Format/EnableNewPageAfter");
            format.ResetPageNumber = s.PeekBool("Format/EnableResetPageNumberAfter");
            AtBottom(s, "section");
            if (s.PeekBool("Format/EnableUnderlaySection"))
            {
                s.Approx("Format/EnableUnderlaySection", "Rectangle (section)", "printed above the following sections: Crystal prints it beneath them, and RDL rows cannot overlap");
            }
            else
            {
                s.Take("Format/EnableUnderlaySection", "RDL default (off)");
            }
            string orientation = s.Peek("Format/PageOrientation") ?? string.Empty;
            if (orientation.EndsWith("Default", StringComparison.Ordinal))
            {
                s.Take("Format/PageOrientation", "Page", "same as the report");
            }
            else
            {
                s.None("Format/PageOrientation", "RDL uses one page orientation for the whole report");
            }
            s.NotApplicable("Format/CssClass", "HTML viewer class");

            if (s.PeekBool("Format/EnableSuppressIfBlank"))
            {
                string blank = BlankTest(slot);
                if (blank != null)
                {
                    format.Hidden = Or(format.Hidden, blank);
                    s.Approx("Format/EnableSuppressIfBlank", "Visibility/Hidden", "hidden when the section's fields are all empty");
                }
                else
                {
                    s.Take("Format/EnableSuppressIfBlank", "Visibility/Hidden", "the section has fixed text, so it is never blank");
                }
            }
            else
            {
                s.Take("Format/EnableSuppressIfBlank", "Visibility/Hidden");
            }

            ReadConditions(s, "Format/ConditionFormulas", slot, format, rectangleStyle, "section");
            return format;
        }

        /// <summary>Hidden when every field textbox of the section is blank; null when the section has fixed content.</summary>
        static string BlankTest(SectionSlot slot)
        {
            var values = new List<string>();
            foreach (XElement item in slot.Items)
            {
                if (item.Name.LocalName != "Textbox")
                {
                    return null;
                }
                foreach (XElement value in item.Descendants(R.Ns + "Value"))
                {
                    if (!R.IsExpression(value.Value))
                    {
                        if (value.Value.Length > 0)
                        {
                            return null;
                        }
                        continue;
                    }
                    values.Add("CStr(" + R.Body(value.Value) + ")");
                }
            }
            return values.Count == 0 ? "true" : "=Len(Trim(" + string.Join(" & ", values) + ")) = 0";
        }

        // "Print at bottom of page": the content is written, where the group ends rather than at the foot of the page.
        static void AtBottom(CNode node, string what)
        {
            const string Path = "Format/EnablePrintAtBottomOfPage";
            if (node.PeekBool(Path))
            {
                node.Approx(Path, "Rectangle (" + what + ")", "printed where it falls; Crystal moves the " + what + " down to the bottom of the page");
            }
            else
            {
                node.Take(Path, "RDL default (off)");
            }
        }

        static string Or(string a, string b)
        {
            if (a == null || a == "false") return b;
            if (b == null || b == "false") return a;
            if (a == "true" || b == "true") return "true";
            return "=(" + R.Body(a) + ") Or (" + R.Body(b) + ")";
        }

        void ReadConditions(CNode owner, string path, SectionSlot slot, SectionFormat format, XElement rectangleStyle, string what)
        {
            CNode conditions = owner.Obj(path);
            if (conditions == null)
            {
                return;
            }
            FieldScopeMode scope = slot?.Scope ?? FieldScopeMode.Row;
            foreach (XElement element in conditions.Element.Elements())
            {
                var formula = new CNode(element, owner.Ledger);
                string type = (string)element.Attribute("key") ?? string.Empty;
                string property = type.Substring(type.IndexOf("Type", StringComparison.Ordinal) + 4);
                string text = formula.Peek("Text");
                formula.NotApplicable("FormulaNullTreatment", "null treatment");
                formula.NotApplicable("Syntax", "Crystal syntax, translated to VB");
                if (FormulaService.IsBlank(text))
                {
                    formula.NotApplicable("Text", "empty condition formula");
                    continue;
                }
                string where = what + " " + (owner.Name ?? string.Empty) + " " + property;
                switch (property)
                {
                    case "EnableSuppress":
                    {
                        string e = _ctx.Formulas.TranslateCondition(text, scope, where, "False");
                        Record(formula, e, "Visibility/Hidden");
                        if (e != null)
                        {
                            format.Hidden = format.Hidden == "true" ? e : Or(format.Hidden, e);
                        }
                        break;
                    }
                    case "BackgroundColor":
                    {
                        string e = _ctx.Formulas.TranslateCondition(text, scope, where, R.Quote(Styles.Get(rectangleStyle, "BackgroundColor") ?? "Transparent"));
                        Record(formula, e, "Rectangle/Style/BackgroundColor");
                        if (e != null)
                        {
                            Styles.Set(rectangleStyle, "BackgroundColor", e);
                        }
                        break;
                    }
                    case "EnableNewPageBefore":
                    case "EnableNewPageAfter":
                    {
                        string e = _ctx.Formulas.TranslateCondition(text, scope, where, property == "EnableNewPageBefore" ? R.Bool(format.BreakBefore) : R.Bool(format.BreakAfter));
                        Record(formula, e, "PageBreak/Disabled");
                        if (e != null)
                        {
                            if (property == "EnableNewPageBefore")
                            {
                                format.BreakBefore = true;
                                format.BreakBeforeCondition = e;
                            }
                            else
                            {
                                format.BreakAfter = true;
                                format.BreakAfterCondition = e;
                            }
                        }
                        break;
                    }
                    default:
                        formula.None("Text", "RDL sets " + property + " of a section only as a fixed value, not by expression");
                        break;
                }
            }
        }

        void Record(CNode formula, string expression, string target)
        {
            if (expression == null)
            {
                formula.None("Text", "condition formula not translated: " + _ctx.Formulas.LastError);
            }
            else
            {
                formula.Take("Text", target, expression);
            }
        }

        /// <summary>Area-level format shared by its sections.</summary>
        sealed class AreaFormat
        {
            public string Hidden;
            public bool DrillDown;
            public SectionFormat Breaks = new SectionFormat();
            public bool KeepTogether;
            public bool KeepGroupTogether;
            public bool RepeatHeader;

            /// <summary>Crystal's "New Page After N visible records" of the details (0: none).</summary>
            public int RecordsPerPage;

            /// <summary>Crystal's "New Page After N visible groups" of a group header or footer area (0: none).</summary>
            public int GroupsPerPage;
        }

        readonly Dictionary<XElement, AreaFormat> _areaFormats = new Dictionary<XElement, AreaFormat>();

        AreaFormat ReadArea(CNode area)
        {
            if (_areaFormats.TryGetValue(area.Element, out AreaFormat cached))
            {
                return cached;
            }
            var format = new AreaFormat();
            string kind = AreaKind(area.Kind);
            area.Take("Name", "area");
            area.Take("Kind", "area placement");
            if (area.TakeBool("Format/EnableSuppress", "Visibility/Hidden"))
            {
                format.Hidden = "true";
            }
            format.DrillDown = area.PeekBool("Format/EnableHideForDrillDown");
            format.Breaks.BreakBefore = area.PeekBool("Format/EnableNewPageBefore");
            format.Breaks.BreakAfter = area.PeekBool("Format/EnableNewPageAfter");
            format.Breaks.ResetPageNumber = area.PeekBool("Format/EnableResetPageNumberAfter");
            format.KeepTogether = area.TakeBool("Format/EnableKeepTogether", "KeepTogether");
            format.KeepGroupTogether = area.TakeBool("Format/EnableKeepGroupTogether", "TablixMember/KeepTogether");
            // When it repeats, the header rows record how (see RepeatableCell).
            format.RepeatHeader = area.TakeBool("Format/EnableRepeatGroupHeader", "TablixMember/RepeatOnNewPage");
            if (area.PeekBool("Format/EnablePrintAtBottomOfPage") && kind == "PageFooter")
            {
                area.Take("Format/EnablePrintAtBottomOfPage", "PageFooter", "an RDL page footer always prints at the bottom of the page");
            }
            if (area.PeekBool("Format/EnablePrintAtBottomOfPage") && !area.Element.Descendants("ReportItem").Any())
            {
                area.NotApplicable("Format/EnablePrintAtBottomOfPage", "the area has no items, so where it prints shows no difference");
            }
            AtBottom(area, "area");
            if ((area.PeekNumber("Format/VisibleRecordNumberPerPage") ?? 0) > 0)
            {
                // Recorded where the details are built (a group of that many records with a page break between).
                format.RecordsPerPage = (int)area.PeekNumber("Format/VisibleRecordNumberPerPage").Value;
            }
            else
            {
                area.Take("Format/VisibleRecordNumberPerPage", "no page break by record count");
            }
            int groupsPerPage = (int)(area.PeekNumber("Format/VisibleGroupNumberPerPage") ?? 0);
            if (groupsPerPage > 0 && (kind == "GroupHeader" || kind == "GroupFooter"))
            {
                // Recorded where the group is built (a group of N instances around it, a page break between; see GroupPages).
                format.GroupsPerPage = groupsPerPage;
            }
            else if (groupsPerPage > 0)
            {
                area.None("Format/VisibleGroupNumberPerPage", "a number of groups per page on a " + kind + " area: Crystal counts the instances of a group on its header or footer");
            }
            else
            {
                area.Take("Format/VisibleGroupNumberPerPage", "no page break by group count");
            }
            if (area.PeekBool("Format/EnableClampPageFooter"))
            {
                area.Approx("Format/EnableClampPageFooter", "PageFooter", "RDL always prints the page footer at the page bottom");
            }
            else
            {
                area.Take("Format/EnableClampPageFooter", "PageFooter");
            }

            ReadConditions(area, "Format/ConditionFormulas", _slots.FirstOrDefault(s => s.Area.Element == area.Element), format.Breaks, R.E("Style"), "area");
            if (format.Breaks.Hidden != null)
            {
                format.Hidden = Or(format.Hidden, format.Breaks.Hidden);
            }

            // Page breaks and drill-down are recorded where they are applied (group, details or body rectangle).
            switch (kind)
            {
                case "PageHeader":
                case "PageFooter":
                    area.NotApplicable("Format/EnableNewPageBefore", "page header/footer");
                    area.NotApplicable("Format/EnableNewPageAfter", "page header/footer");
                    if (format.Breaks.ResetPageNumber)
                    {
                        area.Take("Format/EnableResetPageNumberAfter", "Globals!PageNumber / Globals!TotalPages",
                            "Crystal starts the page numbers again after every page " + (kind == "PageHeader" ? "header" : "footer") + ", so every page is page 1 of 1");
                    }
                    else
                    {
                        area.NotApplicable("Format/EnableResetPageNumberAfter", "page header/footer");
                    }
                    area.NotApplicable("Format/EnableHideForDrillDown", "page header/footer");
                    break;
                case "ReportHeader":
                    area.NotApplicable("Format/EnableNewPageBefore", "nothing prints before the report header");
                    break;
                case "ReportFooter":
                    area.NotApplicable("Format/EnableNewPageAfter", "nothing prints after the report footer");
                    break;
            }
            _areaFormats[area.Element] = format;
            return format;
        }

        // ----- RDL assembly ----------------------------------------------------------------------------------------------

        XElement SectionRectangle(SectionSlot slot, double top, bool positioned, out SectionFormat format)
        {
            var style = R.E("Style");
            format = ReadSection(slot, style);
            string name = _ctx.Names.Unique(slot.Name, "Section");
            // Crystal's drop shadow: black, offset right and down behind the object. Bold Reports draws items in the
            // order of their position, not their ZIndex, so it is drawn as the two strips the object does not cover:
            // one right of it and one below it.
            for (int i = slot.Items.Count - 1; i >= 0; i--)
            {
                XElement item = slot.Items[i];
                XAttribute shadow = item.Element(R.Ns + "Style")?.Attribute(Styles.DropShadow);
                if (shadow == null)
                {
                    continue;
                }
                shadow.Remove();
                double offset = Styles.DropShadowOffset, x = Twips(item, "Left"), y = Twips(item, "Top"), w = Twips(item, "Width"), h = Twips(item, "Height");
                XElement Strip(string side, double left, double top, double width, double height) =>
                    R.E("Rectangle", new XAttribute("Name", _ctx.Names.Unique((string)item.Attribute("Name") + "_Shadow" + side, "Rectangle")),
                        R.E("Top", R.Inches(top)), R.E("Left", R.Inches(left)), R.E("Height", R.Inches(height)), R.E("Width", R.Inches(width)),
                        item.Element(R.Ns + "Visibility") == null ? null : new XElement(item.Element(R.Ns + "Visibility")),
                        R.E("Style", R.E("Border", R.E("Style", "None")), R.E("BackgroundColor", "Black")));
                slot.Items.Insert(i, Strip("Bottom", x + offset, y + h, w, offset));
                slot.Items.Insert(i, Strip("Right", x + w, y + offset, offset, Math.Max(0, h - offset)));
            }
            // Crystal draws a section's objects in their order: later objects on top.
            for (int i = 0; i < slot.Items.Count; i++)
            {
                if (slot.Items[i].Element(R.Ns + "ZIndex") == null)
                {
                    slot.Items[i].Add(R.E("ZIndex", i.ToString(CultureInfo.InvariantCulture)));
                }
            }
            NestInBoxes(slot.Items);
            // A one-line text that only just fits its box at Crystal's measurements is widened into the free space beside
            // it, so Bold Reports does not wrap its last word out of sight.
            TextFit.Fit(slot.Items, slot.Width, (item, oldLeft, newLeft, oldWidth, newWidth) =>
            {
                XElement source = slot.Section.Element.Descendants("ReportItem").FirstOrDefault(e => (string)e.Attribute("name") == item);
                XElement Value(string key) => source?.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == key);
                string note = "widened by " + ((newWidth - oldWidth) / 20).ToString("0.#", CultureInfo.InvariantCulture) +
                              "pt to the width of its one line of text: Bold Reports measures the text a little wider than Crystal and would wrap its last word out of the box";
                _ctx.Ledger?.Set(Value("Width"), MapStatus.Approximated, "Textbox/Width", note, overwrite: true);
                if (Math.Abs(newLeft - oldLeft) > 0.5)
                {
                    _ctx.Ledger?.Set(Value("Left"), MapStatus.Approximated, "Textbox/Left", note + "; moved " + (Math.Abs(newLeft - oldLeft) / 20).ToString("0.#", CultureInfo.InvariantCulture) +
                                     "pt " + (newLeft < oldLeft ? "left" : "right") + " into the free space beside it", overwrite: true);
                }
            });
            var rectangle = R.E("Rectangle", new XAttribute("Name", name),
                slot.Items.Count == 0 ? null : R.E("ReportItems", slot.Items),
                R.E("KeepTogether", R.Bool(format.KeepTogether)),
                positioned ? new object[] { R.E("Top", R.Inches(top)), R.E("Left", "0in"), R.E("Height", R.Inches(slot.Height)), R.E("Width", R.Inches(slot.Width)) } : null,
                style);
            return R.Tidy(rectangle);
        }

        static XElement PageBreak(string location, string disabled, bool resetPageNumber)
        {
            return R.E("PageBreak", R.E("BreakLocation", location),
                disabled == null ? null : R.E("Disabled", disabled),
                resetPageNumber ? R.E("ResetPageNumber", "true") : null);
        }

        /// <summary>
        /// The negation of a condition. Bold Reports' parser fails on "=Not (...)" ("invalid Expression : Not") and on
        /// "Not (Not x)": a double negation is dropped and the Not is written as Not(...).
        /// </summary>
        static string Not(string condition)
        {
            if (condition == null)
            {
                return null;
            }
            string body = R.Body(condition).Trim();
            string inner = VbExpressionEmitter.Negated(body);
            return inner != null ? "=" + inner : "=Not(" + body + ")";
        }

        /// <summary>
        /// The page header or footer: its sections stacked. A statically suppressed section is a hidden rectangle where it
        /// would start that takes no height from the band (measured in Bold Reports: the band keeps its height and layout,
        /// also when the rectangle reaches below it). A subreport's bands are its own RDL's: RDL does not print a
        /// subreport's page header or footer inside the parent, as Crystal does not.
        /// </summary>
        public XElement PageBand(string kind)
        {
            List<SectionSlot> slots = _slots.Where(s => s.AreaKind == kind).ToList();
            if (kind == "PageHeader")
            {
                // With a data table, the page header's sections are its column headers: the table's first rows, repeated
                // at the top of every page it continues on, below the report header on page 1 (as Crystal prints them).
                _tableHeaders = slots.Where(TableHeader).ToList();
                // Sections suppressed on every page but the first ("PageNumber <> 1") print once, on page 1: with sections
                // suppressed on page 1 only ("PageNumber = 1") they split the page header into page 1 and the pages after
                // it (see FirstPageSplit).
                List<SectionSlot> pageOne = slots.Where(s => !_tableHeaders.Contains(s) && SuppressedUnless(s, PageOneOnly) && TableEligible(s)).ToList();
                if (pageOne.Count > 0 &&
                    slots.All(s => _tableHeaders.Contains(s) || pageOne.Contains(s) || SuppressedUnless(s, LaterPagesOnly) || (PeekHidden(s) == "true" && SuppressFormula(s) == null)))
                {
                    _firstPageSplit = true;
                    _pageOneHeaders = pageOne;
                    _tableHeaders = slots.Where(s => _tableHeaders.Contains(s) || pageOne.Contains(s)).ToList();
                }
                slots = slots.Except(_tableHeaders).ToList();
            }
            if (slots.Count == 0 && !(kind == "PageHeader" && _firstPageSplit && _tableHeaders.Count > _pageOneHeaders.Count))
            {
                return null;
            }
            var items = new List<XElement>();
            double top = 0;
            bool suppressed = false;
            foreach (SectionSlot slot in slots)
            {
                AreaFormat area = ReadArea(slot.Area);
                XElement rectangle = SectionRectangle(slot, top, true, out SectionFormat format);
                string hidden = Or(area.Hidden, format.Hidden);
                slot.Section.Take("Format/EnableNewPageBefore", "page header/footer", "no page breaks in a page band");
                slot.Section.Take("Format/EnableNewPageAfter", "page header/footer", "no page breaks in a page band");
                slot.Section.Take("Format/EnableResetPageNumberAfter", slot.Section.PeekBool("Format/EnableResetPageNumberAfter") ? "Globals!PageNumber / Globals!TotalPages" : "page header/footer",
                    slot.Section.PeekBool("Format/EnableResetPageNumberAfter") ? "Crystal starts the page numbers again after every page band, so every page is page 1 of 1" : "no page breaks in a page band");
                if (hidden == "true")
                {
                    // Crystal never shows it and gives it no space. RDL page bands cannot hold subreports, and a hidden
                    // subreport moved to the body would keep its space there.
                    foreach (XElement subreport in rectangle.Descendants(R.Ns + "Subreport").ToList())
                    {
                        subreport.Remove();
                        LeftOut(slot.Section.Element.Descendants("ReportItem").FirstOrDefault(e => (string)e.Attribute("name") == (string)subreport.Attribute("Name")),
                            "a subreport of a suppressed page header/footer section: RDL page bands cannot hold subreports, and a hidden body item keeps its space in Bold Reports");
                    }
                    HideBandSection(rectangle, "true");
                    _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "Rectangle/Height", "a hidden rectangle that adds no height to the band", overwrite: true);
                    _hiddenBandSlots.Add(slot);
                    items.Add(rectangle);
                    suppressed = true;
                    continue;
                }
                MoveBandSubreports(slot, rectangle, top, kind, hidden);
                NoteBandData(rectangle);
                if (hidden != null)
                {
                    HideBandSection(rectangle, hidden);
                    slot.Section.Approx("Format/EnableSuppress", "Visibility/Hidden", "a conditionally hidden page-band section keeps its space");
                }
                items.Add(rectangle);
                top += slot.Height;
            }
            bool split = kind == "PageHeader" && _firstPageSplit;
            if (top <= 0 && !suppressed && !split)
            {
                return null;
            }
            XElement band = R.E(kind == "PageHeader" ? "PageHeader" : "PageFooter",
                R.E("Height", R.Inches(top)),
                R.E("PrintOnFirstPage", split ? "false" : "true"),
                R.E("PrintOnLastPage", "true"),
                R.E("ReportItems", items),
                R.E("Style", R.E("Border", R.E("Style", "None"))));
            if (split)
            {
                _pageHeaderBand = band;
            }
            else if (items.Count == 0)
            {
                band.Element(R.Ns + "ReportItems").Remove();
            }
            return band;
        }

        /// <summary>
        /// The page header split into page 1 and the pages after it, as Crystal prints a page header whose sections show
        /// on page 1 only ("PageNumber &lt;&gt; 1" suppresses them) or on the later pages only ("PageNumber = 1"). RDL keeps
        /// the space of a hidden page-header item, so one band would reserve page 1's height on every page. Instead page
        /// 1's sections and the column headers are the data table's first rows, printed once where it starts (below the
        /// report header, which stays in the body); the RDL page header holds the later pages' sections and a copy of the
        /// column headers, and is not printed on page 1.
        /// </summary>
        bool _firstPageSplit;

        /// <summary>The page header sections shown on page 1 only (see <see cref="_firstPageSplit"/>).</summary>
        List<SectionSlot> _pageOneHeaders = new List<SectionSlot>();

        /// <summary>The page header of a split page header, which receives the copies of the column headers.</summary>
        XElement _pageHeaderBand;

        /// <summary>Whether the page header does not print on page 1 because page 1's sections are in the body.</summary>
        public bool FirstPageSplit => _firstPageSplit;

        static readonly Regex PageNumberRef = new Regex(@"\bGlobals!(Overall)?PageNumber\b", RegexOptions.Compiled);

        /// <summary>
        /// With the page header split (<see cref="_firstPageSplit"/>) the report header stays in the body, where Bold Reports
        /// gives Globals!PageNumber as 0; it prints on page 1, so its page number is 1.
        /// </summary>
        void ReportHeaderPageNumbers()
        {
            foreach (XElement value in _reportHeaders.SelectMany(r => r.Descendants(R.Ns + "Value")).Where(v => PageNumberRef.IsMatch(v.Value)).ToList())
            {
                value.Value = PageNumberRef.Replace(value.Value, "1");
                string name = (string)value.Ancestors(R.Ns + "Textbox").FirstOrDefault()?.Attribute("Name");
                XElement source = _slots.SelectMany(s => s.Section.Element.Descendants("ReportItem")).FirstOrDefault(e => (string)e.Attribute("name") == name);
                _ctx.Ledger?.Set(source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "SpecialFieldType" || (string)e.Attribute("key") == "DataSource" || (string)e.Attribute("key") == "Text"),
                    MapStatus.Mapped, "Textbox/Value", "the page number of the report header, which prints on page 1", overwrite: true);
            }
        }

        static readonly Regex PageOneOnly = new Regex(@"^\(*\s*PageNumber\s*(<>|>)\s*1\s*\)*$|^not\s*\(*\s*PageNumber\s*=\s*1\s*\)*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex LaterPagesOnly = new Regex(@"^\(*\s*PageNumber\s*(=|<=|<\s*2)\s*1?\s*\)*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>A section's (or its area's) conditional suppression formula, Crystal syntax, or null.</summary>
        static string SuppressFormula(SectionSlot slot)
        {
            const string Path = "Format/ConditionFormulas/crSectionAreaConditionFormulaTypeEnableSuppress/Text";
            string text = slot.Section.Peek(Path);
            if (string.IsNullOrWhiteSpace(text))
            {
                text = slot.Area.Peek(Path);
            }
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        /// <summary>Whether a section is suppressed by a formula matching <paramref name="formula"/> (and by nothing else).</summary>
        static bool SuppressedUnless(SectionSlot slot, Regex formula)
        {
            string text = SuppressFormula(slot);
            return text != null && formula.IsMatch(text);
        }

        /// <summary>
        /// The column headers' copy for the pages after the first (see <see cref="_firstPageSplit"/>): the row's section
        /// rectangle, its items renamed, placed at the bottom of the page header.
        /// </summary>
        void CopyToPageHeader(XElement rectangle, SectionSlot slot)
        {
            XElement copy = new XElement(rectangle);
            foreach (XElement named in copy.DescendantsAndSelf().Where(e => e.Attribute("Name") != null && e.Name != R.Ns + "CustomProperty").ToList())
            {
                named.SetAttributeValue("Name", _ctx.Names.Unique((string)named.Attribute("Name") + "_Pages", "Item"));
            }
            double top = Twips(_pageHeaderBand, "Height");
            XElement after = copy.Element(R.Ns + "KeepTogether") ?? copy.Element(R.Ns + "ReportItems");
            var position = new object[] { R.E("Top", R.Inches(top)), R.E("Left", "0in"), R.E("Height", R.Inches(slot.Height)), R.E("Width", R.Inches(slot.Width)) };
            if (after != null)
            {
                after.AddAfterSelf(position);
            }
            else
            {
                copy.AddFirst(position);
            }
            _pageHeaderBand.Element(R.Ns + "ReportItems").Add(copy);
            _pageHeaderBand.SetElementValue(R.Ns + "Height", R.Inches(top + slot.Height));
        }

        /// <summary>
        /// Whether Crystal starts the page numbers again on every page: a page header or footer, or the details, resets
        /// them after it prints (checked with the Crystal runtime: every page shows "Page 1 of 1"). RDL resets page numbers
        /// only at an explicit page break, so the report's page number and page count expressions are 1.
        /// </summary>
        public bool PageNumbersRestartEveryPage => _slots.Any(s => (s.AreaKind == "PageHeader" || s.AreaKind == "PageFooter" || s.AreaKind == "Detail") &&
                                                                  (s.Area.PeekBool("Format/EnableResetPageNumberAfter") || s.Section.PeekBool("Format/EnableResetPageNumberAfter")));

        /// <summary>
        /// Whether the report header has page 1 to itself: it always starts a new page after it, or the records (with no
        /// groups) always start one before them. Crystal then prints no page header or footer on page 1 (checked with the
        /// Crystal runtime), as RDL does with PrintOnFirstPage false.
        /// </summary>
        public bool ReportHeaderOwnsFirstPage
        {
            get
            {
                List<SectionSlot> headers = _slots.Where(s => s.AreaKind == "ReportHeader").ToList();
                if (headers.Count == 0 || _ctx.IsSubreport)
                {
                    return false;
                }
                AreaFormat area = ReadArea(headers[0].Area);
                SectionFormat last = PeekBreaks(headers[headers.Count - 1]);
                if (area.Hidden == "true")
                {
                    return false;
                }
                if ((area.Breaks.BreakAfter && area.Breaks.BreakAfterCondition == null) || (last.BreakAfter && last.BreakAfterCondition == null))
                {
                    return true;
                }
                SectionSlot firstDetail = _slots.FirstOrDefault(s => s.AreaKind == "Detail");
                if (_groups.Count > 0 || firstDetail == null)
                {
                    return false;
                }
                AreaFormat details = ReadArea(firstDetail.Area);
                return details.Hidden != "true" && ((details.Breaks.BreakBefore && details.Breaks.BreakBeforeCondition == null) || PeekBreaks(firstDetail).BreakBefore);
            }
        }

        /// <summary>The page header sections that are the data table's header rows (see <see cref="TableHeader"/>).</summary>
        List<SectionSlot> _tableHeaders = new List<SectionSlot>();

        /// <summary>What only a page header or footer can show in RDL: the page number, the page count, the page name, other items' values.</summary>
        static readonly Regex PageOnly = new Regex(@"Globals!(PageNumber|TotalPages|OverallPageNumber|OverallTotalPages|PageName)\b|ReportItems!", RegexOptions.Compiled);

        /// <summary>
        /// A page header section that becomes a header row of the data table: the report has a data table (a dataset and
        /// group or detail sections), the section is not always suppressed, and it shows nothing only a page band can show.
        /// A subreport's page header is not printed in its parent, so it stays where it is.
        /// </summary>
        bool TableHeader(SectionSlot slot)
        {
            if (_ctx.IsSubreport || _ctx.DataSetName == null || !_slots.Any(s => s.AreaKind == "GroupHeader" || s.AreaKind == "Detail" || s.AreaKind == "GroupFooter"))
            {
                return false;
            }
            if (Or(ReadArea(slot.Area).Hidden, PeekHidden(slot)) == "true")
            {
                return false;
            }
            return TableEligible(slot);
        }

        /// <summary>
        /// Whether a page header section can be a row of the data table: the report has one (a dataset and group or detail
        /// sections), and the section shows nothing only a page band can show.
        /// </summary>
        bool TableEligible(SectionSlot slot) =>
            !_ctx.IsSubreport && _ctx.DataSetName != null && _slots.Any(s => s.AreaKind == "GroupHeader" || s.AreaKind == "Detail" || s.AreaKind == "GroupFooter") &&
            !slot.Items.SelectMany(i => i.DescendantsAndSelf()).Where(e => !e.HasElements).Any(e => PageOnly.IsMatch(e.Value));

        /// <summary>A section's own suppression, read without recording it.</summary>
        static string PeekHidden(SectionSlot slot) => slot.Section.PeekBool("Format/EnableSuppress") ? "true" : null;

        static readonly Regex BandDataValue = new Regex(@"\b(First|Last)\(\s*Fields!", RegexOptions.Compiled);

        /// <summary>
        /// A page band shows the first/last record of its page in Crystal; Bold Reports evaluates First/Last in a page header
        /// or footer over the whole data set (a page's first record is not available), so such a value is approximated.
        /// </summary>
        void NoteBandData(XElement rectangle)
        {
            foreach (XElement textbox in rectangle.Descendants(R.Ns + "Textbox").Where(t => t.Descendants(R.Ns + "Value").Any(v => BandDataValue.IsMatch(v.Value))).ToList())
            {
                string name = (string)textbox.Attribute("Name");
                XElement source = _slots.SelectMany(s => s.Section.Element.Descendants("ReportItem")).FirstOrDefault(e => (string)e.Attribute("name") == name);
                XElement property = source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "DataSource") ?? source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "Text");
                _ctx.Ledger?.Set(property, MapStatus.Approximated, "Textbox/Value",
                    "a page band shows its page's first/last record in Crystal; Bold Reports evaluates First/Last in a page header or footer over the whole report", overwrite: true);
            }
        }

        static readonly Regex PageDataCall = new Regex(@"\b(First|Last)\(\s*Fields!(\w+)\.Value\s*,\s*""[^""]+""\s*\)", RegexOptions.Compiled);

        /// <summary>
        /// The record values a page header or footer shows (Crystal: the first/last record of the page). Bold Reports
        /// evaluates First/Last in a page band over the whole report, but a group's PageName is evaluated for the group
        /// instance a page starts with and Globals!PageName gives it to the page bands. So the innermost group with a
        /// page break carries those values in its PageName (each written invariantly, separated by ChrW(30)), and the
        /// page bands read them back with their field's type, so the text run's format still applies.
        /// </summary>
        /// <returns>The page footer (a new one when a group footer moves into a report without one).</returns>
        public XElement PageValues(XElement pageHeader, XElement pageFooter, XElement dataSets, XElement body)
        {
            XElement group = _dataTablix?.Descendants(R.Ns + "Group").LastOrDefault(g => g.Element(R.Ns + "PageBreak") != null && g.Element(R.Ns + "PageName") == null);
            if (group == null)
            {
                return pageFooter;
            }
            var parts = new List<string>();
            pageFooter = PrintAtBottom(group, pageHeader, pageFooter, body, parts);

            List<XElement> values = new[] { pageHeader, pageFooter }.Where(b => b != null)
                .SelectMany(b => b.Descendants().Where(e => (e.Name == R.Ns + "Value" || e.Name == R.Ns + "Hidden") && PageDataCall.IsMatch(e.Value))).ToList();
            // Fields that are the value of the page-break group or an outer group are the same on the whole page.
            var groupFields = new HashSet<string>(group.AncestorsAndSelf(R.Ns + "TablixMember").Select(m => m.Element(R.Ns + "Group")).Where(g => g != null)
                .SelectMany(g => g.Descendants(R.Ns + "GroupExpression")).Select(e => Regex.Match(e.Value, @"^=Fields!(\w+)\.Value$").Groups[1].Value).Where(f => f.Length > 0));
            foreach (XElement value in values)
            {
                bool exact = true;
                value.Value = PageDataCall.Replace(value.Value, m =>
                {
                    string field = m.Groups[2].Value;
                    exact &= groupFields.Contains(field);
                    string part = m.Groups[1].Value + "(Fields!" + field + ".Value)";
                    int index = parts.IndexOf(part);
                    if (index < 0)
                    {
                        parts.Add(part);
                        index = parts.Count - 1;
                    }
                    string type = FieldType(dataSets, field);
                    string read = "Code.crPageValue(Globals!PageName, " + index.ToString(CultureInfo.InvariantCulture) + ", " + R.Quote(type) + ")";
                    // The conversion is written out: Bold Reports formats a value the expression is typed as, not an Object.
                    string convert = PageValueConversions.TryGetValue(type, out string c) ? c : null;
                    return convert == null ? read : "IIf(IsNothing(" + read + "), Nothing, " + convert + "(" + read + "))";
                });
                XElement textbox = value.Ancestors(R.Ns + "Textbox").FirstOrDefault() ?? value.Ancestors(R.Ns + "Rectangle").FirstOrDefault();
                string name = (string)textbox?.Attribute("Name");
                XElement source = _slots.SelectMany(s => s.Section.Element.Descendants("ReportItem")).FirstOrDefault(e => (string)e.Attribute("name") == name);
                XElement property = source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "DataSource") ?? source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "Text");
                _ctx.Ledger?.Set(property, exact ? MapStatus.Mapped : MapStatus.Approximated, "Group/PageName + Globals!PageName",
                    exact ? "the page's record value, carried by the page-break group's PageName"
                          : "the value of the record the page's group instance starts/ends with (Crystal: the page's first/last record); the same when the field does not change within the group",
                    overwrite: true);
            }
            if (parts.Count > 0)
            {
                group.Element(R.Ns + "PageBreak").AddAfterSelf(R.E("PageName", "=" + string.Join(" & ChrW(30) & ", parts.Select(p => "Code.crPageText(" + p + ")"))));
                _ctx.Context.RegisterHelpers("crPageValue", PageValueCode);
            }
            return pageFooter;
        }

        static readonly Regex DataValue = new Regex(@"\bFields!|\b(Sum|Count|CountDistinct|Avg|Max|Min|First|Last|RunningValue|CountRows|Previous|Lookup|LookupSet)\(|\bCode\.", RegexOptions.Compiled);
        static readonly Regex DateFormat = new Regex(@"^[^#0]*[dMyHhmst][^#0]*$", RegexOptions.Compiled);

        /// <summary>
        /// "Print at bottom of page" on the footer of a group that starts a new page for each instance: Crystal prints the
        /// footer at the foot of the group's last page. RDL has no such place in the body, so the footer's sections go to
        /// the top of the page footer, shown on the group's last page: the group's page break restarts the page numbers,
        /// so that is the page where PageNumber = TotalPages (the page bands show the report's own page numbers with
        /// OverallPageNumber/OverallTotalPages). The footer's values come from the group's PageName (see PageValues), and
        /// its rows in the table no longer print. A box from the group header to that footer, as wide as the body, keeps
        /// its sides down to it through the body's left and right borders.
        /// </summary>
        XElement PrintAtBottom(XElement pageGroup, XElement pageHeader, XElement pageFooter, XElement body, List<string> parts)
        {
            const string Path = "Format/EnablePrintAtBottomOfPage";
            GroupInfo info = _groups.FirstOrDefault(g => g.Name == (string)pageGroup.Attribute("Name"));
            if (info?.FooterArea == null)
            {
                return pageFooter;
            }
            List<SectionSlot> slots = _slots.Where(s => s.AreaKind == "GroupFooter" && s.Area.Element == info.FooterArea.Element && (s.Area.PeekBool(Path) || s.Section.PeekBool(Path))).ToList();
            List<XElement> rows = _dataTablix.Element(R.Ns + "TablixBody").Element(R.Ns + "TablixRows").Elements(R.Ns + "TablixRow").ToList();
            // The leaf members of the row hierarchy are the rows, in order.
            List<XElement> leaves = _dataTablix.Element(R.Ns + "TablixRowHierarchy").Descendants(R.Ns + "TablixMember").Where(m => m.Element(R.Ns + "TablixMembers") == null).ToList();
            var moved = new List<(XElement section, XElement leaf, SectionSlot slot, double height)>();
            foreach (SectionSlot slot in slots)
            {
                int index = rows.FindIndex(r => r.Descendants(R.Ns + "CellContents").Elements().Any(e => (string)e.Attribute("Name") == slot.Name && e.Name == R.Ns + "Rectangle"));
                if (index < 0 || index >= leaves.Count || leaves.Count != rows.Count)
                {
                    return pageFooter;   // the section is not a row of its own
                }
                // A cell's rectangle takes the row's height (its size is written later, by DesignerShape).
                moved.Add((rows[index].Descendants(R.Ns + "CellContents").Elements().First(e => (string)e.Attribute("Name") == slot.Name), leaves[index], slot, Twips(rows[index], "Height")));
            }
            if (moved.Count == 0)
            {
                return pageFooter;
            }

            if (pageFooter == null)
            {
                pageFooter = R.E("PageFooter", R.E("Height", "0in"), R.E("PrintOnFirstPage", "true"), R.E("PrintOnLastPage", "true"), R.E("ReportItems"),
                    R.E("Style", R.E("Border", R.E("Style", "None"))));
            }
            if (pageFooter.Element(R.Ns + "ReportItems") == null)
            {
                pageFooter.Element(R.Ns + "Height").AddAfterSelf(R.E("ReportItems"));
            }
            double height = moved.Sum(m => m.height);
            double width = Twips(_dataTablix, "Width");
            XElement items = pageFooter.Element(R.Ns + "ReportItems");
            foreach (XElement item in items.Elements())
            {
                item.SetElementValue(R.Ns + "Top", R.Inches(Twips(item, "Top") + height));
            }
            pageFooter.SetElementValue(R.Ns + "Height", R.Inches(Twips(pageFooter, "Height") + height));

            // The page bands keep showing the report's page numbers; PageNumber restarts with each group.
            foreach (XElement e in new[] { pageHeader, pageFooter }.Where(b => b != null).SelectMany(b => b.Descendants()).Where(e => e.Name == R.Ns + "Value" || e.Name == R.Ns + "Hidden"))
            {
                e.Value = e.Value.Replace("Globals!PageNumber", "Globals!OverallPageNumber").Replace("Globals!TotalPages", "Globals!OverallTotalPages");
            }
            XElement pageBreak = pageGroup.Element(R.Ns + "PageBreak");
            pageBreak.SetElementValue(R.Ns + "ResetPageNumber", "true");

            double top = 0;
            var copies = new List<XElement>();
            foreach ((XElement section, XElement leaf, SectionSlot slot, double rowHeight) in moved)
            {
                var copy = new XElement(section);
                foreach (XElement named in copy.DescendantsAndSelf().Where(e => e.Attribute("Name") != null && e.Name != R.Ns + "CustomProperty"))
                {
                    named.SetAttributeValue("Name", _ctx.Names.Unique((string)named.Attribute("Name") + "_Bottom", "Rectangle"));
                }
                copy.SetElementValue(R.Ns + "Top", R.Inches(top));
                copy.SetElementValue(R.Ns + "Left", "0in");
                copy.SetElementValue(R.Ns + "Height", R.Inches(rowHeight));
                copy.SetElementValue(R.Ns + "Width", R.Inches(width));
                foreach (XElement value in copy.Descendants().Where(e => (e.Name == R.Ns + "Value" || e.Name == R.Ns + "Hidden") && R.IsExpression(e.Value) && DataValue.IsMatch(e.Value)).ToList())
                {
                    string part = R.Body(value.Value);
                    int index = parts.IndexOf(part);
                    if (index < 0)
                    {
                        parts.Add(part);
                        index = parts.Count - 1;
                    }
                    string read = "Code.crPageValue(Globals!PageName, " + index.ToString(CultureInfo.InvariantCulture) + ", \"\")";
                    string format = value.Parent?.Element(R.Ns + "Style")?.Element(R.Ns + "Format")?.Value;
                    string convert = value.Name == R.Ns + "Hidden" ? "CBool" : format == null ? null : DateFormat.IsMatch(format) ? "CDate" : "CDbl";
                    value.Value = "=" + (convert == null ? read : "IIf(IsNothing(" + read + "), Nothing, " + convert + "(" + read + "))");
                }
                // Shown on the group's last page (a suppressed section stays hidden).
                if ((string)copy.Element(R.Ns + "Visibility")?.Element(R.Ns + "Hidden") != "true")
                {
                    copy.Element(R.Ns + "Visibility")?.Remove();
                    copy.Add(R.E("Visibility", R.E("Hidden", "=Globals!PageNumber < Globals!TotalPages")));
                }
                copies.Add(copy);
                top += rowHeight;

                leaf.Element(R.Ns + "Visibility")?.Remove();
                leaf.Add(R.E("Visibility", R.E("Hidden", "true")));
                foreach (CNode node in new[] { slot.Section, slot.Area })
                {
                    if (node.PeekBool(Path))
                    {
                        _ctx.Ledger?.Set(node.Find(Path), MapStatus.Mapped, "PageFooter (shown on the group's last page)",
                            "printed at the foot of the group's last page, as in Crystal: the group starts a new page, so the page footer shows it there", overwrite: true);
                    }
                }
            }
            items.AddFirst(copies);

            // A box from the group header down to the moved footer, as wide as the body: its sides in the space above the footer.
            XElement piece = copies.SelectMany(c => c.Descendants(R.Ns + "Rectangle"))
                .FirstOrDefault(r => r.Descendants(R.Ns + "CustomProperty").Any(p => (string)p.Element(R.Ns + "Name") == "RptToRdl.Continues" && ((string)p.Element(R.Ns + "Value") ?? string.Empty).Contains("top")));
            List<XElement> bodyItems = body?.Element(R.Ns + "ReportItems")?.Elements().ToList() ?? new List<XElement>();
            if (piece != null && info == _groups.FirstOrDefault() && bodyItems.Count == 1 && bodyItems[0] == _dataTablix &&
                Twips(piece, "Left") < 20 && Twips(piece, "Width") > width - 40)
            {
                XElement style = body.Element(R.Ns + "Style") ?? R.E("Style");
                if (style.Parent == null)
                {
                    body.Add(style);
                }
                foreach (string side in new[] { "LeftBorder", "RightBorder" })
                {
                    XElement border = piece.Element(R.Ns + "Style")?.Element(R.Ns + side);
                    if (border != null)
                    {
                        style.SetElementValue(R.Ns + side, null);
                        style.Add(new XElement(border));
                    }
                }
            }
            return pageFooter;
        }

        static readonly Dictionary<string, string> PageValueConversions = new Dictionary<string, string>
        {
            ["System.Byte"] = "CInt", ["System.Int16"] = "CInt", ["System.Int32"] = "CInt", ["System.Int64"] = "CLng",
            ["System.Decimal"] = "CDec", ["System.Double"] = "CDbl", ["System.Single"] = "CDbl", ["System.DateTime"] = "CDate", ["System.Boolean"] = "CBool",
        };

        // The .NET type of a data set field (rd:TypeName), or "" for a calculated field.
        static string FieldType(XElement dataSets, string field) =>
            (string)dataSets?.Descendants(R.Ns + "Field").FirstOrDefault(f => (string)f.Attribute("Name") == field)?.Element(R.Rd + "TypeName") ?? string.Empty;

        const string PageValueCode = @"    Function crPageText(ByVal v As Object) As String
        If v Is Nothing OrElse IsDBNull(v) Then Return ChrW(31)
        If TypeOf v Is Date Then Return CDate(v).ToString(""o"", System.Globalization.CultureInfo.InvariantCulture)
        If TypeOf v Is IFormattable Then Return CType(v, IFormattable).ToString(Nothing, System.Globalization.CultureInfo.InvariantCulture).Replace(ChrW(30), "" "")
        Return CStr(v).Replace(ChrW(30), "" "")
    End Function

    Function crPageValue(ByVal pageName As String, ByVal index As Integer, ByVal type As String) As Object
        If pageName Is Nothing Then Return Nothing
        Dim parts() As String = pageName.Split(ChrW(30))
        If index >= parts.Length OrElse parts(index) = ChrW(31) Then Return Nothing
        Dim text As String = parts(index)
        Dim c As System.Globalization.CultureInfo = System.Globalization.CultureInfo.InvariantCulture
        Try
            Select Case type
                Case ""System.Byte"", ""System.Int16"", ""System.Int32""
                    Return Integer.Parse(text, c)
                Case ""System.Int64""
                    Return Long.Parse(text, c)
                Case ""System.Decimal""
                    Return Decimal.Parse(text, c)
                Case ""System.Double"", ""System.Single""
                    Return Double.Parse(text, c)
                Case ""System.DateTime""
                    Return DateTime.Parse(text, c, System.Globalization.DateTimeStyles.RoundtripKind)
                Case ""System.Boolean""
                    Return Boolean.Parse(text)
                Case Else
                    Return text
            End Select
        Catch
            Return text
        End Try
    End Function
";

        // Subreports of the page header/footer, moved to the top/bottom of the body (see MoveBandSubreports).
        readonly Dictionary<string, List<XElement>> _bandSubreports = new Dictionary<string, List<XElement>>
        {
            ["PageHeader"] = new List<XElement>(),
            ["PageFooter"] = new List<XElement>(),
        };

        /// <summary>
        /// RDL page headers and footers cannot hold subreports (Bold Reports' layout fails on one), so a subreport of a
        /// page header/footer section moves to the top/bottom of the body, where it prints once, at the place it has
        /// in the band.
        /// </summary>
        void MoveBandSubreports(SectionSlot slot, XElement rectangle, double bandTop, string kind, string hidden)
        {
            foreach (XElement subreport in rectangle.Descendants(R.Ns + "Subreport").ToList())
            {
                double top = bandTop + Twips(subreport, "Top"), left = Twips(subreport, "Left");
                foreach (XElement container in subreport.Ancestors(R.Ns + "Rectangle").TakeWhile(a => a != rectangle))
                {
                    top += Twips(container, "Top");
                    left += Twips(container, "Left");
                }
                subreport.Remove();
                subreport.SetElementValue(R.Ns + "Top", R.Inches(top));
                subreport.SetElementValue(R.Ns + "Left", R.Inches(left));
                // The section's condition goes with it, unless it is about pages (page globals belong to page bands).
                string condition = hidden == null || hidden.Contains("Globals!PageNumber") || hidden.Contains("Globals!TotalPages") ? null : hidden;
                if (condition != null)
                {
                    HideBandSection(R.E("Rectangle", R.E("ReportItems", subreport)), condition);
                    subreport.Remove();
                }
                _bandSubreports[kind].Add(subreport);
                string name = (string)subreport.Attribute("Name");
                XElement source = slot.Section.Element.Descendants("ReportItem").FirstOrDefault(e => (string)e.Attribute("name") == name);
                // Replaces the item's "placed in the section's container".
                _ctx.Ledger?.Set(source?.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "SectionCode"), MapStatus.Approximated,
                    "Subreport at the " + (kind == "PageHeader" ? "top" : "bottom") + " of the body",
                    "RDL page headers/footers cannot hold subreports: it prints once, not on every page", overwrite: true);
            }
        }

        static double Twips(XElement item, string name)
        {
            string value = item.Element(R.Ns + name)?.Value;
            return value != null && value.EndsWith("in", StringComparison.Ordinal) &&
                   double.TryParse(value.Substring(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double inches)
                ? inches * R.TwipsPerInch : 0;
        }

        /// <summary>The body rectangle holding the subreports moved out of a page band, or null when there are none.</summary>
        XElement BandSubreports(string kind, double top, double width)
        {
            List<XElement> subreports = _bandSubreports[kind];
            if (subreports.Count == 0)
            {
                return null;
            }
            double height = subreports.Max(s => Twips(s, "Top") + Twips(s, "Height"));
            return R.E("Rectangle", new XAttribute("Name", _ctx.Names.Unique(kind + "_Subreports", "Rectangle")),
                R.E("ReportItems", subreports),
                R.E("KeepTogether", "true"),
                R.E("Top", R.Inches(top)), R.E("Left", "0in"), R.E("Height", R.Inches(height)), R.E("Width", R.Inches(width)),
                R.E("Style", R.E("Border", R.E("Style", "None"))));
        }

        /// <summary>
        /// Hides a page header/footer section when <paramref name="hidden"/> holds. Bold Reports' PDF export fails on the
        /// items of a page-band rectangle that is hidden by an expression, so the condition goes on each item instead
        /// (with the item's own condition, if any).
        /// </summary>
        static void HideBandSection(XElement rectangle, string hidden)
        {
            List<XElement> items = rectangle.Element(R.Ns + "ReportItems")?.Elements().ToList();
            if (items == null || !R.IsExpression(hidden))
            {
                rectangle.Add(R.E("Visibility", R.E("Hidden", hidden)));
                return;
            }
            foreach (XElement item in items)
            {
                XElement own = item.Element(R.Ns + "Visibility")?.Element(R.Ns + "Hidden");
                if (own == null)
                {
                    item.Add(R.E("Visibility", R.E("Hidden", hidden)));
                }
                else if (R.IsExpression(own.Value))
                {
                    own.Value = "=(" + R.Body(hidden) + ") Or (" + R.Body(own.Value) + ")";
                }
                else if (own.Value != "true")
                {
                    own.Value = hidden;
                }
            }
        }

        // The report header rectangles and the data tablix of the body (see SplitPageHeader).
        readonly List<XElement> _reportHeaders = new List<XElement>();
        XElement _dataTablix;

        /// <summary>
        /// Bold Reports moves an item that overlaps an earlier one and starts below that item's middle down below it,
        /// so text inside the lower half of a Crystal box would print under the box. An item that lies within a box
        /// therefore goes into the box's rectangle (the smallest box holding it), at its place relative to the box,
        /// as an RDL designer nests them. Bold also draws a rectangle's dashed or dotted border solid, so such a box
        /// gets its edges as lines.
        /// </summary>
        void NestInBoxes(List<XElement> items)
        {
            List<XElement> boxes = items.Where(i => i.Attribute(Styles.Box) != null).ToList();
            if (boxes.Count == 0)
            {
                return;
            }
            (double left, double top, double right, double bottom) Bounds(XElement e)
            {
                double l = Twips(e, "Left"), t = Twips(e, "Top");
                return (l, t, l + Twips(e, "Width"), t + Twips(e, "Height"));
            }
            double Area(XElement e) => Twips(e, "Width") * Twips(e, "Height");
            bool Inside(XElement item, XElement box)
            {
                var a = Bounds(item);
                var b = Bounds(box);
                return a.left >= b.left - 1 && a.top >= b.top - 1 && a.right <= b.right + 1 && a.bottom <= b.bottom + 1;
            }
            var moves = new List<(XElement item, XElement box)>();
            foreach (XElement item in items)
            {
                XElement box = boxes.Where(b => b != item && Area(b) > Area(item) && Inside(item, b)).OrderBy(Area).FirstOrDefault();
                if (box != null && item.Element(R.Ns + "PageBreak") == null && !DataRegions.Contains(item.Name.LocalName))
                {
                    moves.Add((item, box));
                }
            }
            // Positions relative to the box come from the section positions, before anything moves.
            var places = moves.Select(m => (m.item, m.box, top: Twips(m.item, "Top") - Twips(m.box, "Top"), left: Twips(m.item, "Left") - Twips(m.box, "Left"))).ToList();
            foreach (var p in places)
            {
                items.Remove(p.item);
                p.item.SetElementValue(R.Ns + "Top", R.Inches(p.top));
                p.item.SetElementValue(R.Ns + "Left", R.Inches(p.left));
                XElement children = p.box.Element(R.Ns + "ReportItems");
                if (children == null)
                {
                    children = R.E("ReportItems");
                    p.box.AddFirst(children);
                }
                children.Add(p.item);
            }
            foreach (XElement box in boxes)
            {
                DashedEdges(box);
                if (box.Element(R.Ns + "ReportItems")?.HasElements == false)
                {
                    box.Element(R.Ns + "ReportItems").Remove();
                }
            }
        }

        /// <summary>A box's dashed or dotted sides as lines inside it (Bold Reports draws them solid on a rectangle).</summary>
        void DashedEdges(XElement box)
        {
            XElement style = box.Element(R.Ns + "Style");
            if (style == null)
            {
                return;
            }
            XElement all = style.Element(R.Ns + "Border");
            double width = Twips(box, "Width"), height = Twips(box, "Height");
            var edges = new List<XElement>();
            foreach ((string side, double x, double y, double w, double h) in new[]
                     { ("Top", 0.0, 0.0, width, 0.0), ("Bottom", 0.0, height, width, 0.0), ("Left", 0.0, 0.0, 0.0, height), ("Right", width, 0.0, 0.0, height) })
            {
                XElement own = style.Element(R.Ns + (side + "Border"));
                string lineStyle = own?.Element(R.Ns + "Style")?.Value ?? all?.Element(R.Ns + "Style")?.Value ?? "None";
                if (lineStyle != "Dashed" && lineStyle != "Dotted")
                {
                    continue;
                }
                string color = own?.Element(R.Ns + "Color")?.Value ?? all?.Element(R.Ns + "Color")?.Value ?? "Black";
                string lineWidth = own?.Element(R.Ns + "Width")?.Value ?? all?.Element(R.Ns + "Width")?.Value ?? "1pt";
                edges.Add(R.E("Line", new XAttribute("Name", _ctx.Names.Unique((string)box.Attribute("Name") + "_Edge" + side, "Line")),
                    R.E("Top", R.Inches(y)), R.E("Left", R.Inches(x)), R.E("Height", R.Inches(h)), R.E("Width", R.Inches(w)),
                    R.E("Style", R.E("Border", R.E("Color", color), R.E("Style", lineStyle), R.E("Width", lineWidth)))));
                if (own != null)
                {
                    own.SetElementValue(R.Ns + "Style", "None");
                }
                else
                {
                    style.Add(R.E(side + "Border", R.E("Style", "None")));
                }
            }
            if (edges.Count == 0)
            {
                return;
            }
            XElement children = box.Element(R.Ns + "ReportItems");
            if (children == null)
            {
                children = R.E("ReportItems");
                box.AddFirst(children);
            }
            children.Add(edges);
        }

        static readonly string[] DataRegions = { "Tablix", "Chart", "GaugePanel", "Map", "Subreport", "CustomReportItem" };

        /// <summary>
        /// Crystal prints the report header at the top of page 1 and the page header below it. The report header sections
        /// that an RDL page header can hold (no data region, subreport or page break) move, whole and once, into the RDL
        /// page header: at its top, shown on page 1 only, with the page header's own sections below them. Nothing is
        /// copied, so each item exists once in the RDL. RDL keeps a hidden page-header item's space, so on the later
        /// pages the page header's items stay below the report header's (blank) space. A report header section that holds
        /// a data region stays in the body with the sections after it, as does a report header taller than half the page.
        /// Returns the page header (a new one when the report had none and a report header moved).
        /// </summary>
        public XElement SplitPageHeader(XElement pageHeader, XElement body, double bodyWidth, double pageContentHeight)
        {
            XElement bodyItems = body?.Element(R.Ns + "ReportItems");
            if (_ctx.IsSubreport || bodyItems == null)
            {
                return pageHeader;
            }
            List<XElement> headers = _reportHeaders.Where(r => r.Parent == bodyItems).OrderBy(r => Twips(r, "Top")).ToList();
            // A report header that prints nothing (no height) leaves the page header at the top of page 1. A page header
            // not printed on page 1 (its page 1 sections are the table's first rows) leaves the report header in the body.
            if (_firstPageSplit)
            {
                ReportHeaderPageNumbers();
                return pageHeader;
            }
            if (headers.Count == 0 || headers.Sum(h => Twips(h, "Height")) < 1)
            {
                return pageHeader;
            }

            double band = pageHeader == null ? 0 : Twips(pageHeader, "Height");
            var moved = new List<XElement>();
            double height = 0;
            string stop = null;
            foreach (XElement header in headers)
            {
                if (Math.Abs(Twips(header, "Top") - height) > 1)
                {
                    stop = "the report header sections are not stacked at the top of the body";
                    break;
                }
                if (header.Descendants().Any(e => DataRegions.Contains(e.Name.LocalName)))
                {
                    stop = "a report header section holds a data region or subreport, which an RDL page header cannot hold";
                    break;
                }
                if (header.Element(R.Ns + "PageBreak") != null)
                {
                    stop = "a report header section breaks the page, which an RDL page header cannot";
                    break;
                }
                if (pageContentHeight > 0 && band + height + Twips(header, "Height") > pageContentHeight / 2)
                {
                    stop = "the report header is taller than an RDL page header can be on this page";
                    break;
                }
                moved.Add(header);
                height += Twips(header, "Height");
            }
            if (moved.Count == 0)
            {
                if (pageHeader != null)
                {
                    LedgerPageHeader(MapStatus.Approximated, "RDL page header",
                        "the report header stays at the top of the body, so page 1 prints the page header above it (Crystal prints it below): " + stop);
                }
                return pageHeader;
            }

            if (pageHeader == null)
            {
                pageHeader = R.E("PageHeader", R.E("Height", "0in"), R.E("PrintOnFirstPage", "true"), R.E("PrintOnLastPage", "true"),
                    R.E("ReportItems"), R.E("Style", R.E("Border", R.E("Style", "None"))));
            }
            XElement bandItems = pageHeader.Element(R.Ns + "ReportItems");
            if (bandItems == null)
            {
                bandItems = R.E("ReportItems");
                (pageHeader.Element(R.Ns + "Style") is XElement style ? (Action<XElement>)style.AddBeforeSelf : pageHeader.Add)(bandItems);
            }

            // The page header's own sections move down below the report header; the report header sections go on top.
            foreach (XElement item in bandItems.Elements())
            {
                item.SetElementValue(R.Ns + "Top", R.Inches(Twips(item, "Top") + height));
            }
            foreach (XElement header in moved)
            {
                header.Remove();
                MoveFillToItem(header);
                XElement own = header.Element(R.Ns + "Visibility");
                if (own != null)
                {
                    // A conditionally suppressed section: its condition goes on its items with the page-1 condition.
                    string condition = own.Element(R.Ns + "Hidden")?.Value;
                    own.Remove();
                    HideBandSection(header, condition == "true" ? "true" : Or("=Globals!OverallPageNumber > 1", condition));
                }
                else
                {
                    HideBandSection(header, "=Globals!OverallPageNumber > 1");
                }
            }
            bandItems.AddFirst(moved);
            pageHeader.SetElementValue(R.Ns + "Height", R.Inches(band + height));

            // The body loses the report header's height.
            foreach (XElement item in bodyItems.Elements().Where(i => Twips(i, "Top") >= height - 1))
            {
                item.SetElementValue(R.Ns + "Top", R.Inches(Twips(item, "Top") - height));
            }
            body.SetElementValue(R.Ns + "Height", R.Inches(Math.Max(Twips(body, "Height") - height, 1)));

            foreach (XElement header in moved)
            {
                SectionSlot slot = _slots.FirstOrDefault(s => s.AreaKind == "ReportHeader" && s.Name == (string)header.Attribute("Name"));
                _ctx.Ledger?.Set(slot?.Section.Element.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "Height"), MapStatus.Mapped,
                    "PageHeader/ReportItems/Rectangle", "in the RDL page header, shown on page 1 only", overwrite: true);
            }
            LedgerPageHeader(band > 0 ? MapStatus.Approximated : MapStatus.Mapped, "RDL page header, below the report header",
                band > 0 ? "page 1 prints the report header above the page header, as in Crystal; on later pages the report header's space stays blank above the page header (RDL keeps a hidden page-header item's space)"
                         : "page 1 prints the report header, as in Crystal");
            if (stop != null)
            {
                LedgerPageHeader(MapStatus.Approximated, "RDL page header, below the report header",
                    "the report header sections from the first one that cannot move stay at the top of the body: " + stop);
            }
            return pageHeader;
        }

        /// <summary>A page-band section's background and border move to an item, so hiding its items hides them too.</summary>
        void MoveFillToItem(XElement section)
        {
            XElement style = section.Element(R.Ns + "Style");
            bool filled = style?.Element(R.Ns + "BackgroundColor") != null ||
                          (style?.Element(R.Ns + "Border")?.Element(R.Ns + "Style")?.Value ?? "None") != "None";
            if (!filled)
            {
                return;
            }
            var fill = R.E("Rectangle", new XAttribute("Name", _ctx.Names.Unique((string)section.Attribute("Name") + "_Fill", "Rectangle")),
                R.E("Top", "0in"), R.E("Left", "0in"), R.E("Height", section.Element(R.Ns + "Height")?.Value), R.E("Width", section.Element(R.Ns + "Width")?.Value),
                new XElement(style));
            XElement items = section.Element(R.Ns + "ReportItems");
            if (items == null)
            {
                items = R.E("ReportItems");
                section.AddFirst(items);
            }
            items.AddFirst(fill);
            style.ReplaceNodes(R.E("Border", R.E("Style", "None")));
        }

        /// <summary>Page band sections suppressed without a condition: hidden rectangles that print nothing and take no height.</summary>
        readonly HashSet<SectionSlot> _hiddenBandSlots = new HashSet<SectionSlot>();

        /// <summary>
        /// Records where the page header's sections went. A suppressed section keeps its own entry (a hidden rectangle
        /// that adds no height): it prints nothing, so where the page header prints on page 1 does not concern it.
        /// </summary>
        void LedgerPageHeader(MapStatus status, string target, string note)
        {
            foreach (SectionSlot slot in _slots.Where(s => s.AreaKind == "PageHeader" && !_hiddenBandSlots.Contains(s)))
            {
                _ctx.Ledger?.Set(slot.Section.Element.Elements().FirstOrDefault(e => (string)e.Attribute("key") == "Height"), status, target, note, overwrite: true);
            }
        }

        /// <summary>The body: report header rectangles, the data tablix, report footer rectangles.</summary>
        public XElement Body(out double width)
        {
            width = _slots.Select(s => s.Width).DefaultIfEmpty(0).Max();
            var items = new List<XElement>();
            double top = 0;

            XElement headerSubreports = BandSubreports("PageHeader", 0, width);
            if (headerSubreports != null)
            {
                items.Add(headerSubreports);
                top += Twips(headerSubreports, "Height");
            }

            List<SectionSlot> headers = _slots.Where(s => s.AreaKind == "ReportHeader").ToList();
            List<SectionSlot> footers = _slots.Where(s => s.AreaKind == "ReportFooter").ToList();
            List<SectionSlot> data = _slots.Where(s => s.AreaKind == "GroupHeader" || s.AreaKind == "Detail" || s.AreaKind == "GroupFooter").ToList();

            var hiddenHeaders = new List<(SectionSlot slot, XElement rectangle)>();
            for (int i = 0; i < headers.Count; i++)
            {
                XElement header = BodyRectangle(headers[i], ref top, i == headers.Count - 1, false, out bool never);
                if (never)
                {
                    hiddenHeaders.Add((headers[i], header));
                    continue;
                }
                items.Add(header);
                if (header != null)
                {
                    _reportHeaders.Add(header);
                }
            }

            if (data.Count > 0)
            {
                if (_ctx.DataSetName != null)
                {
                    _dataTablix = Tablix(data, top, width, out double height);
                    items.Add(_dataTablix);
                    top += height;
                }
                else
                {
                    foreach (SectionSlot slot in data)
                    {
                        XElement rectangle = BodyRectangle(slot, ref top, false, false, out bool never);
                        if (never)
                        {
                            KeepHidden(slot, rectangle);
                        }
                        else
                        {
                            items.Add(rectangle);
                        }
                    }
                    foreach (GroupInfo g in _groups)
                    {
                        g.Node.Rest(MapStatus.NoEquivalent, null, "a report without data has no groups to form");
                    }
                }
            }
            top += HiddenRows(hiddenHeaders, true);

            var hiddenFooters = new List<(SectionSlot slot, XElement rectangle)>();
            var footerItems = new List<XElement>();
            for (int i = 0; i < footers.Count; i++)
            {
                XElement footer = BodyRectangle(footers[i], ref top, false, i == 0, out bool never);
                if (never)
                {
                    hiddenFooters.Add((footers[i], footer));
                }
                else
                {
                    footerItems.Add(footer);
                }
            }
            // The footers' hidden rows lengthen the data table: the footer rectangles below it move down by as much.
            double footerRows = HiddenRows(hiddenFooters, false);
            foreach (XElement footer in footerItems.Where(f => f != null && footerRows > 0))
            {
                footer.SetElementValue(R.Ns + "Top", R.Inches(Twips(footer, "Top") + footerRows));
            }
            top += footerRows;
            items.AddRange(footerItems);

            XElement footerSubreports = BandSubreports("PageFooter", top, width);
            if (footerSubreports != null)
            {
                items.Add(footerSubreports);
                top += Twips(footerSubreports, "Height");
            }

            // Hidden sections after all the visible ones are stacked in their order below them (the design reads as
            // Crystal's; nothing visible moves, the body only ends lower). One between visible sections takes no height.
            double visibleEnd = top;
            foreach (XElement hidden in _keptHidden.Where(h => Twips(h, "Top") >= visibleEnd - 0.5).ToList())
            {
                hidden.SetElementValue(R.Ns + "Top", R.Inches(top));
                top += Twips(hidden, "Height");
            }
            items.AddRange(_keptHidden);
            items.RemoveAll(item => item == null);
            // A group area's groups-per-page count that no group of the data table took (see GroupPages).
            foreach (CNode area in _slots.Where(s => s.AreaKind == "GroupHeader" || s.AreaKind == "GroupFooter").Select(s => s.Area))
            {
                if ((area.PeekNumber("Format/VisibleGroupNumberPerPage") ?? 0) > 0)
                {
                    area.None("Format/VisibleGroupNumberPerPage", "no group of a data table holds the area, so there are no group instances to count");
                }
            }
            return R.E("Body",
                items.Count == 0 ? null : R.E("ReportItems", items),
                R.E("Height", R.Inches(Math.Max(top, 1))),
                R.E("Style", R.E("Border", R.E("Style", "None"))));
        }

        const string NoDataTable = "a hidden body rectangle keeps its space in Bold Reports, and a report without data has no data table to hold the section as a hidden row";

        /// <summary>The suppressed sections of a report without a data table, kept as hidden body rectangles (see <see cref="KeepHidden"/>).</summary>
        readonly List<XElement> _keptHidden = new List<XElement>();

        /// <summary>
        /// A section Crystal never shows, in a report without a data table to hold it as a hidden row: when it holds
        /// anything (a subreport, text, a chart), it is kept in the RDL as a hidden rectangle (Visibility Hidden = true)
        /// where it starts, taking no height of its own, so its items - and its subreports, converted with the report -
        /// are there to show by unhiding it, as in Crystal's design. An empty one is left out exactly (Crystal prints
        /// nothing there and gives it no space); one shown only in a drill-down view (no toggle without a data table) is
        /// left out as an approximation.
        /// </summary>
        void KeepHidden(SectionSlot slot, XElement rectangle)
        {
            bool suppressed = (string)rectangle?.Element(R.Ns + "Visibility")?.Element(R.Ns + "Hidden") == "true";
            bool empty = rectangle?.Element(R.Ns + "ReportItems")?.HasElements != true;
            if (suppressed && empty)
            {
                _ctx.Ledger?.Reclassify(slot.Section.Element, MapStatus.Mapped, MapStatus.NotApplicable, "left out",
                    "an empty suppressed section: Crystal prints nothing there and gives it no space");
                return;
            }
            if (!suppressed || empty)
            {
                LeftOut(slot.Section.Element, NoDataTable);
                return;
            }
            _keptHidden.Add(rectangle);
            _ctx.Ledger?.Set(slot.Section.Find("Format/EnableSuppress"), MapStatus.Mapped, "Rectangle/Visibility/Hidden",
                "suppressed: a hidden body rectangle where the section starts, with its items (subreports included)", overwrite: true);
            _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "Rectangle/Height",
                "the hidden rectangle adds no height to the body (Crystal gives a suppressed section none)", overwrite: true);
            slot.Section.Rest(MapStatus.Mapped, "Rectangle (hidden)", "section of a suppressed body rectangle");
        }

        /// <summary>
        /// Report header/footer sections Crystal never shows, as hidden rows at the top or bottom of the data table: a
        /// hidden TablixMember takes no space, while a hidden body rectangle keeps its space in Bold Reports and breaks the
        /// pages next to the data table (both measured with Bold Reports' writer). Without a data table they are left out.
        /// Returns the height the rows add to the table's design.
        /// </summary>
        double HiddenRows(List<(SectionSlot slot, XElement rectangle)> sections, bool atStart)
        {
            if (sections.Count == 0)
            {
                return 0;
            }
            if (_dataTablix == null)
            {
                sections.ForEach(s => KeepHidden(s.slot, s.rectangle));
                return 0;
            }
            var rows = new List<XElement>();
            var members = new List<XElement>();
            double total = 0;
            foreach ((SectionSlot slot, XElement rectangle) in sections)
            {
                foreach (string position in new[] { "Top", "Left", "Height", "Width" })
                {
                    rectangle.Element(R.Ns + position)?.Remove();
                }
                if ((string)rectangle.Element(R.Ns + "Visibility")?.Element(R.Ns + "Hidden") == "true")
                {
                    SuppressedRow(slot);
                }
                double height = Math.Max(slot.Height, 1);
                rows.Add(R.E("TablixRow", R.E("Height", R.Inches(height)),
                    R.E("TablixCells", ToggleColumn > 0 ? ToggleCell(_ctx.Names.Unique("Toggle_Blank", "Textbox"), false) : null, R.E("TablixCell", R.E("CellContents", rectangle)))));
                members.Add(R.E("TablixMember", R.E("Visibility", R.E("Hidden", "true"))));
                total += height;
                _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "TablixRow/Height (a hidden row at the " + (atStart ? "top" : "bottom") + " of the data table)",
                    "a hidden row takes no space, as Crystal gives the suppressed section none (a hidden body rectangle keeps its space in Bold Reports)", overwrite: true);
            }
            XElement tablixRows = _dataTablix.Element(R.Ns + "TablixBody").Element(R.Ns + "TablixRows");
            XElement hierarchy = _dataTablix.Element(R.Ns + "TablixRowHierarchy").Element(R.Ns + "TablixMembers");
            if (atStart)
            {
                tablixRows.AddFirst(rows);
                hierarchy.AddFirst(members);
            }
            else
            {
                tablixRows.Add(rows);
                hierarchy.Add(members);
            }
            _dataTablix.SetElementValue(R.Ns + "Height", R.Inches(Twips(_dataTablix, "Height") + total));
            return total;
        }

        /// <summary>A suppressed section written as a hidden row: the ledger names both places it is hidden.</summary>
        void SuppressedRow(SectionSlot slot)
        {
            foreach (CNode node in new[] { slot.Section, slot.Area }.Where(n => n.PeekBool("Format/EnableSuppress")))
            {
                _ctx.Ledger?.Set(node.Find("Format/EnableSuppress"), MapStatus.Mapped, "Rectangle/Visibility/Hidden and TablixMember/Visibility/Hidden", null, overwrite: true);
            }
        }

        /// <summary>A Crystal element that is not written: what the ledger recorded as mapped becomes approximated, with the reason.</summary>
        void LeftOut(XElement element, string reason) => _ctx.Ledger?.Reclassify(element, MapStatus.Mapped, MapStatus.Approximated, "not written", reason);

        /// <summary>
        /// A report header/footer section (or a data section of a report without data) as a body rectangle.
        /// <paramref name="never"/>: Crystal never shows it; the rectangle is hidden and takes no space (see HiddenRows).
        /// </summary>
        XElement BodyRectangle(SectionSlot slot, ref double top, bool lastHeader, bool firstFooter, out bool never)
        {
            AreaFormat area = ReadArea(slot.Area);
            XElement rectangle = SectionRectangle(slot, top, true, out SectionFormat format);
            string hidden = Or(area.Hidden, format.Hidden);
            if (hidden != null)
            {
                rectangle.Add(R.E("Visibility", R.E("Hidden", hidden)));
            }

            bool before = format.BreakBefore || (firstFooter && area.Breaks.BreakBefore);
            bool after = format.BreakAfter || (lastHeader && area.Breaks.BreakAfter);
            string disabled = format.BreakBeforeCondition != null ? Not(format.BreakBeforeCondition)
                : format.BreakAfterCondition != null ? Not(format.BreakAfterCondition)
                : firstFooter && area.Breaks.BreakBeforeCondition != null ? Not(area.Breaks.BreakBeforeCondition)
                : lastHeader && area.Breaks.BreakAfterCondition != null ? Not(area.Breaks.BreakAfterCondition) : null;
            bool reset = format.ResetPageNumber || (lastHeader && area.Breaks.ResetPageNumber);
            // Crystal restarts the numbers on the page after the section, so the reset goes with a break at its end: on a
            // break before it, RDL would number the section's own page 1 (Crystal: "Page 2 of 2" there).
            if (before || after)
            {
                rectangle.Add(PageBreak(before && after ? "StartAndEnd" : before ? "Start" : "End", disabled, reset && after));
            }
            slot.Section.Take("Format/EnableNewPageBefore", "Rectangle/PageBreak");
            slot.Section.Take("Format/EnableNewPageAfter", "Rectangle/PageBreak");
            if (reset && !after && slot.AreaKind == "ReportFooter" && _slots.LastOrDefault(s => s.AreaKind == "ReportFooter") == slot)
            {
                slot.Section.NotApplicable("Format/EnableResetPageNumberAfter", "nothing prints after the report footer");
            }
            else if (reset && !after)
            {
                slot.Section.Approx("Format/EnableResetPageNumberAfter", "Rectangle/PageBreak/ResetPageNumber", "RDL resets the page number only at a page break after the section, and Crystal starts no new page there");
            }
            else
            {
                slot.Section.Take("Format/EnableResetPageNumberAfter", "Rectangle/PageBreak/ResetPageNumber");
            }
            slot.Area.Take("Format/EnableNewPageAfter", "Rectangle/PageBreak");
            slot.Area.Take("Format/EnableNewPageBefore", "Rectangle/PageBreak");
            slot.Area.Take("Format/EnableResetPageNumberAfter", "Rectangle/PageBreak/ResetPageNumber");
            if (area.DrillDown)
            {
                slot.Area.Approx("Format/EnableHideForDrillDown", "Visibility/Hidden", "hidden (Crystal shows it only in a drill-down view)");
            }
            else
            {
                slot.Area.Take("Format/EnableHideForDrillDown", "Visibility");
            }
            // A section that never shows (suppressed, or shown only in a drill-down view) is not a body rectangle: Bold
            // Reports keeps the space of a hidden body rectangle, and its layout fails on ones next to the data tablix.
            // Its row is hidden (HiddenRows); the rectangle stays hidden too only when Crystal suppresses the section.
            never = area.DrillDown || hidden == "true";
            if (never)
            {
                if (hidden != "true")
                {
                    rectangle.Element(R.Ns + "Visibility")?.Remove();
                }
                return rectangle;
            }
            // An empty section with no height (nothing in it, no fill, no page break) takes no space; as a rectangle it
            // makes Bold Reports' viewer stack a subreport's rows at one spot, so it is left out.
            if (slot.Height < 1 && rectangle.Element(R.Ns + "PageBreak") == null && rectangle.Element(R.Ns + "ReportItems")?.HasElements != true &&
                rectangle.Element(R.Ns + "Style")?.Element(R.Ns + "BackgroundColor") == null)
            {
                return null;
            }
            top += slot.Height;
            return rectangle;
        }

        /// <summary>
        /// A section rectangle holding one textbox without a border (and nothing else) as a textbox filling the tablix
        /// cell: the section's background and border, the item's place kept by padding. Null when the section holds
        /// anything else. The item's Crystal section and position are recorded for the design comparison.
        /// </summary>
        XElement RepeatableCell(XElement rectangle, SectionSlot slot)
        {
            List<XElement> items = rectangle.Element(R.Ns + "ReportItems")?.Elements().ToList() ?? new List<XElement>();
            if (items.Count != 1 || items[0].Name.LocalName != "Textbox" || items[0].Element(R.Ns + "Visibility") != null ||
                rectangle.Element(R.Ns + "Visibility") != null)
            {
                return null;
            }
            XElement item = items[0];
            XElement itemStyle = item.Element(R.Ns + "Style") ?? R.E("Style");
            bool Bordered(XElement style) => style.Elements().Any(e => e.Name.LocalName.EndsWith("Border", StringComparison.Ordinal) &&
                                                                       (e.Element(R.Ns + "Style")?.Value ?? "None") != "None");
            if (Bordered(itemStyle) || itemStyle.Element(R.Ns + "BackgroundColor") != null || itemStyle.Element(R.Ns + "WritingMode") != null)
            {
                return null;
            }
            double PaddingOf(string side) => itemStyle.Element(R.Ns + ("Padding" + side)) is XElement p && p.Value.EndsWith("pt", StringComparison.Ordinal) &&
                                             double.TryParse(p.Value.Substring(0, p.Value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
            double left = Twips(item, "Left"), top = Twips(item, "Top"), width = Twips(item, "Width"), height = Twips(item, "Height");
            double cellWidth = Twips(rectangle, "Width"), cellHeight = Math.Max(slot.Height, 1);
            var cell = new XElement(item);
            foreach (string name in new[] { "Top", "Left", "Height", "Width", "ZIndex" })
            {
                cell.Element(R.Ns + name)?.Remove();
            }
            XElement style = cell.Element(R.Ns + "Style");
            if (style == null)
            {
                style = R.E("Style");
                cell.Add(style);
            }
            // The section's background and border are the cell's.
            XElement sectionStyle = rectangle.Element(R.Ns + "Style");
            foreach (XElement part in sectionStyle?.Elements() ?? Enumerable.Empty<XElement>())
            {
                if (part.Name.LocalName == "BackgroundColor" || part.Name.LocalName.EndsWith("Border", StringComparison.Ordinal))
                {
                    style.Element(part.Name)?.Remove();
                    style.Add(new XElement(part));
                }
            }
            string Points(double twips) => R.TwipsToPoints(Math.Max(0, twips));
            style.SetElementValue(R.Ns + "PaddingLeft", Points(left + PaddingOf("Left") * 20));
            style.SetElementValue(R.Ns + "PaddingTop", Points(top + PaddingOf("Top") * 20));
            style.SetElementValue(R.Ns + "PaddingRight", Points(cellWidth - left - width + PaddingOf("Right") * 20));
            style.SetElementValue(R.Ns + "PaddingBottom", Points(cellHeight - top - height + PaddingOf("Bottom") * 20));
            XElement custom = cell.Element(R.Ns + "CustomProperties");
            if (custom == null)
            {
                custom = R.E("CustomProperties");
                cell.Add(custom);
            }
            string Number(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            custom.Add(R.E("CustomProperty", R.E("Name", "RptToRdl.Section"), R.E("Value", (string)rectangle.Attribute("Name"))),
                       R.E("CustomProperty", R.E("Name", "RptToRdl.Background"), R.E("Value", itemStyle.Element(R.Ns + "BackgroundColor")?.Value ?? "none")),
                       R.E("CustomProperty", R.E("Name", "RptToRdl.Top"), R.E("Value", Number(top))),
                       R.E("CustomProperty", R.E("Name", "RptToRdl.Left"), R.E("Value", Number(left))),
                       R.E("CustomProperty", R.E("Name", "RptToRdl.Width"), R.E("Value", Number(width))),
                       R.E("CustomProperty", R.E("Name", "RptToRdl.Height"), R.E("Value", Number(height))));
            return cell;
        }

        static string VbBool(bool value) => value ? "True" : "False";

        /// <summary>
        /// Crystal's "New Page After N visible groups" (Format/VisibleGroupNumberPerPage of the group's footer or header
        /// area): the group's member goes inside a group of N of its instances, with a page break between those. The page
        /// group's value is the place of the group instance among its parent group's instances, divided by N and rounded
        /// up; the place comes from report code over LookupSet (crGroupRank), which orders the group values as the group
        /// sorts them - by value, in data order, or by a summary as crTopGroup does for Top N. The rows, the other groups
        /// and their headers and footers are unchanged. A group whose other groups are discarded (Top N, Top percent, or
        /// a named group's other values) has place 0 for those, and the page group filters them out.
        /// </summary>
        XElement GroupPages(int level, GroupInfo g, XElement member, int perPage)
        {
            string count = perPage.ToString(CultureInfo.InvariantCulture);
            string parent = level == 0 ? "\"\"" : string.Join(" & ChrW(1) & ", _groups.Take(level).Select(o => "CStr(" + R.Body(o.Expression) + ")"));
            string dataSet = R.Quote(_ctx.DataSetName);
            string value = g.RankValue ?? R.Body(g.Expression);
            string operation = g.RankOperation ?? (g.SortExpression == null ? "None" : string.Empty);
            string keys = g.RankOperation != null ? g.RankKeys : g.SortExpression == null ? value : R.Body(g.SortExpression);
            bool descending = g.RankOperation != null ? g.RankDescending : g.Direction == "Descending";
            bool discard = g.TopFilter != null;
            string place = "Code.crGroupRank(" + R.Quote(g.Name) + ", " + parent + ", " +
                           "LookupSet(" + parent + ", " + parent + ", " + value + ", " + dataSet + "), " +
                           "LookupSet(" + parent + ", " + parent + ", " + keys + ", " + dataSet + "), " +
                           value + ", " + R.Quote(operation) + ", " + VbBool(descending) + ", " + g.RankCount.ToString(CultureInfo.InvariantCulture) + ", " +
                           VbBool(g.RankPercent) + ", " + VbBool(g.RankCount >= 0 && !discard) + ", " + VbBool(g.DiscardOthers) + ")";
            string pages = "=Ceiling(" + place + " / " + count + ")";
            _ctx.Context.RegisterHelpers("crGroupRank", GroupRankCode);

            string name = _ctx.Names.Unique(g.Name + "_Pages", "Group");
            bool placeZero = discard || g.DiscardOthers;
            var pageGroup = R.E("Group", new XAttribute("Name", name),
                R.E("GroupExpressions", R.E("GroupExpression", pages)),
                PageBreak("Between", null, false),
                placeZero ? R.E("Filters", R.E("Filter", R.E("FilterExpression", pages), R.E("Operator", "GreaterThan"),
                    R.E("FilterValues", R.E("FilterValue", new XAttribute("DataType", "Float"), "0")))) : null);

            var differences = new List<string>();
            if (level > 0)
            {
                differences.Add("counted within each " + _groups[level - 1].Name + " group, where Crystal counts the groups printed on each page");
            }
            if (level == _groups.Count - 1 && !string.IsNullOrWhiteSpace(_ctx.Report.TextElement("GroupSelectionFormula")))
            {
                differences.Add("the groups the group selection formula removes are counted");
            }
            if (discard)
            {
                differences.Add("the page group keeps the " + (g.RankDescending ? "top" : "bottom") + " groups (place above 0) in place of the group's " +
                                (string)g.TopFilter.Element(R.Ns + "Operator") + " filter, which would count each page's groups" +
                                (g.RankPercent ? "; " + PercentRounding : string.Empty));
            }
            string target = "Group " + name + " (GroupExpression =Ceiling(place / " + count + "), PageBreak Between)";
            string note = count + " " + g.Name + " groups per page: a group of " + count + " instances around the group (report code over LookupSet " +
                          "places each instance among its parent's in the group's sort order), a page break between";
            foreach (CNode area in new[] { g.FooterArea, g.HeaderArea }.Where(a => a != null && ReadArea(a).GroupsPerPage > 0))
            {
                var own = new List<string>(differences);
                if (ReadArea(area).GroupsPerPage != perPage)
                {
                    own.Add("the footer's " + count + " is used");
                }
                area.Record("Format/VisibleGroupNumberPerPage", own.Count == 0 ? MapStatus.Mapped : MapStatus.Approximated, target,
                    note + (own.Count == 0 ? string.Empty : "; " + string.Join("; ", own)));
            }
            return R.E("TablixMember", pageGroup, R.E("SortExpressions", R.E("SortExpression", R.E("Value", pages))), R.E("TablixMembers", member));
        }

        XElement Tablix(List<SectionSlot> data, double top, double width, out double height)
        {
            var rows = new List<XElement>();
            double total = 0;

            // Rows follow the leaf order of the row hierarchy, which is the report order of the sections.
            XElement Row(SectionSlot slot, out SectionFormat format)
            {
                XElement rectangle = SectionRectangle(slot, 0, false, out format);
                rows.Add(R.E("TablixRow", R.E("Height", R.Inches(Math.Max(slot.Height, 1))),
                    R.E("TablixCells", R.E("TablixCell", R.E("CellContents", rectangle)))));
                return rectangle;
            }

            XElement Static(SectionSlot slot, string keepWithGroup, bool repeat, string toggle)
            {
                AreaFormat area = ReadArea(slot.Area);
                XElement rectangle = Row(slot, out SectionFormat format);
                if (repeat)
                {
                    // Bold Reports' PDF export draws nothing of a rectangle in a row repeated on new pages; a textbox
                    // it repeats. A header holding one field becomes that textbox; any other prints once, where the
                    // group starts.
                    XElement textbox = RepeatableCell(rectangle, slot);
                    XElement source = slot.Area.Element.Descendants("Value").FirstOrDefault(v => (string)v.Attribute("key") == "EnableRepeatGroupHeader");
                    if (textbox != null)
                    {
                        rectangle.ReplaceWith(textbox);
                        rectangle = textbox;
                        _ctx.Ledger?.Set(source, MapStatus.Mapped, "TablixMember/RepeatOnNewPage",
                            "the header's one field is the row's textbox (Bold Reports repeats textboxes, not rectangles)", overwrite: true);
                    }
                    else
                    {
                        repeat = false;
                        _ctx.Ledger?.Set(source, MapStatus.Approximated, "TablixMember/KeepWithGroup",
                            "printed where the group starts, not again on the pages it continues on (Bold Reports' PDF export draws nothing of a rectangle in a repeated row)", overwrite: true);
                    }
                }
                string hidden = Or(area.Hidden, format.Hidden);
                if (hidden == "true")
                {
                    // Suppressed: the cell is hidden as well as the row. Not for drill-down alone (a toggled row would be empty)
                    // nor for a condition (left on the row).
                    rectangle.Add(R.E("Visibility", R.E("Hidden", "true")));
                    SuppressedRow(slot);
                }
                var member = R.E("TablixMember");
                if (keepWithGroup != null)
                {
                    member.Add(R.E("KeepWithGroup", keepWithGroup));
                    if (repeat)
                    {
                        member.Add(R.E("RepeatOnNewPage", "true"));
                    }
                }
                if (area.DrillDown)
                {
                    member.Add(R.E("Visibility", R.E("Hidden", "true"), toggle == null ? null : R.E("ToggleItem", toggle)));
                    if (toggle == null)
                    {
                        slot.Area.Approx("Format/EnableHideForDrillDown", "TablixMember/Visibility/Hidden", "hidden (Crystal shows it only in a drill-down view; no parent group to toggle from)");
                    }
                    else
                    {
                        slot.Area.Take("Format/EnableHideForDrillDown", "TablixMember/Visibility (Hidden + ToggleItem in the toggle column, on the row of " + toggle + ")");
                    }
                }
                else if (hidden != null)
                {
                    member.Add(R.E("Visibility", R.E("Hidden", hidden)));
                    slot.Area.Take("Format/EnableHideForDrillDown", "TablixMember/Visibility");
                }
                else
                {
                    slot.Area.Take("Format/EnableHideForDrillDown", "TablixMember/Visibility");
                }
                total += Math.Max(slot.Height, 1);
                return member;
            }

            // A drill-down section is toggled from the parent group's header, when that header is itself visible.
            string ParentToggle(int level)
            {
                if (level == 0)
                {
                    return null;
                }
                GroupInfo parent = _groups[level - 1];
                if (parent.HeaderArea != null && parent.HeaderArea.PeekBool("Format/EnableHideForDrillDown"))
                {
                    return null;
                }
                return parent.Headers.Select(h => h.FirstTextbox).FirstOrDefault(t => t != null);
            }

            XElement Details(int level)
            {
                List<SectionSlot> details = data.Where(s => s.AreaKind == "Detail").ToList();
                if (details.Count == 0)
                {
                    return null;
                }
                string toggle = ParentToggle(level);
                AreaFormat area = ReadArea(details[0].Area);
                var sorts = _recordSorts.Select(s =>
                {
                    string value = _ctx.Formulas.Translate(s.Peek("SortField/FormulaForm"), FieldScopeMode.Row, "record sort");
                    if (value == null)
                    {
                        s.Rest(MapStatus.NoEquivalent, null, "sort field not translated: " + _ctx.Formulas.LastError);
                        return null;
                    }
                    bool descending = (s.Peek("Direction") ?? string.Empty).Contains("Descending");
                    s.Take("SortField/FormulaForm", "Details/SortExpressions/SortExpression/Value", value);
                    s.Take("Direction", "Details/SortExpressions/SortExpression/Direction", descending ? "Descending" : "Ascending");
                    s.Rest(MapStatus.Mapped, "Details/SortExpressions", "sort field definition");
                    return R.E("SortExpression", R.E("Value", value), descending ? R.E("Direction", "Descending") : null);
                }).Where(e => e != null).ToList();

                // New page before/after a record. Bold Reports ignores a page break on the details group (it has no group
                // expression), so the break goes on a group of one record each, keyed on the record's number in the query.
                // Crystal breaks before the first record too (the report header keeps page 1) and after the last. The
                // breaks are the details area's, or the first section's (before) and the last section's (after): one
                // record starts with the first section and ends with the last.
                SectionFormat firstSection = PeekBreaks(details[0]);
                SectionFormat lastSection = PeekBreaks(details[details.Count - 1]);
                bool breakBefore = area.Breaks.BreakBefore || firstSection.BreakBefore;
                bool breakAfter = area.Breaks.BreakAfter || lastSection.BreakAfter;
                bool reset = area.Breaks.ResetPageNumber || details.Any(d => PeekBreaks(d).ResetPageNumber);
                XElement breaks = null;
                XElement recordGroup = null;
                if (breakBefore || breakAfter)
                {
                    string condition = area.Breaks.BreakBeforeCondition ?? area.Breaks.BreakAfterCondition;
                    string location = breakBefore && breakAfter ? "StartAndEnd" : breakBefore ? "Start" : "End";
                    string recordField = area.RecordsPerPage <= 0 ? _ctx.Data?.NextRowField() : null;
                    if (recordField != null)
                    {
                        string target = "Details_Records/Group (one record, Fields!" + recordField + ")/PageBreak";
                        recordGroup = R.E("Group", new XAttribute("Name", _ctx.Names.Unique("Details_Records", "Details")),
                            R.E("GroupExpressions", R.E("GroupExpression", "=Fields!" + recordField + ".Value")),
                            PageBreak(location, Not(condition), reset));
                        details[0].Area.Take("Format/EnableNewPageBefore", target);
                        details[0].Area.Take("Format/EnableNewPageAfter", target);
                    }
                    else
                    {
                        breaks = PageBreak(location, Not(condition), reset);
                        string why = area.RecordsPerPage > 0 ? "kept on the details group inside the groups of N records" : "the query cannot number its rows";
                        details[0].Area.Approx("Format/EnableNewPageBefore", "Details/Group/PageBreak", why + "; Bold Reports ignores a page break on the details group");
                        details[0].Area.Approx("Format/EnableNewPageAfter", "Details/Group/PageBreak", why + "; Bold Reports ignores a page break on the details group");
                    }
                }
                else
                {
                    details[0].Area.Take("Format/EnableNewPageBefore", "Details/Group/PageBreak");
                    details[0].Area.Take("Format/EnableNewPageAfter", "Details/Group/PageBreak");
                }
                if (area.Breaks.ResetPageNumber)
                {
                    details[0].Area.Take("Format/EnableResetPageNumberAfter", "Globals!PageNumber / Globals!TotalPages",
                        "Crystal starts the page numbers again after every record, so every page is page 1 of 1 (see PageNumbersRestartEveryPage)");
                }
                else
                {
                    details[0].Area.Take("Format/EnableResetPageNumberAfter", "Details/Group/PageBreak/ResetPageNumber");
                }

                var group = R.E("Group", new XAttribute("Name", _ctx.Names.Unique("Details", "Details")), breaks);
                XElement detailsMember;
                if (details.Count == 1)
                {
                    detailsMember = Static(details[0], null, false, toggle);
                    detailsMember.AddFirst(group);
                    if (sorts.Count > 0)
                    {
                        detailsMember.Add(R.E("SortExpressions", sorts));
                    }
                    SectionBreaks(details[0], "before,after");
                }
                else
                {
                    var children = details.Select((d, i) =>
                    {
                        XElement member = Static(d, null, false, toggle);
                        SectionBreaks(d, (i == 0 ? "before," : string.Empty) + (i == details.Count - 1 ? "after" : string.Empty));
                        return member;
                    }).ToList();
                    detailsMember = R.E("TablixMember", group, sorts.Count > 0 ? R.E("SortExpressions", sorts) : null, R.E("TablixMembers", children));
                }
                if (recordGroup != null)
                {
                    return R.E("TablixMember", recordGroup, R.E("TablixMembers", detailsMember));
                }
                if (area.RecordsPerPage <= 0)
                {
                    return detailsMember;
                }

                // "New page after N visible records": the records in groups of N (by their number in Crystal's record order,
                // a column of the query), a page break between the groups, the page numbers starting again there when the
                // details reset them. Bold Reports does not evaluate RowNumber in a group expression, so the query's row
                // number is used; RowNumber only when the query cannot number its rows.
                int n = area.RecordsPerPage;
                string count = n.ToString(CultureInfo.InvariantCulture);
                string rowField = _ctx.Data?.NextRowField();
                string pages = rowField != null
                    ? "=Ceiling(Fields!" + rowField + ".Value / " + count + ")"
                    : "=Ceiling(RowNumber(Nothing) / " + count + ")";
                string note = "a group of " + n + " records with a page break between the groups" +
                              (level > 0 ? "; counted over the whole table, where Crystal counts the records of each page" : string.Empty);
                if (rowField != null)
                {
                    details[0].Area.Take("Format/VisibleRecordNumberPerPage", "Group/GroupExpression " + pages + " + PageBreak Between", note);
                }
                else
                {
                    details[0].Area.Approx("Format/VisibleRecordNumberPerPage", "Group/GroupExpression " + pages + " + PageBreak Between",
                        note + "; the query cannot number its rows, and Bold Reports does not page on RowNumber");
                }
                var pageGroup = R.E("Group", new XAttribute("Name", _ctx.Names.Unique("Details_Pages", "Details")),
                    R.E("GroupExpressions", R.E("GroupExpression", pages)),
                    PageBreak("Between", null, area.Breaks.ResetPageNumber));
                return R.E("TablixMember", pageGroup, R.E("TablixMembers", detailsMember));
            }

            XElement Level(int level)
            {
                if (level == _groups.Count)
                {
                    return Details(level);
                }
                GroupInfo g = _groups[level];
                AreaFormat header = g.HeaderArea != null ? ReadArea(g.HeaderArea) : new AreaFormat();
                AreaFormat footer = g.FooterArea != null ? ReadArea(g.FooterArea) : new AreaFormat();
                string toggle = ParentToggle(level);

                var children = new List<XElement>();
                foreach (SectionSlot h in g.Headers)
                {
                    children.Add(Static(h, "After", header.RepeatHeader, toggle));
                }
                XElement inner = Level(level + 1);
                if (inner != null)
                {
                    children.Add(inner);
                }
                foreach (SectionSlot f in g.Footers)
                {
                    children.Add(Static(f, "Before", false, toggle));
                }

                // Page breaks: before the group header, after the group footer (area or first/last section).
                SectionSlot firstHeader = g.Headers.FirstOrDefault();
                SectionSlot lastFooter = g.Footers.LastOrDefault();
                SectionFormat firstHeaderFormat = firstHeader == null ? new SectionFormat() : PeekBreaks(firstHeader);
                SectionFormat lastFooterFormat = lastFooter == null ? new SectionFormat() : PeekBreaks(lastFooter);
                bool before = header.Breaks.BreakBefore || firstHeaderFormat.BreakBefore;
                bool after = footer.Breaks.BreakAfter || lastFooterFormat.BreakAfter;
                string condition = header.Breaks.BreakBeforeCondition ?? firstHeaderFormat.BreakBeforeCondition ?? footer.Breaks.BreakAfterCondition ?? lastFooterFormat.BreakAfterCondition;
                bool reset = footer.Breaks.ResetPageNumber || lastFooterFormat.ResetPageNumber;
                XElement breaks = before || after ? PageBreak(before && after ? "StartAndEnd" : before ? "Start" : "End", Not(condition), reset) : null;
                g.HeaderArea?.Take("Format/EnableNewPageBefore", "Group/PageBreak");
                g.FooterArea?.Take("Format/EnableNewPageAfter", "Group/PageBreak");
                g.FooterArea?.Take("Format/EnableResetPageNumberAfter", "Group/PageBreak/ResetPageNumber");
                g.HeaderArea?.Take("Format/EnableResetPageNumberAfter", "Group/PageBreak/ResetPageNumber");
                if (g.HeaderArea != null && g.HeaderArea.PeekBool("Format/EnableNewPageAfter"))
                {
                    g.HeaderArea.Approx("Format/EnableNewPageAfter", "Group/PageBreak", "a break between a group header and its records is not possible in RDL");
                }
                else
                {
                    g.HeaderArea?.Take("Format/EnableNewPageAfter", "Group/PageBreak");
                }
                if (g.FooterArea != null && g.FooterArea.PeekBool("Format/EnableNewPageBefore"))
                {
                    g.FooterArea.Approx("Format/EnableNewPageBefore", "Group/PageBreak", "a break between a group's records and its footer is not possible in RDL");
                }
                else
                {
                    g.FooterArea?.Take("Format/EnableNewPageBefore", "Group/PageBreak");
                }
                foreach (SectionSlot s in g.Headers.Concat(g.Footers))
                {
                    SectionBreaks(s, s == firstHeader ? "before" : s == lastFooter ? "after" : null);
                }

                var filters = new List<XElement>();
                if (g.DiscardOthers)
                {
                    filters.Add(R.E("Filter", R.E("FilterExpression", "=IsNothing(" + R.Body(g.Expression) + ")"), R.E("Operator", "Equal"),
                        R.E("FilterValues", R.E("FilterValue", new XAttribute("DataType", "Boolean"), "false"))));
                }
                if (level == _groups.Count - 1)
                {
                    string groupSelection = _ctx.Report.TextElement("GroupSelectionFormula");
                    _ctx.GroupSelection = groupSelection;
                    if (!string.IsNullOrWhiteSpace(groupSelection))
                    {
                        string e = _ctx.Formulas.Translate(groupSelection, FieldScopeMode.Row, "group selection");
                        if (e != null)
                        {
                            filters.Add(R.E("Filter", R.E("FilterExpression", e), R.E("Operator", "Equal"),
                                R.E("FilterValues", R.E("FilterValue", new XAttribute("DataType", "Boolean"), "true"))));
                            _ctx.Report.RecordText("GroupSelectionFormula", MapStatus.Mapped, "Group/Filters (innermost group)", e);
                        }
                        else
                        {
                            _ctx.Report.RecordText("GroupSelectionFormula", MapStatus.NoEquivalent, null, "group selection not translated: " + _ctx.Formulas.LastError);
                        }
                    }
                }

                // Crystal's group tree is RDL's document map.
                var group = R.E("Group", new XAttribute("Name", g.Name),
                    R.E("GroupExpressions", R.E("GroupExpression", g.Expression)),
                    R.E("DocumentMapLabel", g.DisplayName ?? g.Expression),
                    breaks,
                    filters.Count == 0 ? null : R.E("Filters", filters));
                // With N groups per page, the groups of a page are the group's instances inside one instance of the page
                // group, so a TopN/TopPercent filter there would count each page's groups: the page group keeps the top
                // groups instead (see GroupPages).
                int groupsPerPage = footer.GroupsPerPage > 0 ? footer.GroupsPerPage : header.GroupsPerPage;
                if (g.TopFilter != null && groupsPerPage <= 0)
                {
                    if (group.Element(R.Ns + "Filters") == null)
                    {
                        group.Add(R.E("Filters"));
                    }
                    group.Element(R.Ns + "Filters").Add(new XElement(g.TopFilter));
                }
                var member = R.E("TablixMember", group,
                    g.Sorts != null ? R.E("SortExpressions", g.Sorts.Select(s => new XElement(s)))
                    : g.SortExpression == null ? null : R.E("SortExpressions", R.E("SortExpression", R.E("Value", g.SortExpression), g.Direction == "Descending" ? R.E("Direction", "Descending") : null)),
                    R.E("TablixMembers", children),
                    header.KeepGroupTogether ? R.E("KeepTogether", "true") : null);
                return groupsPerPage > 0 ? GroupPages(level, g, member, groupsPerPage) : member;
            }

            // Crystal's page header above the details: the table's header rows, kept with the table and repeated on every
            // page it continues on.
            XElement HeaderRow(SectionSlot slot)
            {
                AreaFormat area = ReadArea(slot.Area);
                XElement rectangle = Row(slot, out SectionFormat format);
                string hidden = Or(area.Hidden, format.Hidden);
                foreach (string key in new[] { "Format/EnableNewPageBefore", "Format/EnableNewPageAfter", "Format/EnableResetPageNumberAfter" })
                {
                    slot.Section.Take(key, "TablixMember (header row)", "no page breaks in the table's header rows, as in a page header");
                }
                total += Math.Max(slot.Height, 1);
                if (_firstPageSplit)
                {
                    // Printed once, where the table starts on page 1 (Bold Reports' PDF export draws nothing of a
                    // rectangle in a row repeated on new pages); the pages after it get the page header.
                    if (_pageOneHeaders.Contains(slot))
                    {
                        hidden = null;
                        _ctx.Ledger?.Set(slot.Section.Find("Format/ConditionFormulas/crSectionAreaConditionFormulaTypeEnableSuppress/Text"), MapStatus.Mapped, "TablixMember (header row, printed once)",
                            "shown on page 1 only: a row of the data table above the details, printed once where the table starts on page 1", overwrite: true);
                        _ctx.Ledger?.Set(slot.Section.Find("Format/EnableSuppress"), MapStatus.Mapped, "TablixMember (header row, printed once)",
                            "suppressed on the pages after the first, which the row does not print on", overwrite: true);
                        _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "TablixRow/Height",
                            "page 1's page header section: a row of the data table above the details, printed once, below the report header", overwrite: true);
                    }
                    else
                    {
                        CopyToPageHeader(rectangle, slot);
                        _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "TablixRow/Height and PageHeader",
                            "the column headers: a row of the data table on page 1, below page 1's sections, and in the page header of the pages after it", overwrite: true);
                    }
                    return R.E("TablixMember", R.E("KeepWithGroup", "After"), hidden == null ? null : R.E("Visibility", R.E("Hidden", hidden)));
                }
                _ctx.Ledger?.Set(slot.Section.Find("Height"), MapStatus.Mapped, "TablixRow/Height",
                    "the data table's header row: Crystal's page header above the details, repeated at the top of every page", overwrite: true);
                return R.E("TablixMember", R.E("KeepWithGroup", "After"), R.E("RepeatOnNewPage", "true"),
                    hidden == null ? null : R.E("Visibility", R.E("Hidden", hidden)));
            }
            List<XElement> headerRows = _tableHeaders.Select(HeaderRow).ToList();

            XElement root = Level(0);
            height = total;

            // Bold Reports takes as a toggle item only a textbox that is a tablix cell's own content, not one inside the
            // cell's section rectangle. A tablix with drill-down sections therefore gets a narrow first column whose
            // textbox on the row of the toggling section shows the +/- icon (collapsed at first, as in Crystal).
            List<XElement> toggleItems = root?.DescendantsAndSelf(R.Ns + "ToggleItem").ToList() ?? new List<XElement>();
            double toggleWidth = toggleItems.Count == 0 ? 0 : 0.25 * R.TwipsPerInch;
            if (toggleItems.Count > 0)
            {
                var toggleNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (XElement row in rows)
                {
                    var inner = new HashSet<string>(row.Descendants(R.Ns + "Textbox").Select(t => (string)t.Attribute("Name")), StringComparer.Ordinal);
                    string toggled = toggleItems.Select(t => t.Value).FirstOrDefault(inner.Contains);
                    string textbox = toggled == null ? _ctx.Names.Unique("Toggle_Blank", "Textbox")
                        : toggleNames.TryGetValue(toggled, out string known) ? known : (toggleNames[toggled] = _ctx.Names.Unique(toggled + "_Toggle", "Textbox"));
                    row.Element(R.Ns + "TablixCells").AddFirst(ToggleCell(textbox, toggled != null));
                }
                foreach (XElement item in toggleItems)
                {
                    item.Value = toggleNames[item.Value];
                }
            }
            ToggleColumn = toggleWidth;
            string name = _ctx.Names.Unique(_ctx.IsSubreport ? "Subreport_Data" : "Report_Data", "Report_Data");
            var tablix = R.E("Tablix", new XAttribute("Name", name),
                R.E("TablixBody",
                    R.E("TablixColumns", toggleWidth > 0 ? R.E("TablixColumn", R.E("Width", R.Inches(toggleWidth))) : null, R.E("TablixColumn", R.E("Width", R.Inches(width)))),
                    R.E("TablixRows", rows)),
                R.E("TablixColumnHierarchy", R.E("TablixMembers", toggleWidth > 0 ? R.E("TablixMember") : null, R.E("TablixMember"))),
                R.E("TablixRowHierarchy", R.E("TablixMembers", headerRows, root)),
                R.E("DataSetName", _ctx.DataSetName),
                R.E("Top", R.Inches(top)),
                R.E("Left", "0in"),
                R.E("Height", R.Inches(total)),
                R.E("Width", R.Inches(width + toggleWidth)),
                R.E("Style", R.E("Border", R.E("Style", "None"))));
            return tablix;
        }

        /// <summary>A cell of the drill-down toggle column: blank, or showing the +/- icon of the row it toggles.</summary>
        static XElement ToggleCell(string name, bool image) =>
            R.E("TablixCell", R.E("CellContents",
                R.E("Textbox", new XAttribute("Name", name), R.E("CanGrow", "false"), R.E("KeepTogether", "true"),
                    R.E("Paragraphs", R.E("Paragraph", R.E("TextRuns", R.E("TextRun", R.E("Value", ""), R.E("Style"))), R.E("Style"))),
                    image ? R.E("ToggleImage", R.E("InitialState", "false")) : null,
                    R.E("Style", R.E("Border", R.E("Style", "None"))))));

        /// <summary>The page-break settings of a section, read without recording (they are recorded by SectionBreaks).</summary>
        static SectionFormat PeekBreaks(SectionSlot slot) => new SectionFormat
        {
            BreakBefore = slot.Section.PeekBool("Format/EnableNewPageBefore"),
            BreakAfter = slot.Section.PeekBool("Format/EnableNewPageAfter"),
            ResetPageNumber = slot.Section.PeekBool("Format/EnableResetPageNumberAfter"),
        };

        /// <summary>Records a data section's page breaks: carried by the group when the section is the group's first/last.</summary>
        /// <param name="slot">The data section.</param>
        /// <param name="edge">"before" and/or "after" (comma-separated): the edges of the group the section is on.</param>
        static void SectionBreaks(SectionSlot slot, string edge)
        {
            CNode s = slot.Section;
            edge = edge ?? string.Empty;
            if (s.PeekBool("Format/EnableNewPageBefore") && !edge.Contains("before"))
            {
                s.Approx("Format/EnableNewPageBefore", "Group/PageBreak", "RDL cannot break the page inside a row group; break not applied");
            }
            else
            {
                s.Take("Format/EnableNewPageBefore", "Group/PageBreak");
            }
            if (s.PeekBool("Format/EnableNewPageAfter") && !edge.Contains("after"))
            {
                s.Approx("Format/EnableNewPageAfter", "Group/PageBreak", "RDL cannot break the page inside a row group; break not applied");
            }
            else
            {
                s.Take("Format/EnableNewPageAfter", "Group/PageBreak");
            }
            s.Take("Format/EnableResetPageNumberAfter", "Group/PageBreak/ResetPageNumber");
        }
    }
}
