using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// Crystal map object → RDL Map. The object models expose only a map's place and border; the print engine gives the
    /// rest (MapRecovery writes it as the item's MapDefinition): the condition (place) field and the summary that colours
    /// it, the theme (ranged: number of intervals, distribution method, highest and lowest interval colours), the title
    /// and the legend title. The places saved with the report choose the shapes, as Crystal's own map matching does: the
    /// countries of the world, or the states and provinces of one country (Natural Earth admin-1). Without a recovered
    /// definition the map is bound to what the report shows (the outermost text group and its summary) on a world map.
    /// </summary>
    internal sealed partial class ItemMapper
    {
        static XElement _worldMap;
        static XElement _mapShapes;

        /// <summary>The map template (its country shapes, legend, viewport...), read once from the embedded resource.</summary>
        static XElement WorldMap() => _worldMap ?? (_worldMap = Resource("BoldReports.Convertor.CrystalReportToSSRS.WorldMap.xml"));

        /// <summary>The states and provinces of large countries, one Layer per country, read once from the embedded resource.</summary>
        static XElement MapShapes() => _mapShapes ?? (_mapShapes = Resource("BoldReports.Convertor.CrystalReportToSSRS.MapShapes.xml"));

        static XElement Resource(string name)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                return XElement.Load(stream);
            }
        }

        /// <summary>Spellings of countries in business data that the world map names differently (the map's name to the data's).</summary>
        static readonly (string map, string[] data)[] CountryNames =
        {
            ("United States of America", new[] { "USA", "US", "U.S.A.", "U.S.", "United States", "United States of America" }),
            ("United Kingdom", new[] { "UK", "U.K.", "Great Britain", "GB", "England", "Britain" }),
            ("Czech Republic", new[] { "Czechia", "Czech Rep." }),
            ("South Korea", new[] { "Korea", "Republic of Korea", "Korea, Republic of", "Korea (South)" }),
            ("North Korea", new[] { "Korea, North", "Korea (North)" }),
            ("Russia", new[] { "Russian Federation" }),
            ("The Bahamas", new[] { "Bahamas" }),
            ("Republic of Serbia", new[] { "Serbia" }),
            ("United Republic of Tanzania", new[] { "Tanzania" }),
            ("Vietnam", new[] { "Viet Nam" }),
            ("Myanmar", new[] { "Burma" }),
            ("Democratic Republic of the Congo", new[] { "Congo (Kinshasa)", "DR Congo", "Congo, Democratic Republic of the" }),
            ("Republic of Congo", new[] { "Congo (Brazzaville)", "Congo" }),
            ("Macedonia", new[] { "North Macedonia" }),
            ("Swaziland", new[] { "Eswatini" }),
            ("East Timor", new[] { "Timor-Leste" }),
            ("Iran", new[] { "Iran, Islamic Republic of" }),
            ("Syria", new[] { "Syrian Arab Republic" }),
            ("Laos", new[] { "Lao PDR" }),
        };

        // How Crystal draws a map that the print engine does not describe: places without data in pale green with dark
        // green outlines, places with data outlined in grey, the legend over the lower left of the map (measured on the
        // preview thumbnail Crystal saves in the .rpt).
        const string NoDataColor = "#98fb98", NoDataOutline = "#006400", DataOutline = "#969696";

        /// <summary>What a map shows and how, from the recovered definition or from the report's groups.</summary>
        sealed class MapSpec
        {
            public string Category;      // the place expression ("=Fields!State.Value")
            public string Value;         // the colouring value ("=Sum(Fields!Sales.Value)")
            public string Aggregate;     // "Sum", "Count"...
            public string Basis;         // "sum of Sales by State"
            public string Title;         // the map title (null: none)
            public string LegendCaption; // the legend title
            public bool Recovered;       // from the print engine
            public CNode Definition;     // the recovered MapDefinition
            public string Distribution = "EqualDistribution";
            public int? Buckets;
            public string StartColor = "#072448", MiddleColor = "#54d2d2", EndColor = "#ffcb00";
            public string LegendFormat = "N0";
            public List<string> Places = new List<string>();
            public List<double> Totals = new List<double>();
        }

        XElement MapGeographic(CNode item, SectionSlot slot)
        {
            // Without a data set there is nothing to bind the map to: a rectangle keeps its place and border.
            if (_ctx.DataSetName == null)
            {
                return MapPlaceholder(item, slot, "Map");
            }
            CNode definition = item.Obj("MapDefinition");
            MapSpec spec = definition == null ? null : RecoveredMap(definition);
            if (spec == null)
            {
                (string category, _, string value, string aggregate, string basis) = MapBinding();
                if (category != null)
                {
                    spec = new MapSpec
                    {
                        Category = category, Value = value, Aggregate = aggregate, Basis = basis,
                        Title = char.ToUpperInvariant(basis[0]) + basis.Substring(1),
                        LegendCaption = char.ToUpperInvariant(basis[0]) + Before(basis, " by ").Substring(1),
                    };
                }
            }
            if (spec == null)
            {
                return MapPlaceholder(item, slot, "Map");
            }

            Placement p = Place(item, "Map");
            (XElement layer, string layerNote) = ChooseShapes(spec.Places);

            // Bold Reports' own shapes of that country, when its designer is installed: what its Shapes list embeds.
            BoldMapShapes bold = layer == null ? null : BoldMapShapes.For((string)layer.Attribute("code"));
            List<(string spelling, string bold)> spellings = null;
            if (bold != null)
            {
                spellings = bold.Spellings(layer.Elements("Shape").Select(ShapeNames));
                int boldMatched = BoldMapShapes.Matched(spec.Places, spellings);
                var own = new HashSet<string>(layer.Elements("Shape").SelectMany(ShapeNames).Select(Key));
                int ownMatched = spec.Places.Count(place => own.Contains(Key(place)));
                if (boldMatched >= ownMatched)
                {
                    layerNote = "Bold Reports' own shapes of " + (string)layer.Attribute("country") + " (ShapeData\\" + bold.File +
                                ".js, the shapes its designer embeds when that country is chosen; " + boldMatched + " of the " +
                                spec.Places.Distinct(StringComparer.OrdinalIgnoreCase).Count() + " saved places matched)";
                }
                else
                {
                    bold = null;
                }
            }

            string tooltip = "=" + R.Body(spec.Category) + " & \" : \" & Format(" + R.Body(spec.Value) + ", \"#,##0.##\")";
            var tokens = new Dictionary<string, string>
            {
                ["{{BINDING}}"] = "=" + (layer == null ? CountryBinding(spec.Category)
                    : bold != null ? BoldMapShapes.Binding(R.Body(spec.Category), spellings)
                    : StateBinding(spec.Category, layer)),
                ["{{CATEGORY}}"] = spec.Category,
                ["{{VALUE}}"] = spec.Value,
                ["{{TOOLTIP}}"] = tooltip,
                ["{{DATASET}}"] = _ctx.DataSetName,
                ["{{NAME}}"] = p.Name,
                ["{{TITLE}}"] = spec.Title ?? string.Empty,
                ["{{LEGEND}}"] = spec.LegendCaption ?? string.Empty,
            };

            // The template's elements, with the report's names and expressions filled in, in the RDL namespace.
            XElement template = new XElement(WorldMap());
            string Fill(string text)
            {
                foreach (KeyValuePair<string, string> token in tokens)
                {
                    text = text.Replace(token.Key, token.Value);
                }
                return text;
            }
            foreach (XElement leaf in template.DescendantsAndSelf().Where(e => !e.HasElements && e.Value.Contains("{{")).ToList())
            {
                leaf.Value = Fill(leaf.Value);
            }
            foreach (XAttribute attribute in template.DescendantsAndSelf().Attributes().Where(a => a.Value.Contains("{{")).ToList())
            {
                attribute.Value = Fill(attribute.Value);
            }
            if (bold != null)
            {
                bold.Apply(template);
            }
            else if (layer != null)
            {
                UseStateShapes(template, layer);
            }
            if (spec.Recovered)
            {
                DrawAsCrystal(template, spec);
            }
            foreach (XElement element in template.DescendantsAndSelf().ToList())
            {
                element.Name = R.Ns + element.Name.LocalName;
            }

            var style = R.E("Style");
            Styles.ApplyBorder(item, "Border", style, "Map/Style");
            XElement map = R.E("Map", new XAttribute("Name", p.Name),
                PositionElements(p), style, template.Elements());
            Conditions(item, slot, map, null, null);
            ApplyObjectFormat(item, slot, map, style, null, false, null);
            if (spec.Recovered)
            {
                spec.Definition.Take("ConditionFields", "Map/MapDataRegions/MapDataRegion/MapMember/Group/GroupExpressions + MapBindingFieldPair/BindingExpression",
                    "the places are drawn on " + layerNote);
                item.Rest(MapStatus.Approximated, "Map", "map setting drawn on " + layerNote);
            }
            else
            {
                item.Rest(MapStatus.Approximated, "Map",
                    "Crystal exposes no map settings (geographic field, values, map type): a world map coloured by " + spec.Basis + " is written; check the country field and value, and the map type");
            }
            return R.Tidy(map);
        }

        static string Before(string text, string marker)
        {
            int at = text.IndexOf(marker, StringComparison.Ordinal);
            return at < 0 ? text : text.Substring(0, at);
        }

        // ----- The recovered definition ------------------------------------------------------------------------------

        /// <summary>
        /// The map as the print engine describes it (MapRecovery), with every value recorded in the ledger. Null when the
        /// place or the value cannot be translated (the report's groups are used instead).
        /// </summary>
        MapSpec RecoveredMap(CNode definition)
        {
            string layout = definition.Peek("Layout");
            string place = definition.Items("ConditionFields").Select(f => f.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t));
            string summary = definition.Items("SummaryFields").Select(f => f.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t));
            if (layout != "Advanced" || place == null || summary == null)
            {
                definition.Record("Layout", MapStatus.Approximated, "Map/MapDataRegions",
                    "layout " + (layout ?? "unknown") + ": the map is bound to the report's outermost group instead");
                return null;
            }
            string category = _ctx.Formulas.Translate("{" + place + "}", FieldScopeMode.Row, "map places");
            (string function, string field, string fieldLabel) = SummaryOf(summary);
            string valueField = field == null ? null : _ctx.Formulas.Translate("{" + field + "}", FieldScopeMode.Row, "map values");
            if (category == null || function == null || valueField == null)
            {
                definition.Record("SummaryFields", MapStatus.Approximated, "MapColorRangeRule/DataValue",
                    "summary not translated (" + summary + "): the map is bound to the report's outermost group instead");
                return null;
            }

            string placeLabel = place.Substring(place.LastIndexOf('.') + 1).TrimStart('@');
            string basis = function.ToLowerInvariant() + " of " + fieldLabel + " by " + placeLabel;
            var spec = new MapSpec
            {
                Recovered = true,
                Category = category,
                Value = "=" + function + "(" + R.Body(valueField) + ")",
                Aggregate = function,
                Basis = basis,
            };
            definition.Take("Layout", "Map/MapDataRegions/MapDataRegion/MapMember/Group", "one map region per place, as Crystal's advanced layout summarizes on change of the place field");
            definition.Take("SummaryFields", "MapColorRangeRule/DataValue");
            spec.Definition = definition;

            // Title and legend title: Crystal's legend shows the title, then the subtitle (its automatic text).
            string title = definition.Take("Title", "MapTitles/MapTitle/Text");
            spec.Title = string.IsNullOrWhiteSpace(title) ? null : title;
            string legendTitle = definition.Take("LegendTitle", "MapLegends/MapLegend/MapLegendTitle/Caption");
            string legendSubtitle = definition.Take("LegendSubtitle", "MapLegends/MapLegend/MapLegendTitle/Caption",
                "RDL's legend has one title: Crystal's title and subtitle are joined; Crystal's count of places per interval is not shown (RDL's legend text keywords are #FROMVALUE and #TOVALUE)");
            spec.LegendCaption = string.Join(" ", new[] { legendTitle, legendSubtitle }.Where(t => !string.IsNullOrWhiteSpace(t)));
            if (spec.LegendCaption.Length == 0)
            {
                spec.LegendCaption = char.ToUpperInvariant(basis[0]) + Before(basis, " by ").Substring(1);
            }

            // The ranged theme: intervals, distribution and the colours Crystal blends from the lowest to the highest.
            string theme = definition.Peek("ThemeType");
            if (theme == "Ranged")
            {
                definition.Take("ThemeType", "MapPolygonRules/MapColorRangeRule", "a ranged map colours each place by the interval of its value");
                double? intervals = definition.TakeNumber("NumberOfIntervals", "MapColorRangeRule/BucketCount");
                spec.Buckets = intervals > 0 ? (int)intervals : (int?)null;
                string method = definition.Peek("DistributionMethod");
                if (method == "EqualCount")
                {
                    definition.Take("DistributionMethod", "MapColorRangeRule/DistributionType", "equal count: EqualDistribution (the same number of places in each interval)");
                }
                else
                {
                    spec.Distribution = "Optimal";
                    definition.Approx("DistributionMethod", "MapColorRangeRule/DistributionType",
                        "distribution method " + method + " is not identified: Optimal (natural breaks) is written");
                }
                string highest = R.Color(definition.Peek("HighestIntervalColor"));
                string lowest = R.Color(definition.Peek("LowestIntervalColor"));
                if (highest != null && lowest != null)
                {
                    spec.StartColor = lowest;
                    spec.EndColor = highest;
                    spec.MiddleColor = Blend(lowest, highest);
                    definition.Take("LowestIntervalColor", "MapColorRangeRule/StartColor");
                    definition.Take("HighestIntervalColor", "MapColorRangeRule/EndColor",
                        "MiddleColor is the midpoint, so RDL blends the intervals in a straight line as Crystal does");
                }
                if (definition.PeekBool("AllowEmptyIntervals"))
                {
                    definition.None("AllowEmptyIntervals", "RDL computes its buckets from the values and has no setting for empty intervals");
                }
                else
                {
                    definition.NotApplicable("AllowEmptyIntervals", "off: RDL has no setting for it and its equal-distribution buckets are not empty");
                }
            }
            else
            {
                definition.Approx("ThemeType", "MapPolygonRules/MapColorRangeRule",
                    "theme " + (theme ?? "unknown") + " (dot density, graduated, pie or bar chart symbols) is drawn as a ranged colour map");
            }

            // The places and totals saved with the report choose the shapes and the legend's number format.
            foreach (CNode saved in definition.Items("SavedData"))
            {
                string name = saved.Peek("Place");
                if (!string.IsNullOrEmpty(name))
                {
                    spec.Places.Add(name);
                }
                if (double.TryParse(saved.Peek("Total"), NumberStyles.Float, CultureInfo.InvariantCulture, out double total))
                {
                    spec.Totals.Add(total);
                }
            }
            definition.NotApplicable("SavedData", "data saved in the .rpt: chooses the map's shapes (Crystal matches the place names) and the legend's number format");
            spec.LegendFormat = LegendFormat(function == "Sum" ? spec.Totals : new List<double>());
            return spec;
        }

        /// <summary>"Sum of Table.Field" → (Sum, Table.Field, Field).</summary>
        static (string function, string field, string label) SummaryOf(string summary)
        {
            int of = summary.IndexOf(" of ", StringComparison.Ordinal);
            if (of < 0)
            {
                return (null, null, null);
            }
            string field = summary.Substring(of + 4).Trim().Trim('{', '}');
            string function;
            switch (summary.Substring(0, of).Trim().ToLowerInvariant())
            {
                case "sum": function = "Sum"; break;
                case "average": function = "Avg"; break;
                case "maximum": function = "Max"; break;
                case "minimum": function = "Min"; break;
                case "count": function = "Count"; break;
                case "distinct count": function = "CountDistinct"; break;
                case "sample standard deviation":
                case "standard deviation": function = "StDev"; break;
                case "population standard deviation": function = "StDevP"; break;
                case "sample variance":
                case "variance": function = "Var"; break;
                case "population variance": function = "VarP"; break;
                default: function = null; break;
            }
            return (function, field, field.Substring(field.LastIndexOf('.') + 1).TrimStart('@'));
        }

        /// <summary>The colour halfway between two "#rrggbb" colours.</summary>
        static string Blend(string a, string b)
        {
            int Channel(string c, int i) => int.Parse(c.Substring(1 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return "#" + string.Concat(Enumerable.Range(0, 3).Select(i => ((Channel(a, i) + Channel(b, i)) / 2).ToString("x2", CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// Crystal's legend shortens values to four significant digits with a k or M suffix (220.0k); a format with the
        /// suffix and one decimal is chosen from the largest saved total, plain numbers below a thousand.
        /// </summary>
        static string LegendFormat(List<double> totals)
        {
            double largest = totals.Count == 0 ? 0 : totals.Max(t => Math.Abs(t));
            return largest >= 1000000 ? "0,,.0M" : largest >= 1000 ? "0,.0k" : "#,##0.##";
        }

        /// <summary>The map drawn with the recovered theme, legend and title, and Crystal's fixed drawing of places.</summary>
        static void DrawAsCrystal(XElement template, MapSpec spec)
        {
            XElement rule = template.Descendants("MapColorRangeRule").First();
            rule.Element("DistributionType").Value = spec.Distribution;
            if (spec.Buckets != null)
            {
                rule.Element("DistributionType").AddAfterSelf(new XElement("BucketCount", spec.Buckets.Value.ToString(CultureInfo.InvariantCulture)));
            }
            rule.Element("LegendText").Value = "#FROMVALUE{" + spec.LegendFormat + "}-#TOVALUE{" + spec.LegendFormat + "}";
            rule.Element("StartColor").Value = spec.StartColor;
            rule.Element("MiddleColor").Value = spec.MiddleColor;
            rule.Element("EndColor").Value = spec.EndColor;

            // Places without data: pale green, dark green outline; places with data: grey outline.
            XElement polygonStyle = template.Descendants("MapPolygonTemplate").First().Element("Style");
            polygonStyle.Element("BackgroundColor").Value = NoDataColor;
            XElement border = polygonStyle.Element("Border");
            border.Element("Color").Value = "=IIf(IsNothing(" + R.Body(spec.Value) + "), " + R.Quote(NoDataOutline) + ", " + R.Quote(DataOutline) + ")";
            border.Element("Width").Value = "0.75pt";

            // The legend over the lower left of the map, plain text on white.
            XElement legend = template.Descendants("MapLegend").First();
            legend.Element("Position").Value = "LeftBottom";
            legend.Element("DockOutsideViewport").Value = "false";
            legend.Element("Style").Element("BackgroundColor").Value = "White";
            legend.Element("Style").Element("FontStyle").Value = "Normal";
            legend.Element("MapLegendTitle").Element("Style").Element("FontStyle").Value = "Normal";

            // Crystal prints a title only when the map has one.
            if (spec.Title == null)
            {
                template.Element("MapTitles")?.Remove();
            }
        }

        // ----- Shapes ------------------------------------------------------------------------------------------------

        static string Key(string text) => (text ?? string.Empty).Trim().ToUpperInvariant();

        /// <summary>
        /// The shapes Crystal's map matching would choose for the saved places: the states and provinces of the country
        /// whose names match the most places, or the world's countries (null) when they match as many or more, or when
        /// the report saved no places.
        /// </summary>
        static (XElement layer, string note) ChooseShapes(List<string> places)
        {
            if (places.Count == 0)
            {
                return (null, "a world map (no places are saved with the report to choose the shapes)");
            }
            var keys = new HashSet<string>(places.Select(Key));
            var countries = new HashSet<string>(WorldMap().Descendants("MapField")
                .Where(f => (string)f.Element("Name") == "admin").Select(f => Key((string)f.Element("Value"))));
            foreach ((string map, string[] data) in CountryNames)
            {
                foreach (string alias in data)
                {
                    countries.Add(Key(alias));
                }
            }
            int world = keys.Count(countries.Contains);
            XElement best = null;
            int bestCount = 0;
            foreach (XElement layer in MapShapes().Elements("Layer"))
            {
                var names = new HashSet<string>(layer.Elements("Shape").SelectMany(ShapeNames).Select(Key));
                int count = keys.Count(names.Contains);
                if (count > bestCount)
                {
                    best = layer;
                    bestCount = count;
                }
            }
            if (best == null || bestCount <= world)
            {
                return (null, "a world map (" + world + " of the " + keys.Count + " saved places are countries)");
            }
            return (best, "the states and provinces of " + (string)best.Attribute("country") + " (" + bestCount + " of the " + keys.Count +
                          " saved places matched; Natural Earth 1:50m shapes)");
        }

        static readonly char[] AlternativeSeparator = { '|' };

        static IEnumerable<string> ShapeNames(XElement shape) =>
            new[] { (string)shape.Attribute("name") }.Concat(((string)shape.Attribute("alt") ?? string.Empty).Split(AlternativeSeparator, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>The world map's binding: the data's country spellings mapped to the map's names.</summary>
        static string CountryBinding(string category) =>
            "Switch(" + string.Join(", ", CountryNames.Select(n =>
                "CStr(" + R.Body(category) + ") = " + string.Join(" Or CStr(" + R.Body(category) + ") = ", n.data.Select(R.Quote)) + ", " + R.Quote(n.map))) +
            ", True, CStr(" + R.Body(category) + "))";

        /// <summary>A state layer's binding: the place in any case, or an alternative name, mapped to the shape's name.</summary>
        static string StateBinding(string category, XElement layer)
        {
            string place = "UCase(Trim(CStr(" + R.Body(category) + ")))";
            IEnumerable<string> cases = layer.Elements("Shape").Select(shape =>
                string.Join(" Or ", ShapeNames(shape).Select(n => place + " = " + R.Quote(Key(n)))) + ", " + R.Quote((string)shape.Attribute("name")));
            return "Switch(" + string.Join(", ", cases) + ", True, CStr(" + R.Body(category) + "))";
        }

        /// <summary>Replaces the template's country shapes with a state layer's (fields: name, country).</summary>
        static void UseStateShapes(XElement template, XElement layer)
        {
            XElement polygonLayer = template.Descendants("MapPolygonLayer").First();
            polygonLayer.Descendants("MapBindingFieldPair").First().Element("FieldName").Value = "name";
            polygonLayer.Element("MapFieldDefinitions").ReplaceNodes(
                new XElement("MapFieldDefinition", new XElement("Name", "name"), new XElement("DataType", "String")),
                new XElement("MapFieldDefinition", new XElement("Name", "country"), new XElement("DataType", "String")));
            polygonLayer.Element("MapPolygons").ReplaceNodes(layer.Elements("Shape").Select(shape =>
                new XElement("MapPolygon",
                    new XElement("VectorData", (string)shape.Element("VectorData")),
                    new XElement("MapFields",
                        new XElement("MapField", new XElement("Name", "name"), new XElement("Value", (string)shape.Attribute("name"))),
                        new XElement("MapField", new XElement("Name", "country"), new XElement("Value", (string)layer.Attribute("country")))))));

            // The whole country fills the viewport.
            XElement view = template.Descendants("MapCustomView").First();
            view.Element("Zoom").Value = "100";
        }

        // ----- Without a recovered definition ------------------------------------------------------------------------

        /// <summary>
        /// What the map shows, from the report itself: the outermost text group (the places, expression and label), and the
        /// summary of that group that colours it (an aggregate of a summarized field; a row count when there is none).
        /// Null category when the report has no text group.
        /// </summary>
        (string category, string label, string value, string aggregate, string basis) MapBinding()
        {
            List<CNode> groups = _ctx.Report.ListOf("Groups", "Group").ToList();
            CNode group = groups.FirstOrDefault(g => (g.Peek("ConditionField/Type") ?? string.Empty).Contains("String")) ?? groups.FirstOrDefault();
            string formula = group?.Peek("ConditionField/FormulaForm");
            string category = formula == null ? null : _ctx.Formulas.Translate(formula, FieldScopeMode.Row, "map places");
            if (category == null)
            {
                return (null, null, null, null, null);
            }
            string label = group.Peek("ConditionField/Name") ?? "places";

            // The summaries of that group, in the report's order: Sum first, then any other aggregate.
            List<CNode> summaries = _ctx.Report.Element.Element("Formulas")?.Elements("SummaryField").Select(e => new CNode(e, _ctx.Ledger))
                .Where(s => string.Equals(s.Peek("Group/ConditionField/FormulaForm"), formula, StringComparison.OrdinalIgnoreCase)).ToList() ?? new List<CNode>();
            foreach (CNode summary in summaries.OrderBy(s => (s.Peek("Operation") ?? string.Empty).EndsWith("Sum", StringComparison.Ordinal) ? 0 : 1))
            {
                string function = ChartMapper.Aggregate(summary.Peek("Operation"));
                string field = _ctx.Formulas.Translate(summary.Peek("SummarizedField/FormulaForm"), FieldScopeMode.Row, "map values");
                if (function != null && field != null)
                {
                    return (category, label, "=" + function + "(" + R.Body(field) + ")", function, function.ToLowerInvariant() + " of " + (summary.Peek("SummarizedField/Name") ?? "the summary") + " by " + label);
                }
            }
            return (category, label, "=Count(1)", "Count", "the number of records by " + label);
        }
    }
}
