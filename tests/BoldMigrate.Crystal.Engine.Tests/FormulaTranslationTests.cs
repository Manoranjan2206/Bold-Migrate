using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// Crystal formula -> RDL expression through the ported parser and VB emitter
    /// (<see cref="CrystalFormulaParser.Parse"/> then <see cref="VbExpressionEmitter.Emit(FormulaNode, FormulaContext, string, bool, FieldScopeMode)"/>),
    /// with no report context. Each expectation was checked against Crystal's meaning, not only recorded.
    /// </summary>
    public class FormulaTranslationTests
    {
        private static string InRow(string formula) =>
            VbExpressionEmitter.Emit(CrystalFormulaParser.Parse(formula), FormulaContext.Empty, "Orders", hasLinkedTables: false, FieldScopeMode.Row);

        // Inside the data region (detail, group header/footer) of the "Orders" dataset.
        [Theory]
        [InlineData("{Orders.Amount} * 2", "=Fields!Amount.Value * 2")]
        // Crystal '+' on strings concatenates; VB '+' would try to add, so it becomes '&'.
        [InlineData("ToText({Orders.Amount}, 0) + \" units\"", "=FormatNumber(Fields!Amount.Value, 0) & \" units\"")]
        [InlineData("If {Orders.Amount} > 1000 Then \"High\" Else \"Low\"", "=IIf(Fields!Amount.Value > 1000, \"High\", \"Low\")")]
        // An If in the middle of an expression (the old converter's D10 mangled it).
        [InlineData("\"Total: \" + (If {Orders.Amount} > 0 Then \"credit\" Else \"debit\")", "=\"Total: \" & IIf(Fields!Amount.Value > 0, \"credit\", \"debit\")")]
        // A field named like a special field stays a field (the old converter's D9 made it Globals).
        [InlineData("{Orders.PageNumber} + 1", "=Fields!PageNumber.Value + 1")]
        // Punctuation in a parameter name becomes '_' as in the RDL parameter's own name (the old converter's D7).
        [InlineData("{?Start-Date}", "=Parameters!Start_Date.Value")]
        // Crystal rounds half away from zero; VB's Round defaults to banker's rounding.
        [InlineData("Round({Orders.Amount}, 2)", "=Round(Fields!Amount.Value, 2, MidpointRounding.AwayFromZero)")]
        [InlineData("Truncate({Orders.Amount})", "=Fix(Fields!Amount.Value)")]
        [InlineData("UpperCase({Orders.Region})", "=UCase(Fields!Region.Value)")]
        [InlineData("ProperCase({Orders.Region})", "=System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(LCase(Fields!Region.Value))")]
        [InlineData("{Orders.Region} startswith \"N\"", "=Left(Fields!Region.Value, Len(\"N\")) = \"N\"")]
        [InlineData("IsNull({Orders.Region})", "=IsNothing(Fields!Region.Value)")]
        [InlineData("{Orders.ShipVia} in [\"UPS\", \"FedEx\"]", "=(Fields!ShipVia.Value = \"UPS\" Or Fields!ShipVia.Value = \"FedEx\")")]
        [InlineData("{Orders.Amount} in 1 to 10", "=(Fields!Amount.Value >= 1 And Fields!Amount.Value <= 10)")]
        [InlineData("Select {Orders.ShipVia} Case \"UPS\": 1 Case \"FedEx\": 2 Default: 0", "=Switch(Fields!ShipVia.Value = \"UPS\", 1, Fields!ShipVia.Value = \"FedEx\", 2, True, 0)")]
        [InlineData("Remainder(7, 3)", "=7 Mod 3")]
        [InlineData("ToNumber(\"12\")", "=CDbl(\"12\")")]
        [InlineData("Month(CurrentDate)", "=Month(Today())")]
        // A report-level summary (no group named) is over the whole dataset.
        [InlineData("DistinctCount({Orders.Customer})", "=CountDistinct(Fields!Customer.Value, \"Orders\")")]
        [InlineData("RecordNumber", "=RowNumber(Nothing)")]
        [InlineData("\"Page \" & PageNumber & \" of \" & TotalPageCount", "=\"Page \" & Globals!PageNumber & \" of \" & Globals!TotalPages")]
        // "//" inside a string is not a comment (the old converter's D9 stripped URLs).
        [InlineData("\"http://example.com/a\" // trailing comment", "=\"http://example.com/a\"")]
        public void TranslatesInsideTheDataRegion(string formula, string expected)
        {
            Assert.Equal(expected, InRow(formula));
        }

        [Fact]
        public void OutsideAnyDataRegionAFieldIsReadFromItsTablesFirstRecord()
        {
            string expression = VbExpressionEmitter.Emit(CrystalFormulaParser.Parse("{Orders.Amount} * 2"), FormulaContext.Empty, null, false, FieldScopeMode.Unspecified);

            Assert.Equal("=First(Fields!Amount.Value, \"Orders\") * 2", expression);
        }

        [Fact]
        public void AFormulaTheReportDoesNotDefineIsRefusedNotGuessed()
        {
            var error = Assert.Throws<FormulaNotTranslatableException>(() => InRow("{@Total}"));

            Assert.Contains("{@Total}", error.Message, System.StringComparison.Ordinal);
        }
    }
}
