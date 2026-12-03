using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Validation
{
    /// <summary>The checks a generated RDL goes through before it is written.</summary>
    public sealed class RdlCheckResult
    {
        public int Expressions { get; set; }
        public List<RdlExpressionFailure> ExpressionFailures { get; } = new List<RdlExpressionFailure>();
        public string CodeError { get; set; }
        public List<string> DuplicateNames { get; } = new List<string>();
        public List<string> BoldUnknown { get; } = new List<string>();
        public string BoldError { get; set; }
        public bool BoldChecked { get; set; }
    }

    internal static class RdlChecks
    {
        static readonly object Gate = new object();
        static XmlSerializer _boldSerializer;
        static string _boldLoadError;

        /// <summary>
        /// Compiles every expression (repairing any that would stop the report), compiles the report code, checks names
        /// are unique, and reads the RDL back through Bold Reports' RDL object model when its assembly is available.
        /// Returns the (possibly repaired) document.
        /// </summary>
        public static XDocument Check(XDocument rdl, string boldAssembly, out RdlCheckResult result)
        {
            result = new RdlCheckResult();
            byte[] bytes = Bytes(rdl);
            byte[] repaired = RdlExpressionValidator.ValidateAndRepair(bytes, out RdlValidationReport report);
            result.Expressions = report.ExpressionCount;
            result.ExpressionFailures.AddRange(report.Failures);
            // Text made only of spaces (the gap between two fields) is content; loading without PreserveWhitespace drops it.
            XDocument document = SafeCrystalXml.LoadBytes(repaired, LoadOptions.PreserveWhitespace);

            string code = document.Root?.Element(R.Ns + "Code")?.Value;
            result.CodeError = SsrsExpressionCompiler.CheckCode(code);

            var names = document.Descendants().Where(e => e.Attribute("Name") != null && IsScopedName(e.Name.LocalName))
                .GroupBy(e => (string)e.Attribute("Name"), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key);
            result.DuplicateNames.AddRange(names);

            CheckBold(repaired, boldAssembly, result);
            return document;
        }

        // Report items, groups, datasets and data sources share one name space in RDL.
        static bool IsScopedName(string element) =>
            element == "Textbox" || element == "Rectangle" || element == "Line" || element == "Image" || element == "Subreport" ||
            element == "Tablix" || element == "Chart" || element == "Group" || element == "DataSet";

        public static byte[] Bytes(XDocument document)
        {
            var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false) };
            using (var stream = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(stream, settings))
                {
                    document.Save(writer);
                }
                return stream.ToArray();
            }
        }

        static void CheckBold(byte[] rdl, string assemblyPath, RdlCheckResult result)
        {
            if (string.IsNullOrEmpty(assemblyPath))
            {
                result.BoldError = "Bold Reports RDL assembly not found (" + assemblyPath + "); load check skipped";
                return;
            }
            XmlSerializer serializer = BoldSerializer(assemblyPath);
            if (serializer == null)
            {
                result.BoldError = _boldLoadError;
                return;
            }
            result.BoldChecked = true;
            var unknown = new List<string>();
            XmlElementEventHandler onElement = (s, e) => unknown.Add("element " + e.Element.Name + " (line " + e.LineNumber + ")");
            XmlAttributeEventHandler onAttribute = (s, e) =>
            {
                if (e.Attr.NamespaceURI != "http://www.w3.org/2000/xmlns/" && e.Attr.NamespaceURI != "http://www.w3.org/2001/XMLSchema-instance")
                {
                    unknown.Add("attribute " + e.Attr.Name + " (line " + e.LineNumber + ")");
                }
            };
            lock (Gate)
            {
                serializer.UnknownElement += onElement;
                serializer.UnknownAttribute += onAttribute;
                try
                {
                    using (var reader = XmlReader.Create(new MemoryStream(rdl), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    {
                        serializer.Deserialize(reader);
                    }
                }
                catch (Exception ex)
                {
                    result.BoldError = (ex.InnerException ?? ex).Message;
                }
                finally
                {
                    serializer.UnknownElement -= onElement;
                    serializer.UnknownAttribute -= onAttribute;
                }
            }
            // rd: designer elements are optional metadata Bold does not model.
            result.BoldUnknown.AddRange(unknown.Where(u => !u.Contains("rd:")).Distinct());
        }

        static XmlSerializer BoldSerializer(string assemblyPath)
        {
            lock (Gate)
            {
                if (_boldSerializer != null || _boldLoadError != null)
                {
                    return _boldSerializer;
                }
                try
                {
                    if (string.IsNullOrEmpty(assemblyPath) || !File.Exists(assemblyPath))
                    {
                        _boldLoadError = "Bold Reports RDL assembly not found (" + assemblyPath + "); load check skipped";
                        return null;
                    }
                    string directory = Path.GetDirectoryName(assemblyPath);
                    AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                    {
                        string candidate = Path.Combine(directory, new AssemblyName(e.Name).Name + ".dll");
                        return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
                    };
                    Assembly assembly = Assembly.LoadFrom(assemblyPath);
                    Type type = assembly.GetType("BoldReports.RDL.DOM.ReportDefinition", throwOnError: true);
                    _boldSerializer = new XmlSerializer(type, R.Ns.NamespaceName);
                    return _boldSerializer;
                }
                catch (Exception ex)
                {
                    _boldLoadError = "Bold Reports RDL model could not be loaded: " + (ex.InnerException ?? ex).Message;
                    return null;
                }
            }
        }
    }
}
