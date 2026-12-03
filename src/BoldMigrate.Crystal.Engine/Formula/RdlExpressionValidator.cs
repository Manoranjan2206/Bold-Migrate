using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>An expression in a generated RDL that does not compile, and what was done about it.</summary>
    public sealed class RdlExpressionFailure
    {
        /// <summary>Gets or sets the element path, for example <c>Textbox[number1]/…/Color</c>.</summary>
        public string Location { get; set; }

        /// <summary>Gets or sets the expression as generated.</summary>
        public string Expression { get; set; }

        /// <summary>Gets or sets the compiler message.</summary>
        public string Error { get; set; }

        /// <summary>Gets or sets what the validator did: Removed, Emptied or Nothing.</summary>
        public string Repair { get; set; }
    }

    /// <summary>The result of validating a generated RDL.</summary>
    public sealed class RdlValidationReport
    {
        /// <summary>Gets or sets the number of expressions checked.</summary>
        public int ExpressionCount { get; set; }

        /// <summary>Gets the expressions that did not compile.</summary>
        public List<RdlExpressionFailure> Failures { get; } = new List<RdlExpressionFailure>();
    }

    /// <summary>
    /// Compiles every expression of a generated RDL. An expression that does not compile would stop the report from running,
    /// so it is repaired: a style or display property is removed (the property returns to its default), a value becomes
    /// empty, a sort or filter is dropped. Each repair is reported so it can be logged as a limitation.
    /// </summary>
    public static class RdlExpressionValidator
    {
        // Elements whose expression can be removed outright: the property falls back to its RDL default.
        private static readonly HashSet<string> RemovableProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "Color", "BackgroundColor", "FontFamily", "FontSize", "FontWeight", "FontStyle", "TextDecoration", "TextAlign",
            "VerticalAlign", "WritingMode", "Direction", "LineHeight", "Format", "Language", "Calendar", "NumeralLanguage",
            "NumeralVariant", "PaddingLeft", "PaddingRight", "PaddingTop", "PaddingBottom", "Style", "Width", "ShadowColor",
            "ShadowOffset", "Hidden", "ToolTip", "Label", "DocumentMapLabel", "Bookmark", "Hyperlink", "CanGrow", "CanShrink",
            "BackgroundGradientType", "BackgroundGradientEndColor", "TextEffect", "UnicodeBiDi",
        };

        /// <summary>
        /// Validates the serialized RDL and returns the (possibly repaired) bytes.
        /// </summary>
        public static byte[] ValidateAndRepair(byte[] rdl, out RdlValidationReport report)
        {
            report = new RdlValidationReport();
            XDocument document;
            using (var stream = new MemoryStream(rdl))
                document = SafeCrystalXml.Load(stream, LoadOptions.PreserveWhitespace);

            List<XElement> expressionElements = document.Descendants()
                .Where(e => !e.HasElements && IsExpression(e.Value))
                .ToList();
            report.ExpressionCount = expressionElements.Count;
            if (expressionElements.Count == 0)
                return rdl;

            IReadOnlyDictionary<string, string> verdicts = SsrsExpressionCompiler.CheckAll(expressionElements.Select(e => e.Value));
            bool changed = false;
            foreach (XElement element in expressionElements)
            {
                string error = verdicts[element.Value];
                if (error == null)
                    continue;

                var failure = new RdlExpressionFailure
                {
                    Location = PathOf(element),
                    Expression = element.Value,
                    Error = error,
                    Repair = Repair(element),
                };
                report.Failures.Add(failure);
                changed = true;
            }

            if (!changed)
                return rdl;

            var settings = new XmlWriterSettings { Indent = false, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) };
            using (var output = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(output, settings))
                    document.Save(writer);
                return output.ToArray();
            }
        }

        private static bool IsExpression(string text)
        {
            string trimmed = text?.TrimStart();
            return trimmed != null && trimmed.Length > 1 && trimmed[0] == '=';
        }

        private static string Repair(XElement element)
        {
            string name = element.Name.LocalName;
            XElement parent = element.Parent;

            if (name == "Value" && parent?.Name.LocalName == "SortExpression")
            {
                parent.Remove();
                return "Removed the sort";
            }
            if (name == "FilterExpression" && parent?.Name.LocalName == "Filter")
            {
                parent.Remove();
                return "Removed the filter";
            }
            if (RemovableProperties.Contains(name))
            {
                // A Hidden expression whose Visibility then has no other content is removed with its parent.
                element.Remove();
                if (parent != null && parent.Name.LocalName == "Visibility" && !parent.HasElements)
                    parent.Remove();
                return "Removed (default applies)";
            }
            if (name == "Value" && parent?.Name.LocalName == "TextRun")
            {
                element.Value = "=\"\"";
                return "Emptied";
            }
            element.Value = "=Nothing";
            return "Set to Nothing";
        }

        private static string PathOf(XElement element)
        {
            var parts = new List<string>();
            for (XElement current = element; current != null; current = current.Parent)
            {
                string name = current.Name.LocalName;
                XAttribute itemName = current.Attribute("Name");
                parts.Add(itemName != null ? name + "[" + itemName.Value + "]" : name);
                if (current.Name.LocalName == "Report")
                    break;
            }
            parts.Reverse();
            // Keep the path readable: from the nearest named ancestor.
            int lastNamed = parts.FindLastIndex(p => p.EndsWith("]", StringComparison.Ordinal));
            return string.Join("/", lastNamed > 0 ? parts.Skip(lastNamed) : parts);
        }
    }
}
