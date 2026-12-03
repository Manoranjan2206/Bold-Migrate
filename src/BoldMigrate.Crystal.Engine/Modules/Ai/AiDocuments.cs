using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Ai
{
    /// <summary>
    /// The report documents the AI assistant reads: the Crystal report as the extractor read it, in a compact form, and
    /// the RDL files as the converter wrote them.
    /// </summary>
    internal static class AiDocuments
    {
        /// <summary>Values longer than this (or on several lines, such as formula texts) stay child elements.</summary>
        const int AttributeLength = 120;

        /// <summary>
        /// Writes the extraction XML in a compact form that keeps every value: a Value becomes an attribute of its
        /// element (a long or multi-line one a child element named after its key), an Object or List an element named
        /// after its key. When the result is longer than <paramref name="limit"/> characters, the report objects that
        /// <paramref name="named"/> does not hold are cut to their outline (name, kind, position, size, short values),
        /// and if it is still too long the rest is cut off with a note. Returns the length written.
        /// </summary>
        public static int WriteCrystal(string extraction, string file, int limit, ISet<string> named, out bool trimmed)
        {
            XElement compact = Compact(SafeCrystalXml.LoadFile(extraction).Root);
            string text = compact.ToString();
            trimmed = false;
            if (text.Length > limit)
            {
                trimmed = true;
                foreach (XElement item in compact.Descendants("ReportItem").Where(i => !named.Contains((string)i.Attribute("name") ?? string.Empty)).ToList())
                {
                    item.RemoveNodes();
                    item.SetAttributeValue("outline", "true");
                }
                text = compact.ToString();
                if (text.Length > limit)
                {
                    text = text.Substring(0, limit) + "\n<!-- cut here: the rest of the Crystal report is left out to stay within aiDocumentChars -->";
                }
                else
                {
                    text = "<!-- objects marked outline=\"true\" are cut to their outline to stay within aiDocumentChars; the objects this request names are complete -->\n" + text;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text, new UTF8Encoding(false));
            return text.Length;
        }

        static XElement Compact(XElement element)
        {
            string kind = element.Name.LocalName;
            string key = (string)element.Attribute("key");
            bool keyed = (kind == "Object" || kind == "List") && key != null;
            var result = new XElement(keyed ? Name(key) : element.Name);
            foreach (XAttribute attribute in element.Attributes().Where(a => !(keyed && a.Name == "key")))
            {
                result.SetAttributeValue(attribute.Name, attribute.Value);
            }
            foreach (XElement child in element.Elements())
            {
                string childKey = (string)child.Attribute("key");
                if (child.Name.LocalName == "Value" && childKey != null && !child.HasElements)
                {
                    XName name = Name(childKey);
                    string value = child.Value;
                    if (value.Length > AttributeLength || value.IndexOf('\n') >= 0 || result.Attribute(name) != null)
                    {
                        result.Add(new XElement(name, value));
                    }
                    else
                    {
                        result.SetAttributeValue(name, value);
                    }
                    continue;
                }
                result.Add(Compact(child));
            }
            if (!element.HasElements && element.Value.Length > 0)
            {
                result.Value = element.Value;
            }
            return result;
        }

        /// <summary>A key as an XML name (the extractor's keys are mostly names already).</summary>
        static XName Name(string key)
        {
            string name = Regex.Replace(key, @"[^A-Za-z0-9_.\-]", "_");
            return name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_') ? "_" + name : name;
        }
    }
}
