using System;
using System.CodeDom.Compiler;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.VisualBasic;

namespace BoldReports.Convertor.CrystalReportToSSRS.Formula
{
    /// <summary>
    /// Checks SSRS expressions by compiling them as VB.NET inside a stub of the SSRS expression scope (Fields, Parameters,
    /// Globals, ReportItems, User, Variables, DataSets, Code and the aggregate and scope functions), with the namespaces
    /// SSRS imports for expressions: Microsoft.VisualBasic, System.Math and System.Convert. Uses the .NET Framework's own
    /// VB compiler; no extra dependency.
    /// </summary>
    /// <remarks>
    /// Expressions are compiled in batches, one function each, with <c>#ExternalSource</c> so every compiler error maps to
    /// its expression. The VB compiler stops after 100 errors, so a batch that may have hit that limit is split in half
    /// and recompiled; a failure can therefore never hide another. Results are cached for the process.
    /// </remarks>
    public static class SsrsExpressionCompiler
    {
        private const int MaximumReliableErrors = 90;
        private const int BatchSize = 400;

        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, string> CodeCache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        private const string Stub = @"Option Strict Off
Option Explicit On
Imports System
Imports Microsoft.VisualBasic
Imports System.Math
Imports System.Convert
Public Class SsrsItem
    Public Value As Object
    Public Label As Object
    Public IsMultiValue As Boolean
    Public Count As Integer
End Class
Public Class SsrsBag
    Default Public ReadOnly Property Item(ByVal name As String) As SsrsItem
        Get
            Return New SsrsItem()
        End Get
    End Property
End Class
Public Class SsrsGlobals
    Default Public ReadOnly Property Item(ByVal name As String) As Object
        Get
            Return Nothing
        End Get
    End Property
End Class
Public Class SsrsScope
    Public Fields As New SsrsBag()
    Public Parameters As New SsrsBag()
    Public ReportItems As New SsrsBag()
    Public Variables As New SsrsBag()
    Public DataSets As New SsrsBag()
    Public DataSources As New SsrsBag()
    Public Globals As New SsrsGlobals()
    Public User As New SsrsGlobals()
    Public Code As Object
    Public Function First(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function Last(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function Sum(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function Avg(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function Min(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function Max(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function Count(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function CountDistinct(ByVal v As Object, Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return v
    End Function
    Public Function CountRows(Optional ByVal scope As String = Nothing, Optional ByVal recursive As Object = Nothing) As Object
        Return 0
    End Function
    Public Function StDev(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function StDevP(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function Var(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function VarP(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function Aggregate(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function RunningValue(ByVal v As Object, ByVal func As Object, ByVal scope As Object) As Object
        Return v
    End Function
    Public Function RowNumber(ByVal scope As Object) As Object
        Return 0
    End Function
    Public Function Previous(ByVal v As Object, Optional ByVal scope As String = Nothing) As Object
        Return v
    End Function
    Public Function Lookup(ByVal a As Object, ByVal b As Object, ByVal c As Object, ByVal d As String) As Object
        Return Nothing
    End Function
    Public Function LookupSet(ByVal a As Object, ByVal b As Object, ByVal c As Object, ByVal d As String) As Object
        Return Nothing
    End Function
    Public Function MultiLookup(ByVal a As Object, ByVal b As Object, ByVal c As Object, ByVal d As String) As Object
        Return Nothing
    End Function
    Public Function InScope(ByVal scope As String) As Boolean
        Return True
    End Function
    Public Function Level(Optional ByVal scope As String = Nothing) As Integer
        Return 0
    End Function
";

        /// <summary>
        /// Compiles one expression (with or without its leading '='). Returns null when it compiles, otherwise the first
        /// compiler error.
        /// </summary>
        public static string Check(string expression) => CheckAll(new[] { expression })[expression];

        /// <summary>
        /// Compiles a report's custom code (the content of the RDL <c>&lt;Code&gt;</c> element) as the members of a class,
        /// with only the System and Microsoft.VisualBasic namespaces imported. Returns null when it compiles, otherwise the
        /// first compiler error and the line it is on.
        /// </summary>
        public static string CheckCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return null;
            return CodeCache.GetOrAdd(code, c =>
            {
                const int HeaderLines = 5;
                string source = "Option Strict Off\nOption Explicit On\nImports System\nImports Microsoft.VisualBasic\nPublic Class ReportCode\n" +
                                c.Replace("\r\n", "\n") + "\nEnd Class\n";
                CompilerError error = Compile(source).Errors.Cast<CompilerError>().FirstOrDefault(e => !e.IsWarning);
                if (error == null)
                    return null;
                string[] lines = c.Replace("\r\n", "\n").Split('\n');
                int index = error.Line - HeaderLines - 1;
                string line = index >= 0 && index < lines.Length ? lines[index].Trim() : string.Empty;
                return error.ErrorText + (line.Length > 0 ? " (at: " + line + ")" : string.Empty);
            });
        }

        /// <summary>
        /// Compiles every expression. The result maps each distinct input to null when it compiles, otherwise to the first
        /// compiler error.
        /// </summary>
        public static IReadOnlyDictionary<string, string> CheckAll(IEnumerable<string> expressions)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var pending = new List<string>();
            foreach (string expression in expressions.Where(e => e != null).Distinct(StringComparer.Ordinal))
            {
                if (Cache.TryGetValue(expression, out string cached))
                    result[expression] = cached;
                else
                    pending.Add(expression);
            }

            for (int start = 0; start < pending.Count; start += BatchSize)
                CompileBatch(pending.Skip(start).Take(BatchSize).ToList(), result);

            return result;
        }

        private static void CompileBatch(List<string> batch, IDictionary<string, string> result)
        {
            if (batch.Count == 0)
                return;

            var source = new StringBuilder(Stub);
            for (int i = 0; i < batch.Count; i++)
            {
                source.Append("    Public Function E").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine("() As Object");
                source.Append("#ExternalSource(\"E").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine("\", 1)");
                source.Append("        Return ").AppendLine(PrepareBody(batch[i]));
                source.AppendLine("#End ExternalSource");
                source.AppendLine("    End Function");
            }
            source.AppendLine("End Class");

            CompilerResults compiled = Compile(source.ToString());

            var errors = new Dictionary<int, string>();
            bool unattributed = false;
            int errorCount = 0;
            foreach (CompilerError error in compiled.Errors)
            {
                if (error.IsWarning)
                    continue;
                errorCount++;
                if (error.FileName != null && error.FileName.Length > 1 && error.FileName[0] == 'E' &&
                    int.TryParse(error.FileName.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
                    index >= 0 && index < batch.Count)
                {
                    if (!errors.ContainsKey(index))
                        errors[index] = error.ErrorText;
                }
                else
                {
                    unattributed = true;
                }
            }

            // Past the compiler's error limit, or an error outside any expression: split and retry so every expression
            // gets its own verdict.
            if ((errorCount >= MaximumReliableErrors || unattributed) && batch.Count > 1)
            {
                int half = batch.Count / 2;
                CompileBatch(batch.Take(half).ToList(), result);
                CompileBatch(batch.Skip(half).ToList(), result);
                return;
            }

            for (int i = 0; i < batch.Count; i++)
            {
                string verdict = errors.TryGetValue(i, out string message) ? message : (unattributed ? "The expression could not be compiled" : null);
                result[batch[i]] = verdict;
                Cache[batch[i]] = verdict;
            }
        }

        private static CompilerResults Compile(string source)
        {
            using (var provider = new VBCodeProvider())
            {
                var options = new CompilerParameters
                {
                    GenerateInMemory = false,
                    GenerateExecutable = false,
                    TreatWarningsAsErrors = false,
                };
                options.ReferencedAssemblies.Add("System.dll");
                options.ReferencedAssemblies.Add("Microsoft.VisualBasic.dll");
                return provider.CompileAssemblyFromSource(options, source);
            }
        }

        /// <summary>
        /// The VB function body for an expression: the leading '=' removed, line breaks joined (VB expressions in RDL may
        /// span lines), and RunningValue's aggregate-name argument made a value the stub can accept.
        /// </summary>
        private static string PrepareBody(string expression)
        {
            string body = expression.TrimStart();
            if (body.StartsWith("=", StringComparison.Ordinal))
                body = body.Substring(1);
            body = body.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            return QuoteRunningValueFunction(body);
        }

        /// <summary>
        /// <c>RunningValue(value, Sum, scope)</c> names an aggregate as its second argument; the stub receives it as text.
        /// </summary>
        internal static string QuoteRunningValueFunction(string body)
        {
            const string marker = "RunningValue(";
            var output = new StringBuilder();
            int position = 0;
            while (true)
            {
                int start = body.IndexOf(marker, position, StringComparison.OrdinalIgnoreCase);
                if (start < 0)
                {
                    output.Append(body, position, body.Length - position);
                    return output.ToString();
                }

                int i = start + marker.Length;
                int depth = 0;
                bool inString = false;
                for (; i < body.Length; i++)
                {
                    char c = body[i];
                    if (c == '"')
                        inString = !inString;
                    else if (!inString && c == '(')
                        depth++;
                    else if (!inString && c == ')')
                        depth--;
                    else if (!inString && depth == 0 && c == ',')
                        break;
                }

                output.Append(body, position, Math.Min(i + 1, body.Length) - position);
                position = Math.Min(i + 1, body.Length);
                int nameStart = position;
                while (nameStart < body.Length && char.IsWhiteSpace(body[nameStart]))
                    nameStart++;
                int nameEnd = nameStart;
                while (nameEnd < body.Length && char.IsLetter(body[nameEnd]))
                    nameEnd++;
                if (nameEnd > nameStart && (nameEnd >= body.Length || body[nameEnd] != '('))
                {
                    output.Append(body, position, nameStart - position);
                    output.Append('"').Append(body, nameStart, nameEnd - nameStart).Append('"');
                    position = nameEnd;
                }
            }
        }
    }
}
