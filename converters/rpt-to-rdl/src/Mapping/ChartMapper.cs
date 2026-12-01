using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Crystal chart (ChartDefinition + ChartStyle) → RDL Chart.</summary>
    internal sealed class ChartMapper
    {
        readonly MapContext _ctx;

        public ChartMapper(MapContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>What a Crystal chart style and subtype draw, in RDL terms.</summary>
        sealed class ChartKind
        {
            public string Type = "Column", Subtype = "Plain";
            public string Note;            // why the RDL chart differs from Crystal's drawing; null when it does not
            public bool ThreeD;            // drawn in 3D
            public bool Depth;             // true 3D riser/surface: series in rows along a depth axis
            public bool Markers;           // line and scatter markers
            public bool DualAxis;          // part of the series on a secondary value axis
            public bool PointLabels;       // scatter with labels
            public bool Multiple;          // one pie/doughnut per value of the second group field
            public bool Proportional;      // multiple pies sized in proportion to their totals
            public string Roles = "Y";     // Y | XY | Bubble | Stock | Range: what each summarized value is
            public bool OpenClose;         // stock chart with open and close values
            public string Stack;           // line charts: Stacked | Percent
            public string DrawingStyle;    // column drawing style for riser shapes
            public bool Histogram;
            public bool Scalar;            // numeric category axis
            public string RadarStyle;      // polar and radar charts: Line (with markers) | Area
            public bool Bars => Type == "Column" || Type == "Bar";
            public bool Pie => Type == "Shape" && Subtype != "Funnel";
        }

        sealed class Value
        {
            public string Name, Expression;
            public CNode Node;
        }

        public XElement Map(CNode item, SectionSlot slot, Placement p, Action<XElement, XElement> applyFormat)
        {
            string name = p.Name;
            CNode definition = item.Obj("ChartDefinition");
            CNode style = item.Obj("ChartStyle");
            string where = slot.Name + "/" + name;

            if (_ctx.DataSetName == null || definition == null)
            {
                item.Rest(MapStatus.NoEquivalent, "Rectangle", "chart without data");
                return R.E("Rectangle", new XAttribute("Name", name), R.E("ReportItems"),
                    R.E("Top", R.Inches(p.Top)), R.E("Left", R.Inches(p.Left)), R.E("Height", R.Inches(p.Height)), R.E("Width", R.Inches(p.Width)));
            }

            string type = style?.Peek("Type") ?? "crChartStyleTypeBar";
            bool vertical = style?.PeekBool("IsVerticalBar", true) ?? true;
            int subtype = (int)(style?.PeekNumber("Subtype") ?? 0);
            bool gauge = type.EndsWith("Gauge", StringComparison.Ordinal);
            ChartKind kind = Decode(type, vertical, subtype);

            definition.Take("ChartType", "Chart data scope", "a detail/group/cross-tab chart summarizes the rows of the section it sits in");
            item.Take("ChartGroupIndex", "Chart data scope", "the chart sits in its section; its data is the rows of the containing group");
            item.Take("ChartReportArea", "Chart data scope", "the chart sits in its section; its data is the rows of the containing group");

            // Category (and series) groups: the "on change of" fields.
            var conditions = definition.Items("ConditionFields").ToList();
            var groupExpressions = new List<string>();
            var groupLabels = new List<string>();
            var groupSorts = new List<List<XElement>>();
            // A multiple pie or doughnut: one chart per value of the second "on change of" field (see MultiplePies).
            string pieExpression = null, pieLabel = null;
            List<XElement> pieSorts = null;
            foreach (CNode condition in conditions)
            {
                string formula = condition.Peek("FormulaForm");
                string expression = _ctx.Formulas.Translate(formula, FieldScopeMode.Row, where + " category");
                string label = null;
                // A date the report groups by period (annually, monthly...) is charted by that period, as the group is: the
                // period a value summarizes over ("Sum (fld, {date}, "annually")") picks it when the field has several.
                // Its label is the year for a yearly group, as Crystal writes it, else the period's first day.
                if (expression != null && formula != null && _ctx.GroupPeriods.TryGetValue(formula, out var periods) && periods.Count > 0)
                {
                    string summaries = string.Join(" ", definition.Items("DataFields").Select(d => d.Peek("FormulaForm") ?? string.Empty));
                    var period = periods.FirstOrDefault(pr => summaries.IndexOf(formula + ", \"" + pr.keyword + "\"", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (period.expression == null)
                    {
                        period = periods[0];
                    }
                    expression = period.expression;
                    label = period.keyword == "annually" ? "=Year(" + R.Body(expression) + ")" : "=FormatDateTime(" + R.Body(expression) + ", DateFormat.ShortDate)";
                }
                // A chart on a group sorted by a summary (TopN with its others group) shows the groups as the report does.
                List<XElement> sorts = null;
                if (expression != null && formula != null && _ctx.GroupOrders.TryGetValue(formula, out var order))
                {
                    expression = order.expression;
                    sorts = order.sorts;
                }
                if (expression == null)
                {
                    condition.None("FormulaForm", "chart group field not translated: " + _ctx.Formulas.LastError);
                }
                else if (groupExpressions.Count == 1 && kind.Type == "Shape" && !gauge && kind.Multiple && pieExpression == null)
                {
                    pieExpression = expression;
                    pieLabel = sorts == null ? label ?? expression : expression;
                    pieSorts = sorts;
                    condition.Approx("FormulaForm", "Tablix/TablixColumnHierarchy/TablixMember/Group (one chart per group value)", MultipleNote(kind.Subtype.ToLowerInvariant()));
                }
                else if (groupExpressions.Count == 1 && kind.Type == "Shape" && !gauge)
                {
                    condition.Approx("FormulaForm", "ChartCategoryHierarchy",
                        "a " + kind.Subtype.ToLowerInvariant() + " shows one series: the second group field is summed into the first");
                }
                else
                {
                    condition.Take("FormulaForm", groupExpressions.Count == 0 ? "ChartCategoryHierarchy/Group" : "ChartSeriesHierarchy/Group", expression);
                    groupExpressions.Add(expression);
                    groupLabels.Add(sorts == null ? label ?? expression : expression);
                    groupSorts.Add(sorts);
                }
                condition.Rest(MapStatus.Mapped, "Chart group", "field definition of the chart group");
            }

            // Values: the summarized fields ("for each record" charts plot the field values, one point per record).
            var dataFields = definition.Items("DataFields").ToList();
            bool detailRows = conditions.Count == 0 && dataFields.Any(d => !IsSummary(d));
            var values = new List<Value>();
            foreach (CNode data in dataFields)
            {
                string summarized = data.Peek("SummarizedField/FormulaForm") ?? data.Peek("FormulaForm");
                string field = _ctx.Formulas.Translate(summarized, FieldScopeMode.Row, where + " value");
                string function;
                if (IsSummary(data))
                {
                    string operation = data.Peek("Operation") ?? "crSummaryOperationSum";
                    function = Aggregate(operation);
                    if (function == null)
                    {
                        data.Rest(MapStatus.NoEquivalent, null, "summary " + operation + " has no RDL aggregate");
                        continue;
                    }
                    data.Take("Operation", "ChartDataPointValues aggregate", function);
                }
                else if (detailRows)
                {
                    function = null;
                }
                else
                {
                    // Gantt charts take start and end date fields per task: the earliest start and the latest end.
                    function = kind.Roles == "Range" ? (values.Count == 0 ? "Min" : "Max") : "Sum";
                }
                if (field == null)
                {
                    data.Rest(MapStatus.NoEquivalent, null, "chart value not translated: " + _ctx.Formulas.LastError);
                    continue;
                }
                string body = R.Body(field);
                string expression = function == null ? "=" + body : "=" + function + "(" + body + ")";
                if (data.PeekBool("IsPercentageSummary") && function != null)
                {
                    // Percentage of the chart's grand total, in percent units like Crystal's.
                    expression = "=100 * CDbl(" + function + "(" + body + ")) / CDbl(" + function + "(" + body + ", " + R.Quote(name) + "))";
                    data.Take("IsPercentageSummary", "ChartDataPointValues", "share of the chart total, in percent");
                }
                values.Add(new Value { Name = _ctx.Names.Unique(name + "_" + (data.Peek("Name") ?? "Value"), "Series"), Expression = expression, Node = data });
            }
            if (values.Count == 0)
            {
                values.Add(new Value { Name = _ctx.Names.Unique(name + "_Count", "Series"), Expression = "=Count(1)" });
            }

            if (gauge)
            {
                foreach (Value v in values)
                {
                    v.Node?.Rest(MapStatus.Mapped, "RadialPointer/GaugeInputValue", "one pointer per summarized value");
                }
                definition.Rest(MapStatus.Mapped, "GaugePanel", "chart definition");
                return Gauge(item, p, style, values, groupExpressions.Count > 0, applyFormat);
            }

            string category = groupExpressions.FirstOrDefault();
            string seriesGroup = groupExpressions.Skip(1).FirstOrDefault();
            string categoryLabel = groupLabels.FirstOrDefault();
            string seriesLabel = groupLabels.Skip(1).FirstOrDefault();
            // Crystal colours the bars of a one-value bar chart by category and lists the categories in the legend: the
            // series are grouped by the category too, so each category is a series with its own palette colour and legend
            // entry, drawn over its own category rather than beside the others.
            bool byCategory = (kind.Type == "Column" || kind.Type == "Bar") && category != null && seriesGroup == null && values.Count == 1;
            // Side by side, though, it is RDL's plain column (bar) chart: one series whose bars take their category's palette
            // colour. Bold Reports places each series' bar in its own slot of every category (its side-by-side placement
            // has no off switch in a flat chart), so one series per category would draw each bar as an off-centre sliver.
            bool colorByCategory = byCategory && kind.Subtype == "Plain";
            if (colorByCategory)
            {
                byCategory = false;
            }

            // Type and subtype
            if (pieExpression != null && kind.Proportional && kind.Note == null)
            {
                kind.Note = "multiple proportional " + kind.Subtype.ToLowerInvariant() + "s: each is drawn the size of its cell, not in proportion to its total";
            }
            string typeNote = kind.Note;
            if (kind.Stack != null && seriesGroup != null)
            {
                typeNote = "RDL line charts do not stack: the series of each group value are drawn unstacked";
            }
            if (style != null)
            {
                if (typeNote == null)
                {
                    style.Take("Type", "ChartSeries/Type", kind.Type);
                    style.Take("Subtype", "ChartSeries/Subtype", kind.Subtype + (kind.ThreeD ? ", 3D" : string.Empty) + (kind.Stack != null ? ", " + kind.Stack.ToLowerInvariant() + " (cumulative values)" : string.Empty));
                }
                else
                {
                    style.Take("Type", "ChartSeries/Type", kind.Type);
                    style.Approx("Subtype", "ChartSeries/Subtype", typeNote);
                }
                if (kind.Bars)
                {
                    style.Take("IsVerticalBar", "ChartSeries/Type", kind.Type);
                }
                else
                {
                    style.NotApplicable("IsVerticalBar", "orientation applies to bar charts");
                }
            }

            // The template's text sizes are shares (1/32767) of the chart height; the size written is scaled to the chart's height
            // at the end, as the chart style's fonts are.
            string TemplatePoints(string units) => double.TryParse(units, NumberStyles.Integer, CultureInfo.InvariantCulture, out double u)
                ? R.Points(Math.Round(u / 32767 * (p.Height / R.TwipsPerPoint) / TextScale(p.Height), 1)) : null;

            string Font(string path, XElement target)
            {
                if (style != null)
                {
                    Styles.ApplyFont(style, "TextOptions/" + path, target, "Chart");
                }
                return null;
            }

            // Data labels. Crystal's "show label" shows the series label; the chart template, when recovered, holds what
            // the labels show (the runtime reports a combination such as series label and value as an undocumented number).
            CNode template = item.Obj("ChartTemplate");
            string templateLabels = kind.Pie ? null : template?.Peek("DataLabels");
            string pointValue = style?.Peek("ChartDataPoint") ?? "crChartDataPointNone";
            string point = pointValue.Replace("crChartDataPoint", string.Empty);
            bool showValue = point == "ShowValue", showSeries = point == "ShowLabel";
            if (templateLabels != null)
            {
                showValue = templateLabels.Contains("Value");
                showSeries = templateLabels.Contains("SeriesName");
                template.Take("DataLabels", "ChartDataLabel/Visible+Label", templateLabels);
                style?.Take("ChartDataPoint", "ChartDataLabel", "what the labels show is read from the chart template: " + templateLabels);
            }
            else if (point == "None" || showValue || showSeries)
            {
                style?.Take("ChartDataPoint", "ChartDataLabel", showSeries ? "the series label, as Crystal's preview shows it" : null);
            }
            else
            {
                style?.None("ChartDataPoint", "data-point setting " + pointValue + " is not one the runtime documents (None, ShowLabel, ShowValue) and the chart template does not say what it shows: no labels");
            }
            string valueFormat = NumberFormat(style?.Peek("DataValueNumberFormat"));
            if (template?.Peek("DataLabelNumberFormat") == "General")
            {
                valueFormat = null;
                template.Take("DataLabelNumberFormat", "ChartDataLabel/Style/Format", "no number format in the chart template: the plain number");
                style?.NotApplicable("DataValueNumberFormat", "the chart template sets no number format for the data labels");
            }
            else
            {
                style?.Take("DataValueNumberFormat", "ChartDataLabel/Style/Format");
                template?.Take("DataLabelNumberFormat", "ChartDataLabel/Style/Format", "the chart style's number format");
            }
            var labelStyle = R.E("Style");
            string labelFont = template?.Peek("DataLabelFont");
            if (labelFont != null)
            {
                // The labels' font is the template's; the chart style's data label font is the value axis labels' font.
                Styles.Set(labelStyle, "FontFamily", template.Take("DataLabelFont", "ChartDataLabel/Style/FontFamily"));
                Styles.Set(labelStyle, "FontSize", TemplatePoints(template.Take("DataLabelFontSize", "ChartDataLabel/Style/FontSize", "the template's size, a share of the chart height")));
                Styles.Set(labelStyle, "Color", template.Take("DataLabelColor", "ChartDataLabel/Style/Color"));
            }
            else
            {
                Font("DataLabelFont", labelStyle);
            }
            if (valueFormat != null)
            {
                Styles.Set(labelStyle, "Format", valueFormat);
            }
            // Where the labels sit. Crystal's "Labels location" is not exposed by the runtime (not in the RAS chart style, the
            // print engine's graph options or the chart template: no record of the template moves the labels when changed),
            // so the labels go where Crystal draws them on a flat bar chart: at the base of each bar, inside it.
            string labelPosition = (showValue || showSeries) && !kind.Depth && !kind.PointLabels
                ? (kind.Type == "Column" ? "Bottom" : kind.Type == "Bar" ? "Left" : null)
                : null;
            XElement DataLabel(Series s, string valueName)
            {
                if (kind.PointLabels)
                {
                    // Scatter "with labels": each point is labelled with its group value.
                    return R.E("ChartDataLabel", new XElement(labelStyle), R.E("Label", category ?? "#VALX"), R.E("Visible", "true"));
                }
                if (!showValue && !showSeries)
                {
                    return R.E("ChartDataLabel", new XElement(labelStyle), R.E("Visible", "false"));
                }
                XElement position = labelPosition == null ? null : R.E("Position", labelPosition);
                if (!showSeries)
                {
                    return R.E("ChartDataLabel", new XElement(labelStyle), R.E("UseValueAsLabel", "true"), R.E("Visible", "true"), position);
                }
                // The series label: the series group's value, else the value's name as Crystal writes it ("Sum of Freight").
                string name = seriesGroup != null && !byCategory ? R.Body(seriesLabel) : R.Quote(valueName);
                string value = R.Body((s.Values.Element(R.Ns + "Y") ?? s.Values.Elements().First()).Value);
                string text = showValue ? name + " & \" \" & " + (valueFormat == null ? "CStr(" + value + ")" : "Format(" + value + ", " + R.Quote(valueFormat) + ")") : name;
                return R.E("ChartDataLabel", new XElement(labelStyle), R.E("Label", "=" + text), R.E("Visible", "true"), position);
            }

            // Hierarchies
            XElement categoryMembers;
            if (category != null)
            {
                List<XElement> categorySorts = groupSorts.FirstOrDefault();
                categoryMembers = R.E("ChartMembers", R.E("ChartMember",
                    R.E("Group", new XAttribute("Name", _ctx.Names.Unique(name + "_Category", "Category")), R.E("GroupExpressions", R.E("GroupExpression", category))),
                    categorySorts != null ? R.E("SortExpressions", categorySorts.Select(s => new XElement(s))) : R.E("SortExpressions", R.E("SortExpression", R.E("Value", category))),
                    R.E("Label", categoryLabel)));
            }
            else if (detailRows)
            {
                // A group without group expressions: one category per record.
                categoryMembers = R.E("ChartMembers", R.E("ChartMember", R.E("Group", new XAttribute("Name", _ctx.Names.Unique(name + "_Records", "Category"))), R.E("Label", "")));
            }
            else
            {
                categoryMembers = R.E("ChartMembers", R.E("ChartMember", R.E("Label", "")));
            }

            // Series: one per plotted value; XY, bubble, stock and Gantt charts read several values per point.
            var series = BuildSeries(kind, values, seriesGroup == null);
            string valueTitle = style?.Take("TextOptions/DataTitle", "ChartValueAxes/ChartAxis/ChartAxisTitle/Caption");
            // A value's legend entry is named as Crystal names it ("Sum of Freight").
            var crystalNames = values.ToDictionary(v => v.Name, v => SeriesName(v.Node) ?? v.Name);
            XElement[] staticSeries = series.Select(s => R.E("ChartMember", R.E("Label", R.Literal(series.Count == 1 && valueTitle != null ? valueTitle
                : crystalNames.TryGetValue(s.Name, out string crystalName) ? crystalName : s.Name)))).ToArray();
            XElement SeriesGroup(string expression, string label) => R.E("ChartMembers", R.E("ChartMember",
                R.E("Group", new XAttribute("Name", _ctx.Names.Unique(name + "_Series", "Series")), R.E("GroupExpressions", R.E("GroupExpression", expression))),
                R.E("SortExpressions", R.E("SortExpression", R.E("Value", expression))),
                series.Count > 1 ? R.E("ChartMembers", staticSeries) : null,
                R.E("Label", label)));
            XElement seriesMembers = byCategory ? SeriesGroup(category, categoryLabel) : seriesGroup == null ? R.E("ChartMembers", staticSeries) : SeriesGroup(seriesGroup, seriesLabel);
            definition.Rest(MapStatus.Mapped, "Chart", "chart definition");

            // Bars, markers, slices and the legend text of pies
            string barWidth = null;
            string marker = null, markerSize = null;
            string legendText = null;
            if (style != null)
            {
                if (kind.Bars)
                {
                    barWidth = BarWidth(style.Take("BarSize", "ChartSeries/CustomProperties/PointWidth"));
                }
                else
                {
                    style.NotApplicable("BarSize", "bar width applies to bar charts");
                }
                if (kind.Markers)
                {
                    marker = Marker(style.Take("MarkerShape", "ChartMarker/Type"));
                    string size = style.Peek("MarkerSize") ?? string.Empty;
                    markerSize = MarkerSize(size);
                    if (size.StartsWith("crMarkerSize", StringComparison.Ordinal))
                    {
                        style.Take("MarkerSize", "ChartMarker/Size");
                    }
                    else
                    {
                        style.Approx("MarkerSize", "ChartMarker/Size", "marker size " + size + " is not one the runtime documents (Small to Large): drawn " + markerSize);
                    }
                }
                else
                {
                    style.NotApplicable("MarkerShape", "this chart type draws no markers");
                    style.NotApplicable("MarkerSize", "this chart type draws no markers");
                }
                string layout = (style.Peek("LegendLayout") ?? string.Empty).Replace("crLegendLayout", string.Empty);
                if (kind.Type != "Shape")
                {
                    style.NotApplicable("LegendLayout", "legend layout applies to pie, doughnut and funnel charts");
                }
                else if (layout == "Percentage" || layout == "Amount")
                {
                    // Bold Reports' viewer prints the placeholders of a legend text (#VALX #PERCENT) as they are, so the
                    // legend keeps the category names only.
                    style.Approx("LegendLayout", "ChartLegend", "entries show the category; Bold Reports does not fill #VALX/#PERCENT in a legend text, so the " + layout.ToLowerInvariant() + " is not in the legend");
                }
                else
                {
                    style.Approx("LegendLayout", "ChartLegend", "custom legend layout (set in the chart template): entries show the category");
                }
            }

            // Bold Reports draws a radar chart's markers only with a colour: the series colour of the template's palette.
            var seriesColors = template?.Items("SeriesColors").Select(c => c.Peek("Color")).Where(c => c != null).ToList() ?? new List<string>();
            // A side-by-side bar of one value: each bar coloured by its category, in category order, from the chart's palette
            // (the template's series colours, else the BrightPastel palette the chart is given); a black-and-white chart
            // stays in its grey.
            XElement pointStyle = R.E("Style");
            if (colorByCategory && !(style?.Peek("ChartColor") ?? string.Empty).EndsWith("BW", StringComparison.Ordinal))
            {
                string[] categoryColors = seriesColors.Count > 0 ? seriesColors.ToArray() : BrightPastel;
                string function = _ctx.Context.RegisterCodeFunction("CategoryColor", n =>
                    "    ' The palette colour of a chart category, in the order the categories are drawn (Crystal colours a one-value bar chart's bars so).\r\n" +
                    "    Public Function " + n + "(ByVal category As Object) As String\r\n" +
                    "        Static colors As New System.Collections.Generic.Dictionary(Of String, String)\r\n" +
                    "        Dim palette() As String = {" + string.Join(", ", categoryColors.Select(c => "\"" + c + "\"")) + "}\r\n" +
                    "        Dim key As String = If(category Is Nothing OrElse IsDBNull(category), \"\", CStr(category))\r\n" +
                    "        If Not colors.ContainsKey(key) Then colors(key) = palette(colors.Count Mod palette.Length)\r\n" +
                    "        Return colors(key)\r\n" +
                    "    End Function\r\n", null);
                pointStyle = R.E("Style", R.E("Color", "=Code." + function + "(" + R.Body(category) + ")"));
            }
            var dataSeries = series.Select((s, index) =>
            {
                var customProperties = new List<XElement>();
                if (kind.RadarStyle != null)
                {
                    // Crystal's radar grid is drawn with circles.
                    customProperties.Add(CustomProperty(kind.Subtype == "Plain" ? "PolarDrawingStyle" : "RadarDrawingStyle", kind.RadarStyle));
                    customProperties.Add(CustomProperty("AreaDrawingStyle", "Circle"));
                }
                if (barWidth != null)
                {
                    customProperties.Add(CustomProperty("PointWidth", barWidth));
                }
                if (kind.DrawingStyle != null)
                {
                    customProperties.Add(CustomProperty("DrawingStyle", kind.DrawingStyle));
                }
                if (kind.Histogram)
                {
                    customProperties.Add(CustomProperty("ShowColumnAs", "Histogram"));
                }
                XElement chartMarker = kind.Markers
                    ? R.E("ChartMarker", R.E("Type", kind.Roles == "Bubble" ? "Circle" : marker), kind.Roles == "Bubble" ? null : R.E("Size", markerSize),
                        R.E("Style", kind.Type == "Polar" && seriesColors.Count > 0 && seriesGroup == null ? R.E("Color", seriesColors[index % seriesColors.Count]) : null))
                    : kind.Type == "Line" ? R.E("ChartMarker", R.E("Type", "None"), R.E("Style")) : R.E("ChartMarker", R.E("Style"));
                return R.E("ChartSeries", new XAttribute("Name", s.Name),
                    R.E("ChartDataPoints", R.E("ChartDataPoint",
                        s.Values,
                        DataLabel(s, crystalNames.TryGetValue(s.Name, out string crystalName) ? crystalName : s.Name),
                        new XElement(pointStyle),
                        chartMarker,
                        R.E("DataElementOutput", "Output"),
                        legendText == null ? null : R.E("ChartItemInLegend", R.E("LegendText", legendText)))),
                    customProperties.Count == 0 ? null : R.E("CustomProperties", customProperties),
                    R.E("Type", kind.Type),
                    R.E("Subtype", kind.Subtype),
                    R.E("Style"),
                    R.E("ValueAxisName", s.Secondary ? "Secondary" : "Primary"),
                    R.E("CategoryAxisName", "Primary"));
            }).ToList();

            // Axes
            var categoryAxisStyle = R.E("Style");
            Font("GroupLabelFont", categoryAxisStyle);
            var categoryTitleStyle = R.E("Style");
            Font("GroupTitleFont", categoryTitleStyle);
            string groupTitle = style?.Take("TextOptions/GroupTitle", "ChartCategoryAxes/ChartAxis/ChartAxisTitle/Caption");
            var valueAxisStyle = R.E("Style");
            Font("DataLabelFont", valueAxisStyle);
            var valueTitleStyle = R.E("Style");
            Font("DataTitleFont", valueTitleStyle);

            (bool categoryMajor, bool categoryMinor) = Grid(style?.Take("GroupAxisXGridLine", "ChartCategoryAxes/ChartAxis/ChartMajorGridLines+ChartMinorGridLines/Enabled"));
            Scale primary = ValueScale(style, "Y", "AxisYGridLine", "ChartValueAxes/ChartAxis[Primary]");
            Scale secondary = null;
            if (kind.DualAxis)
            {
                secondary = ValueScale(style, "Y2", "AxisY2GridLine", "ChartValueAxes/ChartAxis[Secondary]");
            }
            else if (style != null)
            {
                foreach (string key in new[] { "Y2AutoRange", "Y2AutoScale", "Y2DivisionMethod", "Y2ManualDivision", "Y2MaxValue", "Y2MinValue", "Y2NumberFormat", "AxisY2GridLine" })
                {
                    style.NotApplicable(key, "secondary value axis: only the dual-axis subtypes draw it");
                }
            }
            if (style != null)
            {
                foreach (string key in new[] { "SeriesAutoRange", "SeriesAutoScale", "SeriesAxisGridLine", "SeriesDivisionMethod", "SeriesManualDivision", "SeriesMaxValue", "SeriesMinValue", "SeriesNumberFormat" })
                {
                    if (kind.Depth)
                    {
                        style.Approx(key, "ChartArea/ChartThreeDProperties", "RDL 3D charts lay the series out in depth rows but have no series-axis scale");
                    }
                    else
                    {
                        style.NotApplicable(key, "series (depth) axis of 3D riser and surface charts");
                    }
                }
            }
            if (primary.Format != null)
            {
                Styles.Set(valueAxisStyle, "Format", primary.Format);
            }

            // Which grid lines show: Crystal's Chart Options dialog (Gridlines tab: group axis and data axis, major and minor),
            // which the chart template holds and Crystal draws from (checked: a chart whose dialog and template have both
            // axes' grid lines, while its ChartStyle has none on the group axis, is drawn with both). ChartStyle's grid
            // settings (above) decide only for a chart without a recovered template.
            bool templateAxes = template != null && !kind.Pie && !kind.Depth;
            (bool, bool) TemplateGrid(string axis, string styleKey, string target, bool major, bool minor)
            {
                string grid = templateAxes ? template.Peek(axis + "GridLines") : null;
                if (grid == null)
                {
                    return (major, minor);
                }
                (bool templateMajor, bool templateMinor) = (grid == "Major" || grid == "Both", grid == "Minor" || grid == "Both");
                template.Take(axis + "GridLines", target + "/ChartMajorGridLines+ChartMinorGridLines/Enabled", grid + " (the Chart Options dialog's grid lines)");
                if (style != null && (templateMajor != major || templateMinor != minor))
                {
                    _ctx.Ledger?.Set(style.Element.Descendants("Value").FirstOrDefault(v => (string)v.Attribute("key") == styleKey), MapStatus.NotApplicable, null,
                        "the Chart Options dialog's grid lines (the chart template: " + grid + ") decide, as Crystal draws them", overwrite: true);
                }
                return (templateMajor, templateMinor);
            }
            (categoryMajor, categoryMinor) = TemplateGrid("Category", "GroupAxisXGridLine", "ChartCategoryAxes/ChartAxis", categoryMajor, categoryMinor);
            (primary.Major, primary.Minor) = TemplateGrid("Value", "AxisYGridLine", "ChartValueAxes/ChartAxis[Primary]", primary.Major, primary.Minor);
            XElement categoryGrid = templateAxes ? TemplateBorder(template, "CategoryGridLine", "ChartCategoryAxes/ChartAxis/ChartMajorGridLines/Style/Border", null) : null;
            XElement valueGrid = templateAxes ? TemplateBorder(template, "ValueGridLine", "ChartValueAxes/ChartAxis/ChartMajorGridLines/Style/Border", null) : null;
            bool labelAngles = templateAxes && kind.Type != "Polar";
            string categoryAngle = labelAngles ? LabelAngle(template, "CategoryLabelAngle", "ChartCategoryAxes/ChartAxis/Angle", true) : null;
            string valueAngle = labelAngles ? LabelAngle(template, "ValueLabelAngle", "ChartValueAxes/ChartAxis/Angle", false) : null;
            if (templateAxes && !labelAngles)
            {
                template.NotApplicable("CategoryLabelAngle", "a radar chart writes its category labels around the circle");
                template.NotApplicable("ValueLabelAngle", "a radar chart writes its value labels along the radius");
            }

            // The chart options' minor grid lines → RDL minor grid lines (dotted, as Crystal draws them lighter than the major ones),
            // with minor tick marks across the axis line as Crystal also draws them.
            XElement Axis(string axisName, XElement axisStyle, string title, XElement titleStyle, bool major, bool minor, string min, string max, string step, bool scalar, bool opposite,
                XElement gridBorder = null, string angle = null) =>
                R.E("ChartAxis", new XAttribute("Name", axisName),
                    axisStyle,
                    R.E("ChartAxisTitle", R.E("Caption", R.Literal(title ?? string.Empty)), titleStyle),
                    R.E("ChartMajorGridLines", R.E("Enabled", major ? "True" : "False"), R.E("Style", gridBorder ?? R.E("Border", R.E("Color", "Gainsboro")))),
                    R.E("ChartMinorGridLines", R.E("Enabled", minor ? "True" : "False"), R.E("Style", MinorGridBorder(gridBorder))),
                    R.E("ChartMajorTickMarks", R.E("Enabled", "Auto"), R.E("Type", "Outside"), R.E("Style"), R.E("Length", "1")),
                    R.E("ChartMinorTickMarks", R.E("Enabled", minor ? "True" : "Auto"), R.E("Type", "Outside"), R.E("Style"), R.E("Length", "0.5")),
                    R.E("CrossAt", "NaN"),
                    R.E("Location", opposite ? "Opposite" : "Default"),
                    R.E("Minimum", min),
                    R.E("Maximum", max),
                    step == null ? null : R.E("Interval", step),
                    scalar ? R.E("Scalar", "true") : null,
                    angle == null ? null : R.E("Angle", angle),
                    angle == null ? null : R.E("LabelsAutoFitDisabled", "true"),
                    R.E("ChartAxisScaleBreak", R.E("Enabled", "false"), R.E("Style")));

            var valueAxes = R.E("ChartValueAxes", Axis("Primary", valueAxisStyle, valueTitle, valueTitleStyle, primary.Major, primary.Minor, primary.Minimum, primary.Maximum, primary.Interval, false, false, valueGrid, valueAngle));
            // The designer expects a Secondary axis next to each Primary one (it shows only when a series uses it).
            var secondaryStyle = new XElement(valueAxisStyle);
            if (secondary != null)
            {
                Styles.Set(secondaryStyle, "Format", secondary.Format);
                valueAxes.Add(Axis("Secondary", secondaryStyle, null, R.E("Style"), secondary.Major, secondary.Minor, secondary.Minimum, secondary.Maximum, secondary.Interval, false, true));
            }
            else
            {
                valueAxes.Add(Axis("Secondary", secondaryStyle, null, R.E("Style"), false, false, "NaN", "NaN", null, false, true));
            }
            bool scalarCategory = kind.Scalar || kind.Roles == "XY" || kind.Roles == "Bubble";

            // The chart frame, plot area and legend fills and borders of the chart template.
            string chartBackground = template?.Peek("ChartBackground");
            template?.Take("ChartBackground", "Chart/Style/BackgroundColor", chartBackground == "None" ? "no fill" : null);
            var areaStyle = R.E("Style", R.E("BackgroundGradientType", "None"));
            const string AreaNote = "RDL's chart area also holds the axes, their labels and titles; Crystal fills only the plot inside the axes";
            string plotBackground = template?.Peek("PlotAreaBackground");
            if (plotBackground == "None")
            {
                // No fill: the chart frame shows through (Bold Reports fills a chart area without a colour white).
                Styles.Set(areaStyle, "BackgroundColor", chartBackground == "None" ? null : chartBackground);
                template.Take("PlotAreaBackground", "ChartArea/Style/BackgroundColor", "no fill: the chart background shows through");
            }
            else if (plotBackground != null)
            {
                Styles.Set(areaStyle, "BackgroundColor", plotBackground);
                template.Approx("PlotAreaBackground", "ChartArea/Style/BackgroundColor", AreaNote);
            }
            // RDL has no frame around the plot alone (a chart area border also surrounds the axis labels and titles): the
            // frame's line is drawn as the value and category axis lines.
            XElement plotBorder = template == null ? null : TemplateBorder(template, "PlotAreaBorder", "ChartAxis/Style/Border",
                "RDL has no frame around the plot alone: drawn as the value and category axis lines (left and bottom)");
            if (plotBorder != null && plotBorder.Element(R.Ns + "Color") != null)
            {
                foreach (XElement axisStyle in new[] { categoryAxisStyle, valueAxisStyle })
                {
                    axisStyle.Element(R.Ns + "Border")?.Remove();
                    axisStyle.Add(new XElement(plotBorder));
                }
            }
            var area = R.E("ChartArea", new XAttribute("Name", "Default"),
                R.E("ChartCategoryAxes",
                    Axis("Primary", categoryAxisStyle, groupTitle, categoryTitleStyle, categoryMajor, categoryMinor, "NaN", "NaN", null, scalarCategory, false, categoryGrid, categoryAngle),
                    Axis("Secondary", new XElement(categoryAxisStyle), null, R.E("Style"), false, false, "NaN", "NaN", null, scalarCategory, true)),
                valueAxes,
                areaStyle);

            // Legend and titles
            bool showLegend;
            if (colorByCategory && (style?.PeekBool("ShowLegend", true) ?? false))
            {
                // Bold Reports lists a column chart's series in its legend, not its points.
                style.Approx("ShowLegend", "ChartLegend", "the legend shows the one series (the value); Crystal lists each category with its colour, and the bars take those colours");
                showLegend = true;
            }
            else
            {
                showLegend = style?.TakeBool("ShowLegend", "ChartLegend/Hidden", true) ?? true;
            }
            var legendStyle = R.E("Style");
            Font("LegendFont", legendStyle);
            string legendBackground = template?.Peek("LegendBackground");
            Styles.Set(legendStyle, "BackgroundColor", legendBackground == "None" ? null : legendBackground);
            template?.Take("LegendBackground", "ChartLegend/Style/BackgroundColor", legendBackground == "None" ? "no fill" : null);
            XElement legendBorder = template == null ? null : TemplateBorder(template, "LegendBorder", "ChartLegend/Style/Border", null);
            if (legendBorder != null)
            {
                legendStyle.Add(legendBorder);
            }
            string legendPosition = LegendPosition(style?.Peek("LegendPosition"));
            if ((style?.Peek("LegendPosition") ?? string.Empty).EndsWith("Custom", StringComparison.Ordinal))
            {
                style.Approx("LegendPosition", "ChartLegend/Position", "custom legend position (set in the chart template): placed at the right");
            }
            else
            {
                style?.Take("LegendPosition", "ChartLegend/Position", legendPosition);
            }
            string seriesTitle = style?.Peek("TextOptions/SeriesTitle");
            var legendTitleStyle = R.E("Style");
            var pieTitleStyle = R.E("Style");
            if (style != null)
            {
                if (string.IsNullOrEmpty(seriesTitle))
                {
                    style.Take("TextOptions/SeriesTitle", "ChartLegend/ChartLegendTitle", "no series title");
                    style.RecordObject("TextOptions/SeriesTitleFont", MapStatus.NotApplicable, null, "no series title to draw");
                }
                else
                {
                    style.Approx("TextOptions/SeriesTitle", "ChartLegend/ChartLegendTitle/Caption", "Crystal writes the series title along the series axis; RDL shows it as the legend title");
                    Font("SeriesTitleFont", legendTitleStyle);
                }
                if (pieExpression != null)
                {
                    // Each pie is labelled with its value of the second field, Crystal's series of a multiple pie.
                    Styles.ApplyFont(style, "TextOptions/SeriesLabelFont", pieTitleStyle, "ChartTitles/ChartTitle[PieValue]/Style");
                    style.RecordObject("TextOptions/SeriesLabelFont", MapStatus.Mapped, "ChartTitles/ChartTitle[PieValue]/Style", "the series labels: each " + kind.Subtype.ToLowerInvariant() + "'s title, its value of the second group field");
                }
                else if (kind.Depth)
                {
                    style.RecordObject("TextOptions/SeriesLabelFont", MapStatus.Approximated, "ChartLegend/Style", "series-axis labels: RDL lists the series in the legend");
                }
                else
                {
                    style.RecordObject("TextOptions/SeriesLabelFont", MapStatus.NotApplicable, null, "series-axis labels belong to 3D riser and surface charts");
                }
            }
            var legend = R.E("ChartLegends", R.E("ChartLegend", new XAttribute("Name", "Default"), legendStyle,
                R.E("Position", legendPosition), R.E("Hidden", R.Bool(!showLegend)),
                R.E("ChartLegendTitle", R.E("Caption", R.Literal(seriesTitle ?? string.Empty)), legendTitleStyle),
                R.E("HeaderSeparatorColor", "Black"), R.E("ColumnSeparatorColor", "Black")));

            var titles = new List<XElement>();
            // A title's place: RDL's ChartTitle/Position (TopCenter when not written; Bold Reports' model has no Docking).
            void Title(string key, string fontKey, string position)
            {
                string caption = style?.Take("TextOptions/" + key, "ChartTitles/ChartTitle/Caption");
                var titleStyle = R.E("Style");
                Font(fontKey, titleStyle);
                if (!string.IsNullOrEmpty(caption))
                {
                    titles.Add(R.E("ChartTitle", new XAttribute("Name", key), R.E("Caption", R.Literal(caption)), titleStyle,
                        position == null ? null : R.E("Position", position)));
                }
            }
            Title("Title", "TitleFont", null);
            Title("Subtitle", "SubtitleFont", null);
            Title("Footnote", "FootnoteFont", "BottomCenter");
            if (pieExpression != null)
            {
                // Every row of a pie has the same value of the second field: its first is the pie's value.
                titles.Add(R.E("ChartTitle", new XAttribute("Name", "PieValue"), R.E("Caption", "=First(" + R.Body(pieLabel) + ")"), pieTitleStyle, R.E("Position", "BottomCenter")));
            }

            bool blackAndWhite = (style?.Take("ChartColor", "Chart/Palette") ?? string.Empty).EndsWith("BW", StringComparison.Ordinal);
            string palette = blackAndWhite ? "GrayScale" : "BrightPastel";
            // Series colours recovered from the chart template (the runtime does not expose them): a custom palette in
            // series order, as Crystal colours series and pie slices.
            XElement customColors = null;
            if (template != null)
            {
                var colors = template.Items("SeriesColors").Select(c => c.Peek("Color")).Where(c => c != null).ToList();
                if (blackAndWhite)
                {
                    template.Rest(MapStatus.NotApplicable, null, "black-and-white chart: Crystal draws the series in grey shades (GrayScale palette)");
                }
                else if (colors.Count > 0)
                {
                    palette = "Custom";
                    customColors = R.E("ChartCustomPaletteColors", colors.Select(c => R.E("ChartCustomPaletteColor", c)));
                    template.Take("EngineGraphType", "ChartSeries/Type", "the chart engine's graph type; the chart style type is mapped");
                    template.RecordObject("SeriesColors", MapStatus.Mapped, "Chart/ChartCustomPaletteColors", "series colours from the chart template, in series order");
                    template.Rest(MapStatus.NotApplicable, null, "chart template recovery bookkeeping");
                }
                else
                {
                    template.Rest(MapStatus.NotApplicable, null, "chart template without series colours");
                }
            }
            if (style != null)
            {
                string pieSize = (style.Peek("PieSize") ?? string.Empty).Replace("crPieSize", string.Empty);
                int margin = pieSize == "Max" ? 0 : pieSize == "Average" ? 32 : pieSize == "Small" ? 48 : pieSize == "Min" ? 64 : 16;
                if (kind.Pie)
                {
                    area.Add(R.E("ChartInnerPlotPosition",
                        R.E("Top", (margin / 2).ToString(CultureInfo.InvariantCulture)), R.E("Left", (margin / 2).ToString(CultureInfo.InvariantCulture)),
                        R.E("Height", (100 - margin).ToString(CultureInfo.InvariantCulture)), R.E("Width", (100 - margin).ToString(CultureInfo.InvariantCulture))));
                    style.Approx("PieSize", "ChartArea/ChartInnerPlotPosition", "pie drawn in the middle " + (100 - margin) + "% of the chart area");
                }
                else
                {
                    style.NotApplicable("PieSize", "pie size applies to pie and doughnut charts");
                }
                string detach = style.Peek("SliceDetachment") ?? string.Empty;
                if (!kind.Pie)
                {
                    style.NotApplicable("SliceDetachment", "slice detachment applies to pie and doughnut charts");
                }
                else if (detach.EndsWith("NoDetachment", StringComparison.Ordinal))
                {
                    style.Take("SliceDetachment", "ChartSeries/Subtype", "no exploded slice");
                }
                else
                {
                    style.Approx("SliceDetachment", "ChartSeries/Subtype", "RDL explodes every slice or none: the " + (detach.EndsWith("LargestSlice", StringComparison.Ordinal) ? "largest" : "smallest") + " slice is drawn joined");
                }

                string angle = (style.Peek("ViewingAngle") ?? string.Empty).Replace("crViewingAngle", string.Empty);
                if (kind.ThreeD)
                {
                    (int rotation, int inclination) = kind.Depth ? ViewAngle(angle) : (20, 20);
                    area.Add(R.E("ChartThreeDProperties", R.E("Enabled", "true"), R.E("Rotation", rotation.ToString(CultureInfo.InvariantCulture)),
                        R.E("Inclination", inclination.ToString(CultureInfo.InvariantCulture)), R.E("Shading", "Real"), R.E("Clustered", R.Bool(!kind.Depth))));
                    if (!kind.Depth)
                    {
                        style.NotApplicable("ViewingAngle", "a faked-3D chart has a fixed depth effect; the viewing angle applies to 3D riser and surface charts");
                    }
                    else if (angle == "Standard" || angle == "TopView" || angle == "BirdsEyeView")
                    {
                        style.Take("ViewingAngle", "ChartArea/ChartThreeDProperties", "rotation " + rotation + ", inclination " + inclination);
                    }
                    else
                    {
                        style.Approx("ViewingAngle", "ChartArea/ChartThreeDProperties", angle + " drawn as rotation " + rotation + ", inclination " + inclination);
                    }
                }
                else
                {
                    style.NotApplicable("ViewingAngle", "flat chart: the viewing angle applies to 3D riser and surface charts");
                }
                style.NotApplicable("TextDefaultOption", "Crystal designer option for automatic text");
            }

            var chartStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", chartStyle, "Chart/Style");
            if (chartBackground != null && chartBackground != "None")
            {
                // The template's chart frame is drawn over the object's own background.
                Styles.Set(chartStyle, "BackgroundColor", chartBackground);
            }
            if (item.PeekBool("Border/HasDropShadow"))
            {
                // Charts draw shadows in RDL.
                Styles.Set(chartStyle, "ShadowColor", "Gray");
                Styles.Set(chartStyle, "ShadowOffset", "3pt");
                item.Ledger?.Set(item.Find("Border/HasDropShadow"), MapStatus.Mapped, "Chart/Style/ShadowOffset", "drop shadow", overwrite: true);
            }

            var chart = R.E("Chart", new XAttribute("Name", name),
                R.E("ChartCategoryHierarchy", categoryMembers),
                R.E("ChartSeriesHierarchy", seriesMembers),
                R.E("ChartData", R.E("ChartSeriesCollection", dataSeries)),
                R.E("ChartAreas", area),
                legend,
                // The designer expects a title; a chart without one gets a hidden default title.
                R.E("ChartTitles", titles.Count > 0 ? titles.ToArray() : new[] { R.E("ChartTitle", new XAttribute("Name", "Default"), R.E("Caption", ""), R.E("Hidden", "true"), R.E("Style")) }),
                R.E("Palette", palette),
                customColors,
                R.E("ChartBorderSkin", R.E("Style", R.E("BackgroundColor", "Gray"), R.E("BackgroundGradientType", "None"), R.E("Color", "White"))),
                R.E("ChartNoDataMessage", new XAttribute("Name", "NoDataMessage"), R.E("Caption", "No Data Available"), R.E("Style")),
                R.E("DataSetName", _ctx.DataSetName),
                R.E("Top", R.Inches(p.Top)), R.E("Left", R.Inches(p.Left)), R.E("Height", R.Inches(p.Height)), R.E("Width", R.Inches(p.Width)),
                chartStyle);

            // Crystal draws a chart's text in proportion to the chart's size (about half size at 1.5in tall); RDL uses the
            // point sizes as given, which crowd a small chart's plot area.
            double scale = TextScale(p.Height);
            if (scale < 0.99)
            {
                foreach (XElement size in chart.Descendants(R.Ns + "FontSize").ToList())
                {
                    if (double.TryParse(size.Value.Replace("pt", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out double points))
                    {
                        size.Value = Math.Max(4, Math.Round(points * scale, 1)).ToString("0.#", CultureInfo.InvariantCulture) + "pt";
                    }
                }
            }

            // Suppress, tool tip, hyperlink (on the data points) and the format condition formulas, as for other items.
            applyFormat(chart, chartStyle);
            return pieExpression == null ? chart : MultiplePies(chart, name, p, pieExpression, pieSorts);
        }

        /// <summary>The ledger note of a multiple pie's (doughnut's) second group field.</summary>
        static string MultipleNote(string shape) =>
            "one " + shape + " per value of this field, as Crystal draws them, each with the first field's slices for that value and titled with the value: " +
            "a one-column tablix grouped on this field (sorted by it) repeats the chart. RDL lays the " + shape + "s out in one row that grows to the right, " +
            "one cell the chart's height tall and at most as wide per value, where Crystal fits them in a grid inside the chart's frame; each " + shape + " has its own legend";

        /// <summary>
        /// A multiple pie or doughnut: Crystal draws one per value of the chart's second "on change of" field, each with the
        /// slices of the first field for that value. RDL has no multiple pie: the chart goes into the cell of a tablix whose
        /// one dynamic column group is that field, so the chart repeats once per value and its data is that group's rows.
        /// The tablix takes the chart's place and frame (border, suppression); each cell is the chart's height tall and as
        /// wide (a pie is round), no wider than the chart. The row of charts grows to the right with the number of values.
        /// </summary>
        XElement MultiplePies(XElement chart, string name, Placement p, string expression, List<XElement> sorts)
        {
            double height = p.Height, width = Math.Min(p.Width, p.Height);
            chart.SetElementValue(R.Ns + "Top", "0in");
            chart.SetElementValue(R.Ns + "Left", "0in");
            chart.SetElementValue(R.Ns + "Height", R.Inches(height));
            chart.SetElementValue(R.Ns + "Width", R.Inches(width));

            // The object's frame lines and its suppression belong to the whole chart object, not to each pie.
            var tablixStyle = R.E("Style");
            XElement chartStyle = chart.Element(R.Ns + "Style");
            foreach (XElement border in chartStyle?.Elements().Where(e => e.Name.LocalName.EndsWith("Border", StringComparison.Ordinal)).ToList() ?? new List<XElement>())
            {
                border.Remove();
                tablixStyle.Add(border);
            }
            XElement visibility = chart.Element(R.Ns + "Visibility");
            visibility?.Remove();

            return R.E("Tablix", new XAttribute("Name", _ctx.Names.Unique(name + "_Pies", "Tablix")),
                R.E("TablixBody",
                    R.E("TablixColumns", R.E("TablixColumn", R.E("Width", R.Inches(width)))),
                    R.E("TablixRows", R.E("TablixRow", R.E("Height", R.Inches(height)),
                        R.E("TablixCells", R.E("TablixCell", R.E("CellContents", chart)))))),
                R.E("TablixColumnHierarchy", R.E("TablixMembers", R.E("TablixMember",
                    R.E("Group", new XAttribute("Name", _ctx.Names.Unique(name + "_Pie", "Group")), R.E("GroupExpressions", R.E("GroupExpression", expression))),
                    sorts != null ? R.E("SortExpressions", sorts.Select(s => new XElement(s))) : R.E("SortExpressions", R.E("SortExpression", R.E("Value", expression)))))),
                R.E("TablixRowHierarchy", R.E("TablixMembers", R.E("TablixMember"))),
                R.E("DataSetName", _ctx.DataSetName),
                R.E("Top", R.Inches(p.Top)), R.E("Left", R.Inches(p.Left)), R.E("Height", R.Inches(height)), R.E("Width", R.Inches(width)),
                visibility,
                tablixStyle);
        }

        /// <summary>
        /// A line of the chart template (Color, Style, Width settings named <paramref name="name"/>) as an RDL Border; null
        /// when the template has no such line. Crystal draws a line thinner than a pixel one pixel wide; Bold Reports draws a
        /// line under 0.75pt (one pixel at 96 dpi) faint or not at all, so thinner lines are written 0.75pt wide.
        /// </summary>
        static XElement TemplateBorder(CNode template, string name, string target, string approximation)
        {
            string color = template.Peek(name + "Color");
            if (color == null)
            {
                return null;
            }
            void Record(string key, string note)
            {
                if (approximation == null)
                {
                    template.Take(name + key, target + "/" + key, note);
                }
                else
                {
                    template.Approx(name + key, target + "/" + key, approximation + (note == null ? string.Empty : "; " + note));
                }
            }
            if (color == "None")
            {
                Record("Color", "no line");
                template.NotApplicable(name + "Style", "no line");
                template.NotApplicable(name + "Width", "no line");
                return R.E("Border", R.E("Style", "None"));
            }
            Record("Color", null);
            string style = template.Peek(name + "Style") ?? "Solid";
            if (style.StartsWith("Code", StringComparison.Ordinal))
            {
                template.Approx(name + "Style", target + "/Style", "dashes of the chart engine's line style " + style.Substring(4) + " have no RDL border style: drawn dashed");
                style = "Dashed";
            }
            else
            {
                Record("Style", null);
            }
            double? width = template.PeekNumber(name + "Width");
            Record("Width", width.HasValue && width.Value < 0.75 ? "drawn one pixel wide, as Crystal draws it: 0.75pt" : null);
            return R.E("Border", R.E("Color", color), R.E("Style", style), width.HasValue ? R.E("Width", R.Points(Math.Max(0.75, width.Value))) : null);
        }

        /// <summary>
        /// The RDL axis label angle for the template's label rotation (Crystal turns counter-clockwise, RDL clockwise); null
        /// for horizontal labels.
        /// </summary>
        /// <remarks>
        /// Crystal draws horizontal category labels turned 45 degrees when they do not fit side by side (the tester's ten
        /// states). The fit depends on the data; Bold Reports' own fitting wraps, staggers or skips labels and turns them the
        /// other way, so horizontal category labels are written at 45 degrees.
        /// </remarks>
        static string LabelAngle(CNode template, string key, string target, bool category)
        {
            string crystal = template.Peek(key);
            switch (crystal)
            {
                case null:
                    return null;
                case "0" when category:
                    template.Approx(key, target, "horizontal, which Crystal turns 45 degrees when the labels do not fit side by side; RDL cannot decide on the fit as Crystal does: drawn at 45 degrees");
                    return "-45";
                case "0":
                    template.Take(key, target, "horizontal labels");
                    return null;
                case "45":
                case "90":
                case "-45":
                    template.Take(key, target, "with LabelsAutoFitDisabled, so the angle is kept");
                    return (-int.Parse(crystal, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
                case "270":
                    template.Take(key, target, "top to bottom; with LabelsAutoFitDisabled, so the angle is kept");
                    return "90";
                default:
                    template.None(key, crystal == "Stacked" ? "stacked (one letter per line) labels: RDL axis labels have no stacked layout; drawn horizontal"
                        : "labels turned " + crystal + " degrees: RDL axis labels turn between -90 and 90 degrees; drawn horizontal");
                    return null;
            }
        }

        /// <summary>What the chart's point sizes are multiplied by for its height (Crystal draws a 1.5in chart's text at about half size).</summary>
        static double TextScale(double heightTwips) => Math.Max(0.45, Math.Min(1.0, heightTwips / (3.5 * R.TwipsPerInch)));

        /// <summary>A summarized value's name as Crystal's legend writes it ("Sum of Freight", "Max of Freight"); null for a plain field.</summary>
        static string SeriesName(CNode data)
        {
            if (data == null || !IsSummary(data))
            {
                return null;
            }
            string field = data.Peek("SummarizedField/Name") ?? data.Peek("Name");
            string operation = (data.Peek("Operation") ?? "crSummaryOperationSum").Replace("crSummaryOperation", string.Empty);
            string verb = operation == "Maximum" ? "Max" : operation == "Minimum" ? "Min" : operation == "DistinctCount" ? "Distinct Count" : operation;
            return field == null ? null : verb + " of " + field;
        }

        sealed class Series
        {
            public string Name;
            public XElement Values;
            public bool Secondary;
        }

        /// <summary>
        /// The plotted series. Y charts plot each value as a series (stacked and percent lines with cumulative values);
        /// XY scatter reads X then Y, bubble X, Y and size, stock high, low, open and close, Gantt start and end.
        /// Dual-axis subtypes put the second half of the series on the secondary axis.
        /// </summary>
        List<Series> BuildSeries(ChartKind kind, List<Value> values, bool staticSeries)
        {
            var result = new List<Series>();
            void Role(Value v, string target, string note = null) => v.Node?.Rest(MapStatus.Mapped, target, note ?? "summarized field and its definition");
            void Extra(Value v, string note) => v.Node?.Rest(MapStatus.Approximated, "ChartSeries", note);
            XElement PointValues(params (string role, Value v)[] parts) =>
                R.E("ChartDataPointValues", parts.Where(x => x.v != null).Select(x => R.E(x.role, x.v.Expression)));

            switch (kind.Roles)
            {
                case "XY":
                case "Bubble":
                {
                    bool bubble = kind.Roles == "Bubble";
                    int first = bubble ? 3 : 2;
                    if (values.Count < 2)
                    {
                        Extra(values[0], (bubble ? "a bubble" : "an XY scatter") + " chart reads X and Y values; with one value it is plotted against the category");
                        result.Add(new Series { Name = values[0].Name, Values = PointValues(("Y", values[0])) });
                        break;
                    }
                    Value x = values[0], size = bubble && values.Count > 2 ? values[2] : null;
                    Role(x, "ChartDataPointValues/X");
                    if (size != null)
                    {
                        Role(size, "ChartDataPointValues/Size");
                    }
                    var ys = new List<Value> { values[1] }.Concat(values.Skip(first)).ToList();
                    for (int i = 0; i < ys.Count; i++)
                    {
                        bool secondary = kind.DualAxis && ys.Count > 1 && i >= (ys.Count + 1) / 2;
                        Role(ys[i], "ChartDataPointValues/Y", secondary ? "plotted on the secondary axis" : null);
                        result.Add(new Series { Name = ys[i].Name, Values = PointValues(("X", x), ("Y", ys[i]), ("Size", size)), Secondary = secondary });
                    }
                    break;
                }
                case "Stock":
                {
                    int needed = kind.OpenClose ? 4 : 2;
                    Value high = values[0], low = values.Count > 1 ? values[1] : values[0];
                    Value open = kind.OpenClose && values.Count > 2 ? values[2] : null, close = kind.OpenClose && values.Count > 3 ? values[3] : null;
                    Role(high, "ChartDataPointValues/High");
                    if (values.Count > 1) Role(low, "ChartDataPointValues/Low");
                    if (open != null) Role(open, "ChartDataPointValues/Start", "open value");
                    if (close != null) Role(close, "ChartDataPointValues/End", "close value");
                    if (values.Count < needed)
                    {
                        Extra(values[0], "a stock chart reads " + needed + " values; missing values repeat the first");
                    }
                    foreach (Value v in values.Skip(needed))
                    {
                        Extra(v, "value beyond the high/low" + (kind.OpenClose ? "/open/close" : string.Empty) + " values: not drawn");
                    }
                    result.Add(new Series { Name = high.Name, Values = PointValues(("High", high), ("Low", low), ("Start", open), ("End", close)) });
                    break;
                }
                case "Range":
                {
                    Value start = values[0], end = values.Count > 1 ? values[1] : values[0];
                    Role(start, "ChartDataPointValues/Low", "task start");
                    if (values.Count > 1) Role(end, "ChartDataPointValues/High", "task end");
                    else Extra(start, "a Gantt chart reads a start and an end; with one value the bar has no length");
                    foreach (Value v in values.Skip(2))
                    {
                        Extra(v, "value beyond the start and end: not drawn");
                    }
                    result.Add(new Series { Name = start.Name, Values = PointValues(("Low", start), ("High", end)) });
                    break;
                }
                default:
                {
                    bool cumulative = kind.Stack != null && staticSeries;
                    string total = "(" + string.Join(" + ", values.Select(v => "CDbl(" + R.Body(v.Expression) + ")")) + ")";
                    for (int i = 0; i < values.Count; i++)
                    {
                        string expression = values[i].Expression;
                        if (cumulative)
                        {
                            string sum = string.Join(" + ", values.Take(i + 1).Select(v => "CDbl(" + R.Body(v.Expression) + ")"));
                            expression = kind.Stack == "Percent" ? "=100 * (" + sum + ") / " + total : "=" + sum;
                        }
                        Role(values[i], "ChartDataPointValues/Y", cumulative ? (kind.Stack == "Percent" ? "cumulative percentage of the values" : "cumulative sum of the values") : null);
                        result.Add(new Series { Name = values[i].Name, Values = R.E("ChartDataPointValues", R.E("Y", expression)) });
                    }
                    break;
                }
            }
            return result;
        }

        sealed class Scale
        {
            public string Minimum = "NaN", Maximum = "NaN", Interval, Format;
            public bool Major, Minor;
        }

        /// <summary>Value-axis range, division, number format and grid lines (Y or Y2) of the Crystal chart style.</summary>
        static Scale ValueScale(CNode style, string prefix, string gridKey, string target)
        {
            var scale = new Scale();
            if (style == null)
            {
                return scale;
            }
            scale.Format = NumberFormat(style.Take(prefix + "NumberFormat", target + "/Style/Format"));
            (scale.Major, scale.Minor) = Grid(style.Take(gridKey, target + "/ChartMajorGridLines+ChartMinorGridLines/Enabled"));
            if (style.PeekBool(prefix + "AutoRange", true))
            {
                style.Take(prefix + "AutoRange", target + "/Minimum+Maximum", "automatic");
                style.Take(prefix + "MinValue", target + "/Minimum", "automatic range");
                style.Take(prefix + "MaxValue", target + "/Maximum", "automatic range");
            }
            else
            {
                scale.Minimum = Number(style.Take(prefix + "MinValue", target + "/Minimum"));
                scale.Maximum = Number(style.Take(prefix + "MaxValue", target + "/Maximum"));
                style.Take(prefix + "AutoRange", target + "/Minimum+Maximum", "fixed range");
            }
            if ((style.Take(prefix + "DivisionMethod", target + "/Interval") ?? string.Empty).EndsWith("Manual", StringComparison.Ordinal))
            {
                scale.Interval = Number(style.Take(prefix + "ManualDivision", target + "/Interval"));
            }
            else
            {
                style.Take(prefix + "ManualDivision", target + "/Interval", "automatic interval");
            }
            if (style.PeekBool(prefix + "AutoScale"))
            {
                style.Approx(prefix + "AutoScale", target, "RDL scales the axis automatically unless a range is set");
            }
            else
            {
                style.Take(prefix + "AutoScale", target, "no automatic scaling");
            }
            return scale;
        }

        /// <summary>The colours of RDL's BrightPastel palette, in order.</summary>
        static readonly string[] BrightPastel =
        {
            "#418CF0", "#FCB441", "#E0400A", "#056492", "#BFBFBF", "#1A3B69", "#FFE382", "#129CDD", "#CA6B4B", "#005CDB",
            "#F3D288", "#506381", "#F1B9A8", "#E0830A", "#7893BE",
        };

        static XElement CustomProperty(string name, string value) => R.E("CustomProperty", R.E("Name", name), R.E("Value", value));

        static bool IsSummary(CNode data) => (data.Peek("Kind") ?? string.Empty).EndsWith("SummaryField", StringComparison.Ordinal) || data.Peek("Operation") != null;

        /// <summary>
        /// Crystal chart style (CrChartStyleTypeEnum) and subtype (Cr*ChartStyleSubtypeEnum: bar 0-5, line 10-15, area
        /// 20-25, pie 30-33, doughnut 40-42, 3D riser 50-53, 3D surface 60-62, XY scatter 70-73, radar 80-82, bubble
        /// 90-91, stock 100-101) → what the RDL chart draws.
        /// </summary>
        static ChartKind Decode(string crystal, bool vertical, int subtype)
        {
            string type = crystal.Replace("crChartStyleType", string.Empty);
            var k = new ChartKind();
            string bars = vertical ? "Column" : "Bar";
            string[] stacking = { "Plain", "Stacked", "PercentStacked" };
            int s;
            switch (type)
            {
                case "Bar":
                    s = Offset(subtype, 0, 5, k, "side-by-side bars");
                    k.Type = bars;
                    k.Subtype = stacking[s % 3];
                    k.ThreeD = s >= 3;
                    break;
                case "Line":
                    s = Offset(subtype, 10, 5, k, "a regular line");
                    k.Type = "Line";
                    k.Markers = s >= 3;
                    k.Stack = s % 3 == 1 ? "Stacked" : s % 3 == 2 ? "Percent" : null;
                    break;
                case "Area":
                    s = Offset(subtype, 20, 5, k, "absolute areas");
                    k.Type = "Area";
                    k.Subtype = stacking[s % 3];
                    k.ThreeD = s >= 3;
                    break;
                case "Pie":
                    s = Offset(subtype, 30, 3, k, "a regular pie");
                    k.Type = "Shape";
                    k.Subtype = "Pie";
                    k.ThreeD = s == 1;
                    k.Multiple = s >= 2; // with a second group field: one pie per value of it (MultiplePies)
                    k.Proportional = s == 3;
                    break;
                case "Doughnut":
                    s = Offset(subtype, 40, 2, k, "a regular doughnut");
                    k.Type = "Shape";
                    k.Subtype = "Doughnut";
                    k.Multiple = s >= 1;
                    k.Proportional = s == 2;
                    break;
                case "3DRiser":
                    s = Offset(subtype, 50, 3, k, "regular risers");
                    k.Type = bars;
                    k.ThreeD = k.Depth = true;
                    if (s == 1) k.Note = "pyramid risers are drawn as 3D columns";
                    if (s == 2) { k.DrawingStyle = "Cylinder"; k.Note = "octagon risers are drawn as cylinders"; }
                    if (s == 3) { k.DrawingStyle = "Emboss"; k.Note = "cut-corner risers are drawn as embossed columns"; }
                    break;
                case "3DSurface":
                    Offset(subtype, 60, 2, k, "a regular surface");
                    k.Type = "Area";
                    k.ThreeD = k.Depth = true;
                    k.Note = "RDL has no surface chart: drawn as 3D areas, one row per series";
                    break;
                case "XYScatter":
                    s = Offset(subtype, 70, 3, k, "a regular scatter");
                    k.Type = "Scatter";
                    k.Roles = "XY";
                    k.Markers = true;
                    k.DualAxis = s == 1 || s == 3;
                    k.PointLabels = s >= 2;
                    break;
                case "Radar":
                    s = Offset(subtype, 80, 2, k, "a regular radar");
                    k.Type = "Polar";
                    // A regular radar (a line with markers) is RDL's polar chart (subtype Plain), a stacked radar (filled areas) its radar
                    // chart; the dual-axis radar stays a radar drawn as lines with markers.
                    k.Subtype = s == 0 ? "Plain" : "Radar";
                    k.RadarStyle = s == 1 ? "Area" : "Line";
                    k.Markers = s != 1;
                    if (s == 1) k.Note = "RDL radar charts do not stack: the series are drawn unstacked";
                    if (s == 2) k.Note = "RDL radar charts have one value axis: both series use it";
                    break;
                case "Bubble":
                    s = Offset(subtype, 90, 1, k, "regular bubbles");
                    k.Type = "Scatter";
                    k.Subtype = "Bubble";
                    k.Roles = "Bubble";
                    k.Markers = true;
                    k.DualAxis = s == 1;
                    break;
                case "Stocked":
                    s = Offset(subtype, 100, 1, k, "high-low");
                    k.Type = "Range";
                    k.Subtype = "Stock";
                    k.Roles = "Stock";
                    k.OpenClose = s == 1;
                    break;
                case "Numeric":
                    k.Type = "Line";
                    k.Scalar = true;
                    k.Markers = true;
                    k.Note = "the Crystal runtime does not publish the numeric-axis subtype codes (bar, line or area on a number or date axis): drawn as a line on a numeric category axis";
                    break;
                case "Gantt":
                    k.Type = "Range";
                    k.Subtype = "Bar";
                    k.Roles = "Range";
                    break;
                case "Funnel":
                    k.Type = "Shape";
                    k.Subtype = "Funnel";
                    break;
                case "Histogram":
                    k.Type = bars;
                    k.Histogram = true;
                    k.Note = "drawn as columns with the ShowColumnAs=Histogram custom property, which bins the values where the renderer supports it";
                    break;
                default: // Organizational, UserDefined, Unknown
                    k.Type = bars;
                    k.Note = type + " chart (a Crystal template) drawn as columns";
                    break;
            }
            return k;
        }

        static int Offset(int subtype, int first, int last, ChartKind k, string fallback)
        {
            int s = subtype - first;
            if (s < 0 || s > last)
            {
                k.Note = "subtype " + subtype + " is not one of this chart type's subtypes: drawn as " + fallback;
                return 0;
            }
            return s;
        }

        /// <summary>
        /// A Crystal gauge chart → an RDL gauge panel: one radial gauge whose pointers show the summarized values, with
        /// the value range, interval, title and data-value font of the chart. Built like the rpt-to-rdl converter's gauge.
        /// </summary>
        XElement Gauge(CNode item, Placement p, CNode style, List<Value> values, bool grouped, Action<XElement, XElement> applyFormat)
        {
            style?.Take("Type", "GaugePanel");
            style?.NotApplicable("IsVerticalBar", "not used by a gauge");
            style?.Take("Subtype", "GaugePanel/RadialGauge", "Crystal has one gauge subtype");
            string minimum = "0", maximum = null, interval = null;
            if (style != null)
            {
                if (style.PeekBool("YAutoRange", true))
                {
                    style.Approx("YAutoRange", "RadialScale/MaximumValue", "automatic range, as Crystal makes it: about nine divisions of 1, 2 or 5 times a power of ten, ending at the first one at or above the value (of the whole chart: RDL draws one gauge)");
                    style.Take("YMinValue", "RadialScale/MinimumValue", "automatic range");
                    style.Take("YMaxValue", "RadialScale/MaximumValue", "automatic range");
                }
                else
                {
                    minimum = Number(style.Take("YMinValue", "RadialScale/MinimumValue"));
                    maximum = Number(style.Take("YMaxValue", "RadialScale/MaximumValue"));
                    style.Take("YAutoRange", "RadialScale", "fixed range");
                }
                if ((style.Take("YDivisionMethod", "RadialScale/Interval") ?? string.Empty).EndsWith("Manual", StringComparison.Ordinal))
                {
                    interval = Number(style.Take("YManualDivision", "RadialScale/Interval"));
                }
                else
                {
                    style.Take("YManualDivision", "RadialScale/Interval", "automatic interval");
                }
            }
            string first = R.Body(values[0].Expression);
            if (maximum == null)
            {
                // Crystal's automatic gauge range: about nine divisions of a "nice" step (1, 2 or 5 times a power of ten),
                // ending at the first division at or above the value (0-450 by 50 for 410).
                string step = _ctx.Context.RegisterCodeFunction("GaugeStep", n =>
                    "    ' The division of a gauge's automatic range, as Crystal makes it: about nine of 1, 2 or 5 times a power of ten.\r\n" +
                    "    Public Function " + n + "(ByVal value As Object) As Double\r\n" +
                    "        Dim v As Double = 0\r\n" +
                    "        If Not (value Is Nothing OrElse IsDBNull(value)) Then v = Math.Abs(CDbl(value))\r\n" +
                    "        If v <= 0 Then Return 10\r\n" +
                    "        Dim raw As Double = v / 9\r\n" +
                    "        Dim power As Double = 10 ^ Math.Floor(Math.Log10(raw))\r\n" +
                    "        Dim m As Double = raw / power\r\n" +
                    "        If m <= 1 Then Return power\r\n" +
                    "        If m <= 2 Then Return 2 * power\r\n" +
                    "        If m <= 5 Then Return 5 * power\r\n" +
                    "        Return 10 * power\r\n" +
                    "    End Function\r\n", null);
                maximum = "=Code." + step + "(" + first + ") * Math.Ceiling(CDbl(" + first + ") / Code." + step + "(" + first + "))";
                interval = interval ?? "=Code." + step + "(" + first + ")";
            }

            // The scale band, in Crystal's default gauge colour (grey; the band colour is not stored in the report).
            var scaleStyle = R.E("Style", R.E("Border", R.E("Color", "#000000"), R.E("Style", "Solid")), R.E("BackgroundColor", "#808080"));
            // The scale's numbers are written in the chart's data label font, as Crystal writes them.
            var scaleLabelStyle = R.E("Style");
            if (style != null)
            {
                Styles.ApplyFont(style, "TextOptions/DataLabelFont", scaleLabelStyle, "GaugePanel/RadialScale/ScaleLabels/Style");
            }
            // Major and minor tick marks as the chart options' value-axis grid lines say (Crystal's gauge scale is its
            // value axis).
            (bool majorTicks, bool minorTicks) = Grid(style?.Take("AxisYGridLine", "RadialScale/GaugeMajorTickMarks+GaugeMinorTickMarks/Hidden"));
            if (style == null)
            {
                majorTicks = true;
            }
            // A fixed range with automatic divisions: Crystal's nice step over the range.
            if (interval == null && double.TryParse(maximum, NumberStyles.Float, CultureInfo.InvariantCulture, out double max) &&
                double.TryParse(minimum, NumberStyles.Float, CultureInfo.InvariantCulture, out double min) && max > min)
            {
                interval = NiceStep(max - min).ToString("0.###############", CultureInfo.InvariantCulture);
            }
            // The tick marks need their own interval: without one Bold Reports' viewer draws none (nor the scale numbers).
            // Five minor divisions to a major one.
            string minorInterval = interval == null ? null
                : interval.StartsWith("=", StringComparison.Ordinal) ? "=(" + interval.Substring(1) + ") / 5"
                : (double.Parse(interval, CultureInfo.InvariantCulture) / 5).ToString("0.###############", CultureInfo.InvariantCulture);
            XElement TickMarks(string element, bool shown, string length, string width, string tickInterval) => R.E(element,
                R.E("Style", R.E("Border", R.E("Color", "#000000")), R.E("BackgroundColor", "#000000")),
                R.E("Placement", "Inside"), R.E("Length", length), R.E("Width", width), R.E("Hidden", shown ? "false" : "true"),
                tickInterval == null ? null : R.E("Interval", tickInterval));
            string[] colors = { "#01B8AA", "#FD625E", "#F2C80F", "#5F6B6D", "#8AD4EB" };
            CNode template = item.Obj("ChartTemplate");
            // The chart's background and its plot area's, from the chart template (Crystal's gauge chart has no other).
            string chartBackground = template?.Take("ChartBackground", "GaugePanel/Style/BackgroundColor");
            // The plot area's fills the gauge's frame (with no fill Bold Reports' PDF writer paints its own dark gradient);
            // the viewer draws no frame, and the PDF writer draws it as a circle, not as Crystal's plot rectangle.
            string plotBackground = template?.Peek("PlotAreaBackground");
            if (plotBackground != null)
            {
                template.Approx("PlotAreaBackground", "RadialGauge/BackFrame/FrameBackground/Style/BackgroundColor",
                    "the gauge frame's fill: Bold Reports' viewer draws no frame, and its PDF writer draws it as a circle, not as Crystal's plot rectangle");
            }
            var seriesColors = template?.Items("SeriesColors").Select(c => c.Peek("Color")).Where(c => c != null).ToArray() ?? new string[0];
            if (seriesColors.Length > 0)
            {
                // The pointers take the chart's series colours, in order.
                colors = seriesColors;
                template.RecordObject("SeriesColors", MapStatus.Mapped, "RadialPointer/Style/BackgroundColor", "series colours from the chart template, one per pointer");
            }
            template?.Rest(MapStatus.NotApplicable, null, "chart template recovery bookkeeping");
            // Crystal's gauge points with a needle (in the series colour) from a black pivot, drawn out over the scale band.
            var pointers = values.Select((v, i) => R.E("RadialPointer", new XAttribute("Name", _ctx.Names.Unique(p.Name + "_Pointer" + (i + 1), "Pointer")),
                R.E("Type", "Needle"),
                R.E("NeedleStyle", "Rectangular"),
                R.E("Placement", "Outside"),
                R.E("Width", "6"),
                R.E("GaugeInputValue", R.E("Value", v.Expression)),
                R.E("Style", R.E("BackgroundColor", colors[i % colors.Length])),
                i == 0 ? R.E("PointerCap", R.E("CapStyle", "Rounded"), R.E("Width", "12"), R.E("Style", R.E("BackgroundColor", "#000000"))) : null)).ToList();

            string gaugeName = _ctx.Names.Unique(p.Name + "_Gauge", "Gauge");
            // Crystal's gauge is a half circle: the scale sweeps the upper half from left to right. Bold Reports takes a
            // radial gauge with these start and sweep angles and pivot (StartAngle 90, SweepAngle 180, PivotY 68) as its
            // "Half circle" radial shape.
            var scale = R.E("RadialScale", new XAttribute("Name", _ctx.Names.Unique(p.Name + "_Scale", "Scale")),
                R.E("GaugePointers", pointers),
                R.E("MinimumValue", R.E("Value", minimum)),
                R.E("MaximumValue", R.E("Value", maximum)),
                interval == null ? null : R.E("Interval", interval),
                TickMarks("GaugeMajorTickMarks", majorTicks, "12", "2", interval),
                TickMarks("GaugeMinorTickMarks", minorTicks, "6", "1", minorInterval),
                R.E("ScaleLabels", scaleLabelStyle, R.E("Placement", "Inside"), R.E("ShowEndLabels", "true")),
                R.E("Radius", "37"),
                R.E("StartAngle", "90"),
                R.E("SweepAngle", "180"),
                R.E("Width", "8"),
                scaleStyle);

            // The chart title above the gauge, as tall as its lines need at the panel's width (it wraps as Crystal's does);
            // the gauge takes the rest of the panel.
            string title = style?.Take("TextOptions/Title", "GaugeLabel (title)");
            var titleStyle = R.E("Style");
            double titleHeight = 0;
            if (!string.IsNullOrEmpty(title))
            {
                Styles.ApplyFont(style, "TextOptions/TitleFont", titleStyle, "GaugePanel/GaugeLabel/Style");
                double fontPoints = double.TryParse((Styles.Get(titleStyle, "FontSize") ?? "10pt").Replace("pt", string.Empty), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double f) ? f : 10;
                double panelWidth = Math.Max(p.Width / 20.0, 1), panelHeight = Math.Max(p.Height / 20.0, 1);
                int lines = Math.Max(1, (int)Math.Ceiling(title.Length * fontPoints * 0.6 / (panelWidth * 0.9)));
                titleHeight = Math.Min(45, Math.Ceiling((lines * fontPoints * 1.25 + 4) / panelHeight * 100));
            }
            // Labels on the panel, not on the gauge: Bold Reports' viewer draws a gauge's own labels as one unwrapped line of
            // text inside the gauge (a long title is cut off), and draws the panel's labels as wrapping text only when the
            // first label is one of them. The title comes first; the value sits under the pivot (68% down the gauge).
            var labels = new List<XElement>();
            if (!string.IsNullOrEmpty(title))
            {
                Styles.Set(titleStyle, "TextAlign", "Center");
                Styles.Set(titleStyle, "VerticalAlign", "Middle");
                labels.Add(R.E("GaugeLabel", new XAttribute("Name", _ctx.Names.Unique(p.Name + "_Title", "Label")), R.E("Text", R.Literal(title)),
                    R.E("ResizeMode", "None"),
                    R.E("Top", "0"), R.E("Left", "0"), R.E("Height", Percent(titleHeight)), R.E("Width", "100"), titleStyle));
            }
            var labelStyle = new XElement(scaleLabelStyle);
            Styles.Set(labelStyle, "TextAlign", "Center");
            Styles.Set(labelStyle, "VerticalAlign", "Top");
            labels.Add(R.E("GaugeLabel", new XAttribute("Name", _ctx.Names.Unique(p.Name + "_Value", "Label")), R.E("Text", values[0].Expression),
                R.E("ResizeMode", "None"),
                R.E("Top", Percent(titleHeight + (100 - titleHeight) * 0.72)), R.E("Left", "25"), R.E("Height", "10"), R.E("Width", "50"), labelStyle));

            var panelStyle = R.E("Style");
            Styles.ApplyBorder(item, "Border", panelStyle, "GaugePanel/Style");
            Styles.Set(panelStyle, "BackgroundColor", chartBackground);
            var panel = R.E("GaugePanel", new XAttribute("Name", p.Name),
                R.E("RadialGauges", R.E("RadialGauge", new XAttribute("Name", gaugeName),
                    R.E("GaugeScales", scale),
                    // No frame line; a flat fill in the plot area's colour, no gradient.
                    R.E("BackFrame", R.E("FrameStyle", "None"), R.E("FrameShape", "Default"),
                        R.E("FrameBackground", R.E("Style", R.E("BackgroundColor", plotBackground ?? chartBackground ?? "Transparent"), R.E("BackgroundGradientType", "None"))),
                        R.E("Style", R.E("Border", R.E("Style", "None")))),
                    R.E("PivotX", "50"), R.E("PivotY", "68"),
                    R.E("Top", Percent(titleHeight)), R.E("Left", "0"), R.E("Height", Percent(100 - titleHeight)), R.E("Width", "100"))),
                R.E("GaugeLabels", labels),
                R.E("DataSetName", _ctx.DataSetName),
                R.E("Top", R.Inches(p.Top)), R.E("Left", R.Inches(p.Left)), R.E("Height", R.Inches(p.Height)), R.E("Width", R.Inches(p.Width)),
                panelStyle);

            if (grouped)
            {
                item.Approx("ChartDefinition/ConditionFields", "GaugePanel", "Crystal draws one gauge per group value; RDL draws one gauge for the chart's data");
            }
            applyFormat(panel, panelStyle);
            style?.Rest(MapStatus.NotApplicable, null, "chart option that a gauge does not draw (legend, grid lines, bars, markers, series axis)");
            return R.Tidy(panel);
        }

        /// <summary>A gauge position or size in percent of its panel.</summary>
        static string Percent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Crystal's division of an automatic gauge range: about nine of 1, 2 or 5 times a power of ten.</summary>
        static double NiceStep(double range)
        {
            if (range <= 0)
            {
                return 10;
            }
            double raw = range / 9, power = Math.Pow(10, Math.Floor(Math.Log10(raw))), m = raw / power;
            return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * power;
        }

        /// <summary>Crystal 3D viewing angle → RDL rotation and inclination.</summary>
        static (int rotation, int inclination) ViewAngle(string angle)
        {
            switch (angle)
            {
                case "TopView": return (0, 90);
                case "BirdsEyeView": return (30, 60);
                case "TallView":
                case "ShortView":
                case "ShorterView": return (20, 15);
                case "DistortedView":
                case "DistortedStdView": return (45, 30);
                case "GroupEyeView":
                case "GroupEmphasisView": return (10, 20);
                default: return (30, 20);
            }
        }

        internal static string Aggregate(string operation)
        {
            switch ((operation ?? string.Empty).Replace("crSummaryOperation", string.Empty))
            {
                case "Sum": return "Sum";
                case "Average": return "Avg";
                case "Maximum": return "Max";
                case "Minimum": return "Min";
                case "Count": return "Count";
                case "DistinctCount": return "CountDistinct";
                case "StandardDeviation": return "StDev";
                case "PopStandardDeviation": return "StDevP";
                case "Variance": return "Var";
                case "PopVariance": return "VarP";
                default: return null; // Median, Mode, percentiles, Nth values, weighted average, correlation, covariance
            }
        }

        static string NumberFormat(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crNumberFormat", string.Empty))
            {
                case "NoDecimal": return "#,##0";
                case "OneDecimal": return "#,##0.0";
                case "TwoDecimal": return "#,##0.00";
                case "CurrencyNoDecimal": return "C0";
                case "CurrencyTwoDecimal": return "C2";
                case "PercentNoDecimal": return "0%";
                case "PercentOneDecimal": return "0.0%";
                case "PercentTwoDecimal": return "0.00%";
                default: return null;
            }
        }

        static (bool major, bool minor) Grid(string crystal)
        {
            string g = (crystal ?? string.Empty).Replace("crGridType", string.Empty);
            return (g == "Major" || g == "Both", g == "Minor" || g == "Both");
        }

        /// <summary>The minor grid line: the major line's colour and width from the chart template, dotted.</summary>
        static XElement MinorGridBorder(XElement majorBorder)
        {
            var border = majorBorder == null ? R.E("Border", R.E("Color", "Gainsboro")) : new XElement(majorBorder);
            if (border.Elements().Any(e => e.Name.LocalName == "Style" && e.Value == "None"))
            {
                return border; // the template draws no grid line
            }
            border.Elements().Where(e => e.Name.LocalName == "Style").Remove();
            XElement color = border.Elements().FirstOrDefault(e => e.Name.LocalName == "Color");
            if (color != null)
            {
                color.AddAfterSelf(R.E("Style", "Dotted"));
            }
            else
            {
                border.AddFirst(R.E("Style", "Dotted"));
            }
            return border;
        }

        /// <summary>Crystal legend position (CrLegendPositionEnum) → RDL legend position.</summary>
        static string LegendPosition(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crLegendPosition", string.Empty))
            {
                case "UpperRight": return "TopRight";
                case "BottomCenter": return "BottomCenter";
                case "TopCenter": return "TopCenter";
                case "Left": return "LeftCenter";
                default: return "RightCenter"; // Right; Custom is placed at the right
            }
        }

        /// <summary>Crystal bar size (CrBarSizeEnum: Min, Small, Average, Large, Max) → RDL PointWidth.</summary>
        static string BarWidth(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crBarSize", string.Empty))
            {
                case "Min": return "0.2";
                case "Small": return "0.4";
                case "Average": return "0.6";
                case "Large": return "0.8";
                case "Max": return "1";
                default: return null;
            }
        }

        static string Marker(string crystal)
        {
            string m = (crystal ?? string.Empty).Replace("crMarkerShape", string.Empty);
            if (m.Contains("Circle")) return "Circle";
            if (m.Contains("Diamond")) return "Diamond";
            if (m.Contains("Triangle")) return "Triangle";
            return "Square";
        }

        static string MarkerSize(string crystal)
        {
            string m = (crystal ?? string.Empty).Replace("crMarkerSize", string.Empty);
            switch (m)
            {
                case "Small": return "5pt";
                case "MediumSmall": return "6pt";
                case "MediumLarge": return "8pt";
                case "Large": return "9pt";
                default: return "7pt";
            }
        }

        static string Number(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d.ToString(CultureInfo.InvariantCulture) : "NaN";
    }
}
