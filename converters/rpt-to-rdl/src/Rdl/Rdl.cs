using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;

namespace BoldReports.Convertor.CrystalReportToSSRS.Rdl
{
    /// <summary>RDL 2016/01 element builders and Crystal → RDL unit and colour conversions.</summary>
    internal static class R
    {
        public static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
        public static readonly XNamespace Rd = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";

        public const double TwipsPerInch = 1440.0;
        public const double TwipsPerPoint = 20.0;

        /// <summary>An RDL element; null content is skipped, so optional children can be passed as null.</summary>
        public static XElement E(string name, params object[] content) => new XElement(Ns + name, content);

        public static XElement RdE(string name, params object[] content) => new XElement(Rd + name, content);

        /// <summary>An element only when <paramref name="value"/> is not null.</summary>
        public static XElement Opt(string name, string value) => value == null ? null : E(name, value);

        public static string Inches(double twips) =>
            (Math.Max(0, twips) / TwipsPerInch).ToString("0.#####", CultureInfo.InvariantCulture) + "in";

        public static string Points(double points) => points.ToString("0.##", CultureInfo.InvariantCulture) + "pt";

        public static string TwipsToPoints(double twips) => Points(twips / TwipsPerPoint);

        public static string Bool(bool value) => value ? "true" : "false";

        /// <summary>
        /// A Crystal colour (COLORREF 0x00BBGGRR, as a decimal number) as RDL "#rrggbb". Crystal's "no colour"
        /// (0xFFFFFFFF) and "default colour" (0xFFFFFFFE) return null: the RDL default (transparent / automatic) applies.
        /// </summary>
        public static string Color(string colorRef)
        {
            if (!uint.TryParse(colorRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
            {
                if (!long.TryParse(colorRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out long signed))
                {
                    return null;
                }
                value = unchecked((uint)signed);
            }
            if (value == 0xFFFFFFFF || value == 0xFFFFFFFE)
            {
                return null;
            }
            uint r = value & 0xFF, g = (value >> 8) & 0xFF, b = (value >> 16) & 0xFF;
            return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", r, g, b);
        }

        /// <summary>A VB string literal.</summary>
        public static string Quote(string text) => "\"" + (text ?? string.Empty).Replace("\"", "\"\"") + "\"";

        /// <summary>
        /// The RDL Value for literal text: plain text, except text starting with '=' which would read as an expression.
        /// </summary>
        public static string Literal(string text) =>
            text != null && text.StartsWith("=", StringComparison.Ordinal) ? "=" + Quote(text) : text ?? string.Empty;

        /// <summary>The body of an expression (without the leading '=').</summary>
        public static string Body(string expression) =>
            expression != null && expression.StartsWith("=", StringComparison.Ordinal) ? expression.Substring(1) : expression;

        public static bool IsExpression(string value) => value != null && value.StartsWith("=", StringComparison.Ordinal);

        /// <summary>Removes empty Style elements and returns the element, for tidy output.</summary>
        public static XElement Tidy(XElement element)
        {
            // Only empty Style containers: Border/Style holds a value ("Solid") and must stay.
            foreach (XElement style in element.Descendants(Ns + "Style").Where(s => !s.HasElements && s.Value.Length == 0).ToList())
            {
                style.Remove();
            }
            return element;
        }
    }

    /// <summary>Report item, group and dataset names, unique within one RDL file.</summary>
    internal sealed class NameScope
    {
        readonly HashSet<string> _used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string Unique(string name, string fallback) => RdlNames.Unique(RdlNames.Identifier(name, fallback), _used);

        public bool Reserve(string name) => _used.Add(name);
    }
}
