using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// A country's states and provinces from Bold Reports' own shape data (the ShapeData folder of the installed Bold
    /// Reports Report Designer): the shapes the designer's Shapes list loads, and embeds in the report, when that country
    /// is chosen. The map then carries exactly what Bold writes for it: the same outlines, as WKB vector data, and the
    /// same map fields (every property of the GeoJSON feature), bound on the feature's name property.
    /// </summary>
    /// <remarks>
    /// Bold keeps no reference to the chosen shape in the RDL (its designer shows "Default [Data]" for every map it
    /// opens from a file: the shapes are the report's own), and an RDL MapShapefile source naming a Bold shape is not
    /// loaded by the designer, so the shapes are embedded. Without an installed designer, null: the converter's own
    /// Natural Earth shapes are used.
    /// </remarks>
    internal sealed class BoldMapShapes
    {
        /// <summary>Bold's whole-country shape files, by the ISO code of the converter's state layers.</summary>
        static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["IND"] = "india",
            ["USA"] = "usa_states",
            ["BRA"] = "brazil",
            ["ZAF"] = "south_africa",
        };

        public string File { get; private set; }
        public string NameField { get; private set; }
        readonly List<Feature> _features = new List<Feature>();
        readonly List<(string name, string type)> _fields = new List<(string, string)>();

        sealed class Feature
        {
            public string Name;
            public List<(string name, string value)> Fields = new List<(string, string)>();
            public string VectorData;
        }

        /// <summary>The installed Bold Reports Report Designer's ShapeData folder, or null.</summary>
        static string ShapeDataFolder()
        {
            var candidates = new List<string>();
            string designer = Environment.GetEnvironmentVariable("BOLD_REPORTS_DESIGNER_DIR");
            if (!string.IsNullOrEmpty(designer))
            {
                candidates.Add(Path.Combine(designer, "ShapeData"));
            }
            foreach (string programFiles in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles") })
            {
                if (!string.IsNullOrEmpty(programFiles))
                {
                    candidates.Add(Path.Combine(programFiles, "Bold Reports", "Report Designer", "ShapeData"));
                }
            }
            return candidates.FirstOrDefault(Directory.Exists);
        }

        static readonly string[] NameFields = { "name", "st_nm" };

        static readonly Dictionary<string, BoldMapShapes> Cache = new Dictionary<string, BoldMapShapes>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Bold's shapes for a country (the ISO code of a state layer), or null when Bold has none or none is installed.</summary>
        public static BoldMapShapes For(string countryCode)
        {
            if (countryCode == null || !Files.TryGetValue(countryCode, out string file))
            {
                return null;
            }
            lock (Cache)
            {
                if (Cache.TryGetValue(file, out BoldMapShapes cached))
                {
                    return cached;
                }
                BoldMapShapes shapes = null;
                string folder = ShapeDataFolder();
                string path = folder == null ? null : Path.Combine(folder, file + ".js");
                if (path != null && System.IO.File.Exists(path))
                {
                    try
                    {
                        shapes = Read(path, file);
                    }
                    catch (Exception ex) when (ex is JsonException || ex is IOException || ex is InvalidOperationException || ex is FormatException)
                    {
                        shapes = null;
                    }
                }
                Cache[file] = shapes;
                return shapes;
            }
        }

        /// <summary>Reads a Bold shape file: a GeoJSON feature collection (a .js file holding the JSON).</summary>
        static BoldMapShapes Read(string path, string file)
        {
            string text = System.IO.File.ReadAllText(path);
            int start = text.IndexOf('{');
            using (JsonDocument document = JsonDocument.Parse(text.Substring(start), new JsonDocumentOptions { AllowTrailingCommas = true }))
            {
                var shapes = new BoldMapShapes { File = file };
                JsonElement features = document.RootElement.GetProperty("features");
                var fieldTypes = new Dictionary<string, string>();
                var order = new List<string>();
                foreach (JsonElement feature in features.EnumerateArray())
                {
                    if (!feature.TryGetProperty("geometry", out JsonElement geometry) || geometry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var item = new Feature { VectorData = Wkb(geometry) };
                    if (item.VectorData == null)
                    {
                        continue;
                    }
                    if (feature.TryGetProperty("properties", out JsonElement properties) && properties.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty property in properties.EnumerateObject())
                        {
                            string type = property.Value.ValueKind == JsonValueKind.Number
                                ? (property.Value.TryGetInt64(out _) ? "Integer" : "Float")
                                : "String";
                            if (!fieldTypes.TryGetValue(property.Name, out string known))
                            {
                                fieldTypes[property.Name] = type;
                                order.Add(property.Name);
                            }
                            else if (known != type)
                            {
                                fieldTypes[property.Name] = known == "Integer" && type == "Float" ? "Float" : "String";
                            }
                            string value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()
                                : property.Value.ValueKind == JsonValueKind.Number ? property.Value.GetRawText()
                                : property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetRawText();
                            item.Fields.Add((property.Name, value));
                        }
                    }
                    shapes._features.Add(item);
                }
                // The name the places bind to: "name", else Bold India's "st_nm", else the first text property.
                shapes.NameField = NameFields.FirstOrDefault(order.Contains)
                                   ?? order.FirstOrDefault(n => fieldTypes[n] == "String");
                if (shapes.NameField == null || shapes._features.Count == 0)
                {
                    return null;
                }
                foreach (Feature feature in shapes._features)
                {
                    feature.Name = feature.Fields.FirstOrDefault(f => f.name == shapes.NameField).value;
                }
                shapes._fields.AddRange(order.Select(n => (n, fieldTypes[n])));
                return shapes;
            }
        }

        // ----- WKB ---------------------------------------------------------------------------------------------------

        /// <summary>A GeoJSON Polygon or MultiPolygon as base64 WKB, always a MultiPolygon (as Bold's designer writes it).</summary>
        static string Wkb(JsonElement geometry)
        {
            string type = geometry.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
            if (!geometry.TryGetProperty("coordinates", out JsonElement coordinates))
            {
                return null;
            }
            List<JsonElement> polygons;
            if (type == "Polygon")
            {
                polygons = new List<JsonElement> { coordinates };
            }
            else if (type == "MultiPolygon")
            {
                polygons = coordinates.EnumerateArray().ToList();
            }
            else
            {
                return null;
            }
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((byte)1);
                writer.Write(6u);
                writer.Write((uint)polygons.Count);
                foreach (JsonElement polygon in polygons)
                {
                    List<JsonElement> rings = polygon.EnumerateArray().ToList();
                    writer.Write((byte)1);
                    writer.Write(3u);
                    writer.Write((uint)rings.Count);
                    foreach (JsonElement ring in rings)
                    {
                        List<JsonElement> points = ring.EnumerateArray().ToList();
                        writer.Write((uint)points.Count);
                        foreach (JsonElement point in points)
                        {
                            writer.Write(point[0].GetDouble());
                            writer.Write(point[1].GetDouble());
                        }
                    }
                }
                writer.Flush();
                return Convert.ToBase64String(stream.ToArray());
            }
        }

        // ----- Names ---------------------------------------------------------------------------------------------------

        /// <summary>A name for matching: upper case letters and digits only, "&amp;" read as "and".</summary>
        static string Normal(string text)
        {
            var builder = new StringBuilder();
            foreach (char c in (text ?? string.Empty).Replace("&", " and ").ToUpperInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(c);
                }
            }
            return builder.ToString();
        }

        /// <summary>How far apart two normal names are: 0 when one holds the other (at least five letters), else the edit distance.</summary>
        static int Distance(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0)
            {
                return int.MaxValue;
            }
            string shorter = a.Length <= b.Length ? a : b, longer = shorter == a ? b : a;
            if (shorter.Length >= 5 && longer.Contains(shorter))
            {
                return 0;
            }
            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++)
            {
                previous[j] = j;
            }
            for (int i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                }
                (previous, current) = (current, previous);
            }
            return previous[b.Length];
        }

        /// <summary>
        /// The Bold shape name for each spelling of a place: Bold's names themselves, and every name and alternative of the
        /// converter's own shape for the same place (matched by name: equal, one holding the other, or a few letters apart).
        /// </summary>
        public List<(string spelling, string bold)> Spellings(IEnumerable<IEnumerable<string>> placeNames)
        {
            var result = new List<(string, string)>();
            var seen = new HashSet<string>();
            void Add(string spelling, string bold)
            {
                string key = (spelling ?? string.Empty).Trim().ToUpperInvariant();
                if (key.Length > 0 && seen.Add(key))
                {
                    result.Add((key, bold));
                }
            }
            foreach (Feature feature in _features.Where(f => !string.IsNullOrEmpty(f.Name)))
            {
                Add(feature.Name, feature.Name);
            }
            foreach (List<string> names in placeNames.Select(n => n.ToList()))
            {
                Feature best = null;
                int bestDistance = int.MaxValue;
                foreach (Feature feature in _features.Where(f => !string.IsNullOrEmpty(f.Name)))
                {
                    string bold = Normal(feature.Name);
                    foreach (string name in names.Where(n => n.Length > 2))
                    {
                        int distance = Distance(Normal(name), bold);
                        if (distance < bestDistance)
                        {
                            best = feature;
                            bestDistance = distance;
                        }
                    }
                }
                int length = Normal(names[0]).Length;
                if (best != null && bestDistance <= Math.Max(2, length / 5))
                {
                    foreach (string name in names)
                    {
                        Add(name, best.Name);
                    }
                }
            }
            return result;
        }

        /// <summary>How many of the places name one of Bold's shapes (directly or through a known spelling).</summary>
        public static int Matched(IEnumerable<string> places, List<(string spelling, string bold)> spellings)
        {
            var keys = new HashSet<string>(spellings.Select(s => s.spelling));
            return places.Count(p => keys.Contains((p ?? string.Empty).Trim().ToUpperInvariant()));
        }

        // ----- RDL -----------------------------------------------------------------------------------------------------

        /// <summary>The binding: the place, in any case or spelling, mapped to Bold's shape name.</summary>
        public static string Binding(string categoryBody, List<(string spelling, string bold)> spellings)
        {
            string place = "UCase(Trim(CStr(" + categoryBody + ")))";
            IEnumerable<string> cases = spellings.GroupBy(s => s.bold).Select(g =>
                string.Join(" Or ", g.Select(s => place + " = " + Quote(s.spelling))) + ", " + Quote(g.Key));
            return "Switch(" + string.Join(", ", cases) + ", True, CStr(" + categoryBody + "))";
        }

        static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

        /// <summary>Replaces a map template's polygon layer shapes and fields with Bold's (template in no namespace).</summary>
        public void Apply(XElement template)
        {
            XElement polygonLayer = template.Descendants("MapPolygonLayer").First();
            polygonLayer.Descendants("MapBindingFieldPair").First().Element("FieldName").Value = NameField;
            polygonLayer.Element("MapFieldDefinitions").ReplaceNodes(_fields.Select(f =>
                new XElement("MapFieldDefinition", new XElement("Name", f.name), new XElement("DataType", f.type))));
            polygonLayer.Element("MapPolygons").ReplaceNodes(_features.Select(feature =>
                new XElement("MapPolygon",
                    new XElement("VectorData", feature.VectorData),
                    new XElement("MapFields", feature.Fields.Where(f => f.value != null).Select(f =>
                        new XElement("MapField", new XElement("Name", f.name), new XElement("Value", f.value)))))));
            template.Descendants("MapCustomView").First().Element("Zoom").Value = "100";
        }
    }
}
