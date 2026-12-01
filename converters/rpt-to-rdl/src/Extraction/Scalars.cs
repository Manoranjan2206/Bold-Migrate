using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>Values written as a single cell rather than walked as objects.</summary>
    internal static class Scalars
    {
        static readonly string[] RedactedNames = { "Password" };

        public static bool IsScalar(object value)
        {
            switch (value)
            {
                case null:
                case DBNull _:
                case string _:
                case bool _:
                case char _:
                case Enum _:
                case DateTime _:
                case byte[] _:
                case Font _:
                case Color _:
                    return true;
            }

            Type type = value.GetType();
            if (type.IsPrimitive || value is decimal)
            {
                return true;
            }

            // Framework types other than collections (Type, Image, TimeSpan, Guid, ...) are written as text.
            bool isFrameworkType = type.Namespace != null && type.Namespace.StartsWith("System", StringComparison.Ordinal);
            return isFrameworkType && !Reflect.IsCom(value) && !Reflect.IsCollection(value);
        }

        public static string Format(object value)
        {
            switch (value)
            {
                case null:
                case DBNull _:
                    return "";
                case DateTime dt:
                    return dt.ToString("o");
                case byte[] bytes:
                    return $"<{bytes.Length} bytes>";
                case Font font:
                    return $"{font.Name} {font.SizeInPoints.ToString(CultureInfo.InvariantCulture)}pt {font.Style}";
                case Color color:
                    return $"{color.Name} #{color.ToArgb():X8}";
                case IFormattable formattable:
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return value.ToString();
            }
        }

        /// <summary>Set by --show-secrets: write password values instead of "&lt;redacted&gt;".</summary>
        public static bool RevealSecrets { get; set; }

        public static bool IsRedacted(string name) =>
            !RevealSecrets && RedactedNames.Any(r => name.IndexOf(r, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>
        /// Scalar properties of an object and its nested objects, as "Path=Value" pairs, for compact table cells.
        /// </summary>
        public static List<KeyValuePair<string, string>> Flatten(object value, int maxDepth, params string[] excluded)
        {
            var result = new List<KeyValuePair<string, string>>();
            Flatten(value, "", maxDepth, new HashSet<string>(excluded), result, new List<object>());
            return result;
        }

        static void Flatten(object value, string prefix, int depth, HashSet<string> excluded, List<KeyValuePair<string, string>> result, List<object> ancestors)
        {
            if (depth < 0 || value == null || ancestors.Any(a => ReferenceEquals(a, value)))
            {
                return;
            }
            ancestors.Add(value);
            try
            {
                if (Reflect.IsPropertyBag(value))
                {
                    foreach (KeyValuePair<string, object> entry in Reflect.BagEntries(value))
                    {
                        AddValue(prefix + entry.Key, entry.Key, entry.Value, depth, excluded, result, ancestors);
                    }
                    return;
                }

                if (Reflect.IsCollection(value))
                {
                    int index = 0;
                    foreach (object item in Reflect.Items(value).Take(50))
                    {
                        AddValue($"{prefix.TrimEnd('.')}[{index++}]", "", item, depth, excluded, result, ancestors);
                    }
                    return;
                }

                foreach (var property in Reflect.PropertiesOf(value))
                {
                    if (excluded.Contains(property.Name) || ObjectDumper.IsSkipped(property.Name))
                    {
                        continue;
                    }
                    object propertyValue;
                    try
                    {
                        propertyValue = property.GetValue(value, null);
                    }
                    catch (Exception ex)
                    {
                        propertyValue = "$error: " + ObjectDumper.Describe(ex);
                    }
                    AddValue(prefix + property.Name, property.Name, propertyValue, depth, excluded, result, ancestors);
                }
            }
            finally
            {
                ancestors.RemoveAt(ancestors.Count - 1);
            }
        }

        static void AddValue(string path, string name, object value, int depth, HashSet<string> excluded, List<KeyValuePair<string, string>> result, List<object> ancestors)
        {
            if (IsRedacted(name))
            {
                result.Add(new KeyValuePair<string, string>(path, "<redacted>"));
            }
            else if (IsScalar(value))
            {
                result.Add(new KeyValuePair<string, string>(path, Format(value)));
            }
            else
            {
                Flatten(value, path + ".", depth - 1, excluded, result, ancestors);
            }
        }

        public static string Join(IEnumerable<KeyValuePair<string, string>> pairs) =>
            string.Join("; ", pairs.Where(p => p.Value.Length > 0).Select(p => p.Key + "=" + p.Value));
    }

    /// <summary>UTF-8 CSV file with a header row; Excel opens it directly.</summary>
    internal sealed class CsvWriter : IDisposable
    {
        readonly StreamWriter _writer;

        public CsvWriter(string path, params string[] columns)
        {
            _writer = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            WriteRow(columns);
        }

        public int Rows { get; private set; } = -1;

        public void WriteRow(params string[] values)
        {
            _writer.WriteLine(string.Join(",", values.Select(Escape)));
            Rows++;
        }

        public void Dispose() => _writer.Dispose();

        static string Escape(string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
            {
                return value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
