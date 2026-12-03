using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Expressions
{
    /// <summary>
    /// Moves an RDL expression into a function of the report code. Everything the report engine must evaluate itself
    /// (Fields!, Parameters!, Globals!, ReportItems!... references, aggregates and scope functions, other Code calls)
    /// is passed in as an argument; the rest becomes plain VB, which the code compiler reads where Bold Reports'
    /// expression parser does not.
    /// </summary>
    internal static class ExpressionCode
    {
        static readonly Regex Collection = new Regex(@"\G(Fields|Parameters|ReportItems|Variables|Globals|User|DataSets|DataSources)!\w+(\.\w+)*", RegexOptions.Compiled);

        static readonly HashSet<string> EngineFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Sum", "Avg", "Count", "CountDistinct", "CountRows", "First", "Last", "Max", "Min", "StDev", "StDevP", "Var", "VarP",
            "RunningValue", "RowNumber", "Previous", "Aggregate", "Lookup", "LookupSet", "MultiLookup", "InScope", "Level", "Union",
        };

        public static bool TryConvert(string expression, string functionName, out string call, out string function)
        {
            call = function = null;
            if (expression == null || !expression.StartsWith("=", StringComparison.Ordinal))
            {
                return false;
            }
            string body = expression.Substring(1);
            var atoms = new List<string>();
            var text = new StringBuilder();
            int i = 0;
            while (i < body.Length)
            {
                char c = body[i];
                if (c == '"')
                {
                    int end = i + 1;
                    while (end < body.Length)
                    {
                        if (body[end] == '"')
                        {
                            if (end + 1 < body.Length && body[end + 1] == '"')
                            {
                                end += 2;
                                continue;
                            }
                            break;
                        }
                        end++;
                    }
                    text.Append(body, i, Math.Min(end + 1, body.Length) - i);
                    i = end + 1;
                    continue;
                }
                bool wordStart = (char.IsLetter(c) || c == '_') && (i == 0 || !(char.IsLetterOrDigit(body[i - 1]) || body[i - 1] == '_' || body[i - 1] == '.' || body[i - 1] == '!'));
                if (wordStart)
                {
                    Match collection = Collection.Match(body, i);
                    if (collection.Success)
                    {
                        text.Append(Argument(atoms, collection.Value));
                        i += collection.Length;
                        continue;
                    }
                    int wordEnd = i;
                    while (wordEnd < body.Length && (char.IsLetterOrDigit(body[wordEnd]) || body[wordEnd] == '_' || body[wordEnd] == '.'))
                    {
                        wordEnd++;
                    }
                    string word = body.Substring(i, wordEnd - i);
                    int open = wordEnd;
                    while (open < body.Length && body[open] == ' ')
                    {
                        open++;
                    }
                    if (open < body.Length && body[open] == '(' && (EngineFunctions.Contains(word) || word.StartsWith("Code.", StringComparison.OrdinalIgnoreCase)))
                    {
                        int close = Closing(body, open);
                        if (close < 0)
                        {
                            return false;
                        }
                        text.Append(Argument(atoms, body.Substring(i, close + 1 - i)));
                        i = close + 1;
                        continue;
                    }
                    text.Append(word);
                    i = wordEnd;
                    continue;
                }
                text.Append(c);
                i++;
            }
            string parameters = string.Join(", ", atoms.Select((a, k) => "ByVal p" + k + " As Object"));
            function = "Public Function " + functionName + "(" + parameters + ") As Object\r\n        Return " + text + "\r\n    End Function";
            call = "=Code." + functionName + "(" + string.Join(", ", atoms) + ")";
            return true;
        }

        static string Argument(List<string> atoms, string atom)
        {
            int index = atoms.IndexOf(atom);
            if (index < 0)
            {
                atoms.Add(atom);
                index = atoms.Count - 1;
            }
            return "p" + index;
        }

        /// <summary>The index of the parenthesis closing the one at <paramref name="open"/>, strings skipped; -1 when unbalanced.</summary>
        static int Closing(string text, int open)
        {
            int depth = 0;
            bool inString = false;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"')
                {
                    inString = !inString;
                }
                else if (!inString && c == '(')
                {
                    depth++;
                }
                else if (!inString && c == ')' && --depth == 0)
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
