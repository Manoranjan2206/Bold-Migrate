using System;
using System.Globalization;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    internal sealed class ExpressionRecord
    {
        public string Report;
        public string Model;
        public string Location;
        public string OwnerType;
        public string Property;
        public string Text;
    }

    /// <summary>
    /// Writes an object graph as JSON: every readable public property with its value, recursively.
    /// Each scalar is also streamed to the properties table with its full location, and every formula
    /// or expression met on the way is collected. One failing getter is recorded and the walk continues.
    /// </summary>
    internal sealed class ObjectDumper
    {
        // Members not walked in place, with the reason written in their place. None of them holds design
        // information that is not written elsewhere in the output.
        static readonly Dictionary<string, string> SkippedMembers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Parent"] = "back-reference to the owning object, which is already written",
            ["Site"] = "back-reference to the hosting container (no report content)",
            ["Container"] = "back-reference to the hosting container (no report content)",
            ["ReportAppServer"] = "name of the report application server connection (no report content)",
            ["ReportClientDocument"] = "the RAS model of this report, written under reportAppServer",
            ["Subreports"] = "each subreport is written as its own report under engine and reportAppServer",
            ["Rows"] = "record data, not design: needs a database connection or saved data (see HasSavedData)",
            ["HasRecords"] = "record data, not design: evaluating it runs the report against the database",
            ["ReportRequestStatus"] = "status of a report run, not design",
            ["RowsetController"] = "record data access, not design (the generated SQL is written under reportAppServer.sqlStatement)",
            ["DatabaseController"] = "database editing API; the database definition is written under DataDefController.Database",
        };

        // String properties that hold formula or expression text (formula fields, SQL expressions,
        // selection formulas, conditional formatting formulas, SQL commands).
        static readonly HashSet<string> ExpressionProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "Text", "FormulaText", "FreeEditingText", "CommandText", "Formula", "Expression", "ConditionFormula",
            "RecordSelectionFormula", "GroupSelectionFormula", "SavedRecordSelectionFormula", "SavedGroupSelectionFormula",
        };

        // "Text" is only an expression on these owners; on a TextObject it is display text.
        static readonly string[] ExpressionOwners = { "Formula", "Expression", "Filter", "Command", "Condition" };

        /// <summary>Text written in place of binary data that was saved to the assets folder.</summary>
        public const string AssetMarker = "saved to ";

        readonly Utf8JsonWriter _writer;
        readonly CsvWriter _properties;
        readonly LimitationScanner _limitations;
        readonly string _assetDirectory;
        readonly int _maxDepth;
        readonly int _maxItems;
        readonly HashSet<object> _ancestors = new HashSet<object>(ReferenceComparer.Instance);
        readonly List<string> _path = new List<string>();
        readonly List<string> _ownerTypes = new List<string>();
        readonly HashSet<string> _reachedProperties;
        int _assetCount;

        public ObjectDumper(Utf8JsonWriter writer, CsvWriter properties, LimitationScanner limitations, string assetDirectory,
                            HashSet<string> reachedProperties, int maxDepth, int maxItems)
        {
            _writer = writer;
            _properties = properties;
            _limitations = limitations;
            _assetDirectory = assetDirectory;
            _reachedProperties = reachedProperties;
            _maxDepth = maxDepth;
            _maxItems = maxItems;
        }

        public int AssetCount => _assetCount;

        public List<ExpressionRecord> Expressions { get; } = new List<ExpressionRecord>();

        public int ObjectCount { get; private set; }

        public int ErrorCount { get; private set; }

        public int NotSupportedCount { get; private set; }

        /// <summary>Report name ("(main)" or a subreport) and object model recorded on each row.</summary>
        public string Report { get; set; } = "(main)";

        public string Model { get; set; } = "";

        public static bool IsSkipped(string name) => SkippedMembers.ContainsKey(name);

        /// <summary>Coverage keys of properties deliberately not walked in place, with the reason.</summary>
        public Dictionary<string, string> OmittedProperties { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public void Write(string rootName, object value)
        {
            _path.Clear();
            _path.Add(rootName);
            Write(value, 0, "", rootName);
        }

        string Location => string.Concat(_path);

        void Write(object value, int depth, string ownerType, string propertyName)
        {
            value = Reflect.UnwrapByteArray(value);
            if (Scalars.IsScalar(value))
            {
                WriteScalar(value, ownerType, propertyName);
                return;
            }

            string typeName = Reflect.TypeNameOf(value);
            if (depth >= _maxDepth || !_ancestors.Add(value))
            {
                _writer.WriteStartObject();
                _writer.WriteString("$type", typeName);
                _writer.WriteString("$truncated", depth >= _maxDepth ? "max depth reached" : "cycle: already being written higher in this branch");
                _writer.WriteEndObject();
                return;
            }

            try
            {
                ObjectCount++;
                if (Reflect.TryGetKeyedItems(value, out List<KeyValuePair<string, object>> keyed))
                {
                    AccountForCollectionMembers(value);
                    WriteKeyedCollection(keyed, depth, typeName);
                }
                else if (Reflect.IsCollection(value))
                {
                    WriteCollection(value, depth, typeName);
                }
                else
                {
                    WriteObject(value, depth, typeName);
                }
            }
            finally
            {
                _ancestors.Remove(value);
            }
        }

        void WriteScalar(object value, string ownerType, string propertyName)
        {
            if ((value is byte[] bytes && bytes.Length > 0) || value is Image)
            {
                value = SaveAsset(value) ?? value;
            }
            WriteJsonScalar(value);

            string text = Scalars.Format(value);
            _properties?.WriteRow(Report, Model, Location, propertyName, text);
            _limitations?.Observe(Report, Model, Location, string.Join(">", _ownerTypes), propertyName, text);

            if (value is string && text.Trim().Length > 0 && IsExpression(ownerType, propertyName))
            {
                Expressions.Add(new ExpressionRecord
                {
                    Report = Report,
                    Model = Model,
                    Location = Location,
                    OwnerType = ownerType,
                    Property = propertyName,
                    Text = text,
                });
            }
        }

        /// <summary>
        /// Saves embedded binary data (pictures, OLE objects, BLOBs) to the assets folder and returns the text
        /// written in its place, or null when it could not be saved.
        /// </summary>
        string SaveAsset(object value)
        {
            if (_assetDirectory == null)
            {
                return null;
            }

            try
            {
                Directory.CreateDirectory(_assetDirectory);
                // Owning item and property only: full locations exceed MAX_PATH. The full location is in properties.csv.
                string tail = string.Concat(_path.Skip(Math.Max(0, _path.Count - 2)));
                string name = SafeFileName($"{++_assetCount:D4}_{Report}_{tail}");
                string file;
                string size;
                if (value is Image image)
                {
                    file = name + ".png";
                    image.Save(Path.Combine(_assetDirectory, file), ImageFormat.Png);
                    size = $"{image.Width}x{image.Height} image";
                }
                else
                {
                    var bytes = (byte[])value;
                    file = name + ExtensionOf(bytes);
                    File.WriteAllBytes(Path.Combine(_assetDirectory, file), bytes);
                    size = $"{bytes.Length} bytes";
                }
                return $"<{size}> {AssetMarker}{Path.GetFileName(_assetDirectory)}/{file}";
            }
            catch (Exception ex)
            {
                ErrorCount++;
                _properties?.WriteRow(Report, Model, Location, "$error", "saving binary data: " + Describe(ex));
                return null;
            }
        }

        public static string ExtensionOf(byte[] bytes)
        {
            switch (FormatOf(bytes))
            {
                case "PNG": return ".png";
                case "JPEG": return ".jpg";
                case "GIF": return ".gif";
                case "BMP": return ".bmp";
                case "WMF": return ".wmf";
                case "EMF": return ".emf";
                case "TIFF": return ".tif";
                default: return ".bin";
            }
        }

        /// <summary>Image or document format from the leading signature bytes, or "unknown".</summary>
        public static string FormatOf(byte[] bytes)
        {
            bool Starts(params byte[] magic) => bytes.Length >= magic.Length && !magic.Where((b, i) => bytes[i] != b).Any();

            if (Starts(0x89, 0x50, 0x4E, 0x47)) return "PNG";
            if (Starts(0xFF, 0xD8, 0xFF)) return "JPEG";
            if (Starts(0x47, 0x49, 0x46, 0x38)) return "GIF";
            if (Starts(0x42, 0x4D)) return "BMP";
            if (Starts(0xD7, 0xCD, 0xC6, 0x9A)) return "WMF";
            if (Starts(0x01, 0x00, 0x00, 0x00) && bytes.Length > 44 && bytes[40] == 0x20 && bytes[41] == 0x45 && bytes[42] == 0x4D && bytes[43] == 0x46) return "EMF";
            if (Starts(0x49, 0x49, 0x2A, 0x00) || Starts(0x4D, 0x4D, 0x00, 0x2A)) return "TIFF";
            return "unknown";
        }

        static string SafeFileName(string text)
        {
            var name = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                name.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            return name.Length > 80 ? name.ToString(0, 80) : name.ToString();
        }

        static bool IsExpression(string ownerType, string propertyName) =>
            ExpressionProperties.Contains(propertyName) &&
            (propertyName != "Text" || ExpressionOwners.Any(o => ownerType.IndexOf(o, StringComparison.Ordinal) >= 0));

        /// <summary>A collection's own members (Count, Item, ...) are represented by the list of its items.</summary>
        void AccountForCollectionMembers(object collection)
        {
            IEnumerable<PropertyInfo> members = Reflect.IsCom(collection)
                ? Reflect.AllComInterfacesOf(collection).SelectMany(t => new[] { t }.Concat(t.GetInterfaces()))
                         .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                : TypeAndBases(collection.GetType())
                      .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                      .Concat(collection.GetType().GetInterfaces().SelectMany(i => i.GetProperties()));
            foreach (PropertyInfo member in members)
            {
                string key = ApiCoverage.Key(member);
                if (!OmittedProperties.ContainsKey(key))
                {
                    OmittedProperties[key] = "collection member, represented by the written list of items";
                }
            }
        }

        static IEnumerable<Type> TypeAndBases(Type type)
        {
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                yield return t;
            }
        }

        void WriteCollection(object collection, int depth, string typeName)
        {
            AccountForCollectionMembers(collection);
            _writer.WriteStartArray();
            int index = 0;
            try
            {
                foreach (object item in Reflect.Items(collection))
                {
                    if (index == _maxItems)
                    {
                        _writer.WriteStringValue($"$truncated: more than {_maxItems} items");
                        break;
                    }
                    _path.Add($"[{index}]{NameSuffix(item)}");
                    try
                    {
                        Write(item, depth + 1, typeName, "");
                    }
                    finally
                    {
                        _path.RemoveAt(_path.Count - 1);
                    }
                    index++;
                }
            }
            catch (Exception ex)
            {
                WriteError(ex);
            }
            _writer.WriteEndArray();
        }

        void WriteKeyedCollection(List<KeyValuePair<string, object>> entries, int depth, string typeName)
        {
            _writer.WriteStartObject();
            _writer.WriteString("$type", typeName);
            var scalarValues = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> entry in entries)
            {
                // Unset conditional formulas still exist as empty objects; only written formulas are kept.
                if (!Scalars.IsScalar(entry.Value) && Reflect.TryGet(entry.Value, "Text", out object text) && string.IsNullOrEmpty(text as string))
                {
                    continue;
                }
                // Per-locale strings (field and parameter names keyed by CeLocale) repeat one value ~100 times;
                // only the first occurrence of each distinct value is kept.
                if (Scalars.IsScalar(entry.Value) && !scalarValues.Add(Scalars.Format(entry.Value)))
                {
                    continue;
                }
                _writer.WritePropertyName(entry.Key);
                _path.Add($"[{entry.Key}]");
                try
                {
                    Write(entry.Value, depth + 1, typeName, entry.Key);
                }
                finally
                {
                    _path.RemoveAt(_path.Count - 1);
                }
            }
            _writer.WriteEndObject();
        }

        void WriteObject(object value, int depth, string typeName)
        {
            _writer.WriteStartObject();
            _writer.WriteString("$type", typeName);
            _ownerTypes.Add(ShortTypeName(typeName));
            try
            {
                WriteProperties(value, depth, typeName);
            }
            finally
            {
                _ownerTypes.RemoveAt(_ownerTypes.Count - 1);
            }
            _writer.WriteEndObject();
        }

        void WriteProperties(object value, int depth, string typeName)
        {
            foreach (PropertyInfo property in Reflect.PropertiesOf(value))
            {
                string omitted = SkippedMembers.TryGetValue(property.Name, out string reason) ? reason
                    : IsDuplicateView(typeName, property.Name) ? "same objects as Areas[], which are written in full"
                    : null;
                if (omitted != null)
                {
                    foreach (PropertyInfo equivalent in EquivalentsOf(value, property))
                    {
                        OmittedProperties[ApiCoverage.Key(equivalent)] = omitted;
                    }
                    _writer.WritePropertyName(property.Name);
                    _writer.WriteStartObject();
                    _writer.WriteString("$omitted", omitted);
                    _writer.WriteEndObject();
                    continue;
                }

                foreach (PropertyInfo equivalent in EquivalentsOf(value, property))
                {
                    _reachedProperties?.Add(ApiCoverage.Key(equivalent));
                }
                _writer.WritePropertyName(property.Name);
                _path.Add("." + property.Name);
                try
                {
                    if (Scalars.IsRedacted(property.Name))
                    {
                        WriteScalar("<redacted>", typeName, property.Name);
                        continue;
                    }

                    object propertyValue;
                    try
                    {
                        propertyValue = property.GetValue(value, null);
                    }
                    catch (Exception ex)
                    {
                        WriteError(ex);
                        continue;
                    }
                    Write(propertyValue, depth + 1, typeName, property.Name);
                }
                finally
                {
                    _path.RemoveAt(_path.Count - 1);
                }
            }

            // RAS PropertyBag (connection attributes and similar): PropertyIDs plus a string indexer.
            if (Reflect.IsPropertyBag(value))
            {
                WritePropertyBagEntries(value, depth, typeName);
            }

            // Enum-indexed properties of an ordinary object, e.g. LongName[CeLocale] on RAS fields and parameters.
            if (Reflect.IsCom(value))
            {
                foreach (PropertyInfo indexer in Reflect.EnumIndexersOf(value))
                {
                    foreach (PropertyInfo equivalent in EquivalentsOf(value, indexer))
                    {
                        _reachedProperties?.Add(ApiCoverage.Key(equivalent));
                    }
                    _writer.WritePropertyName(indexer.Name);
                    _path.Add("." + indexer.Name);
                    try
                    {
                        WriteKeyedCollection(Reflect.EnumIndexedValues(value, indexer), depth + 1, typeName);
                    }
                    finally
                    {
                        _path.RemoveAt(_path.Count - 1);
                    }
                }
            }
        }

        /// <summary>
        /// Both report definitions list the same areas, sections and objects more than once; only the Areas
        /// tree is written. Engine: Areas[].Sections[] plus Sections and ReportObjects. RAS: Areas[] plus
        /// ReportHeaderArea, PageHeaderArea, DetailArea, PageFooterArea and ReportFooterArea.
        /// </summary>
        static bool IsDuplicateView(string typeName, string propertyName)
        {
            if (typeName == "CrystalDecisions.CrystalReports.Engine.ReportDefinition")
            {
                return propertyName == "Sections" || propertyName == "ReportObjects";
            }
            bool isRasReportDefinition = typeName.Split(new[] { " + " }, StringSplitOptions.None).Any(t =>
                t == "CrystalDecisions.ReportAppServer.ReportDefModel.ReportDefinition" ||
                t == "CrystalDecisions.ReportAppServer.ReportDefModel.ISCRReportDefinition");
            return isRasReportDefinition && propertyName != "Areas" && propertyName.EndsWith("Area", StringComparison.Ordinal);
        }

        /// <summary>
        /// The property itself plus the same-named property on every interface the object implements: all Crystal
        /// COM interfaces for RAS objects, the declared .NET interfaces (such as IReportID) for Engine objects.
        /// </summary>
        static IEnumerable<PropertyInfo> EquivalentsOf(object value, PropertyInfo property) =>
            Reflect.IsCom(value)
                ? new[] { property }.Concat(Reflect.EquivalentProperties(value, property.Name))
                : new[] { property }.Concat(value.GetType().GetInterfaces()
                      .Select(i => i.GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                      .Where(p => p != null));

        /// <summary>Last segment of the primary type, e.g. "BoxObject" for an owner-chain entry.</summary>
        static string ShortTypeName(string typeName)
        {
            string first = typeName.Split(new[] { " + " }, StringSplitOptions.None)[0];
            return first.Substring(first.LastIndexOf('.') + 1);
        }

        void WritePropertyBagEntries(object bag, int depth, string typeName)
        {
            _writer.WritePropertyName("$entries");
            _writer.WriteStartObject();
            try
            {
                foreach (KeyValuePair<string, object> entry in Reflect.BagEntries(bag))
                {
                    _writer.WritePropertyName(entry.Key);
                    _path.Add($"[{entry.Key}]");
                    try
                    {
                        Write(Scalars.IsRedacted(entry.Key) ? "<redacted>" : entry.Value, depth + 1, typeName, entry.Key);
                    }
                    finally
                    {
                        _path.RemoveAt(_path.Count - 1);
                    }
                }
            }
            catch (Exception ex)
            {
                _writer.WritePropertyName("$error");
                WriteError(ex);
            }
            _writer.WriteEndObject();
        }

        /// <summary>
        /// Records a failing getter. NotSupportedException is the API declining a member in this context
        /// (for example Engine members on a subreport, which the RAS model covers), not a read failure.
        /// </summary>
        void WriteError(Exception ex)
        {
            Exception inner = ex;
            while (inner is TargetInvocationException && inner.InnerException != null)
            {
                inner = inner.InnerException;
            }
            string kind = inner is NotSupportedException ? "$notSupported" : "$error";
            if (kind == "$error")
            {
                ErrorCount++;
            }
            else
            {
                NotSupportedCount++;
            }
            _writer.WriteStartObject();
            _writer.WriteString(kind, Describe(ex));
            _writer.WriteEndObject();
            _properties?.WriteRow(Report, Model, Location, kind, Describe(ex));
        }

        /// <summary>"(Name)" for collection items that have a name, so locations read like the designer.</summary>
        static string NameSuffix(object item)
        {
            if (item == null || Scalars.IsScalar(item))
            {
                return "";
            }
            foreach (string member in new[] { "Name", "FormulaName", "ParameterFieldName" })
            {
                if (Reflect.TryGet(item, member, out object name) && name is string text && text.Length > 0)
                {
                    return "(" + text + ")";
                }
            }
            return "";
        }

        void WriteJsonScalar(object value)
        {
            switch (value)
            {
                case null:
                case DBNull _:
                    _writer.WriteNullValue();
                    return;
                case bool b:
                    _writer.WriteBooleanValue(b);
                    return;
                case sbyte _:
                case byte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _:
                    _writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                    return;
                case ulong u:
                    _writer.WriteNumberValue(u);
                    return;
                case float f:
                    WriteDouble(f);
                    return;
                case double d:
                    WriteDouble(d);
                    return;
                case decimal m:
                    _writer.WriteNumberValue(m);
                    return;
                case Font font:
                    _writer.WriteStartObject();
                    _writer.WriteString("Name", font.Name);
                    _writer.WriteNumber("SizeInPoints", font.SizeInPoints);
                    _writer.WriteString("Style", font.Style.ToString());
                    _writer.WriteNumber("GdiCharSet", font.GdiCharSet);
                    _writer.WriteEndObject();
                    return;
                case Color color:
                    _writer.WriteStartObject();
                    _writer.WriteString("Name", color.Name);
                    _writer.WriteString("Argb", "#" + color.ToArgb().ToString("X8", CultureInfo.InvariantCulture));
                    _writer.WriteEndObject();
                    return;
                default:
                    _writer.WriteStringValue(Scalars.Format(value));
                    return;
            }
        }

        void WriteDouble(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                _writer.WriteStringValue(d.ToString("R", CultureInfo.InvariantCulture));
            }
            else
            {
                _writer.WriteNumberValue(d);
            }
        }

        public static string Describe(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null)
            {
                ex = ex.InnerException;
            }
            return $"{ex.GetType().Name}: {ex.Message}";
        }

        sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            public new bool Equals(object x, object y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
