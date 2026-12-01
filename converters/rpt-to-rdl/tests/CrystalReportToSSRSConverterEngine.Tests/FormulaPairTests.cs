using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using Xunit;
using Xunit.Abstractions;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// The 230 Crystal formula / expected RDL expression pairs of the former net8 formula suite
    /// (<c>TestData\formula_pairs.json</c>), translated standalone as that suite did: no report context, no dataset, no
    /// linked tables. Many expectations were written for the converter's earlier emitter (outside a data region a field
    /// is now read with <c>First(…, "Table")</c>, for one), so an exact match is not the bar: the number of exact
    /// matches and the number of translations that compile may only rise. Every pair's result is written to the test
    /// output (<c>dotnet test --logger "console;verbosity=detailed"</c>).
    /// </summary>
    public class FormulaPairTests
    {
        // Measured at T-068 on 71ad37e. Raise a floor when a change improves it; never lower one.
        private const int ExactMatchFloor = 138;
        private const int CompilingFloor = 230;

        private readonly ITestOutputHelper output;

        public FormulaPairTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void ExactMatchesAndCompilingTranslationsStayAtOrAboveTheirFloors()
        {
            List<FormulaPair> pairs = LoadPairs();
            foreach (FormulaPair pair in pairs)
            {
                try
                {
                    pair.Actual = VbExpressionEmitter.Emit(CrystalFormulaParser.Parse(pair.Formula), FormulaContext.Empty, null, false, FieldScopeMode.Unspecified);
                }
                catch (FormulaSyntaxException ex)
                {
                    pair.Refusal = ex.Message;
                }
                catch (FormulaNotTranslatableException ex)
                {
                    pair.Refusal = ex.Message;
                }
            }

            IReadOnlyDictionary<string, string> compileErrors = SsrsExpressionCompiler.CheckAll(pairs.Select(p => p.Actual));
            int exact = 0, compiling = 0;
            foreach (FormulaPair pair in pairs)
            {
                bool matches = string.Equals(pair.Actual, pair.Expected, StringComparison.Ordinal);
                string compileError = pair.Actual == null ? null : compileErrors[pair.Actual];
                exact += matches ? 1 : 0;
                compiling += pair.Actual != null && compileError == null ? 1 : 0;

                string verdict = pair.Actual == null ? "REFUSED" : (matches ? "MATCH" : "DIFF") + (compileError == null ? ", compiles" : ", does not compile");
                output.WriteLine(string.Format(CultureInfo.InvariantCulture, "#{0} [{1}] {2}", pair.Id, verdict, pair.Formula));
                if (pair.Actual == null)
                    output.WriteLine("    refused:  " + pair.Refusal);
                else if (!matches)
                    output.WriteLine("    actual:   " + pair.Actual + Environment.NewLine + "    expected: " + pair.Expected);
                if (compileError != null)
                    output.WriteLine("    compiler: " + compileError);
            }

            string summary = string.Format(CultureInfo.InvariantCulture, "{0} pairs: {1} exact matches (floor {2}), {3} compile (floor {4}), {5} refused",
                pairs.Count, exact, ExactMatchFloor, compiling, CompilingFloor, pairs.Count(p => p.Actual == null));
            output.WriteLine(summary);

            Assert.True(exact >= ExactMatchFloor && compiling >= CompilingFloor, "Formula translation regressed: " + summary);
        }

        private static List<FormulaPair> LoadPairs()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData", "formula_pairs.json");
            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                return document.RootElement.GetProperty("testCases").EnumerateArray()
                    .Select(c => new FormulaPair
                    {
                        Id = c.GetProperty("id").GetInt32(),
                        Formula = c.GetProperty("crystalFormula").GetString(),
                        Expected = c.GetProperty("expectedRdl").GetString(),
                    })
                    .ToList();
            }
        }

        private sealed class FormulaPair
        {
            public int Id { get; set; }

            public string Formula { get; set; }

            public string Expected { get; set; }

            public string Actual { get; set; }

            public string Refusal { get; set; }
        }
    }
}
