using BoldMigrate.Api.Preview;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// Sample data exists so a report whose database is unreachable can still be looked at - which is
/// every Crystal report converted from a legacy .mdb. The old generator filled every column with
/// "Column 1" and index*10, which renders but proves nothing: uniform filler makes any column width,
/// alignment or format string look correct.
/// </summary>
public class SampleDataTests
{
    [Theory]
    [InlineData("FirstName", "James")]
    [InlineData("fname", "James")]
    [InlineData("LastName", "Smith")]
    [InlineData("CustomerName", "James Smith")]
    [InlineData("City", "New York")]
    public void AColumnsNameDecidesWhatGoesInIt(string column, string expected) =>
        Assert.Equal(expected, SampleValueFactory.Value(typeof(string), column, 0));

    [Fact]
    public void AnEmailLooksLikeAnEmailSoAFieldSizedForOneIsActuallyTested()
    {
        var value = (string)SampleValueFactory.Value(typeof(string), "EmailAddress", 0);
        Assert.Contains("@", value);
        Assert.EndsWith("example.com", value);
    }

    [Fact]
    public void AnUnrecognisedColumnStillVariesInWidthRatherThanRepeating()
    {
        var first = SampleValueFactory.Value(typeof(string), "Blargh", 0);
        var second = SampleValueFactory.Value(typeof(string), "Blargh", 1);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void MoneyColumnsGetMoneyShapedNumbersAndCountersGetCounters()
    {
        var price = (decimal)SampleValueFactory.Value(typeof(decimal), "UnitPrice", 0);
        var ratio = (decimal)SampleValueFactory.Value(typeof(decimal), "Ratio", 0);
        Assert.Equal(9.99m, price);
        Assert.NotEqual(price, ratio);

        var age = (int)SampleValueFactory.Value(typeof(int), "Age", 0);
        Assert.InRange(age, 20, 69);
        Assert.Equal(1, (int)SampleValueFactory.Value(typeof(int), "Sequence", 0));
    }

    [Fact]
    public void ABirthDateIsNotJustTodayMinusAFewDays()
    {
        var birth = (DateTime)SampleValueFactory.Value(typeof(DateTime), "DateOfBirth", 0);
        var ordinary = (DateTime)SampleValueFactory.Value(typeof(DateTime), "OrderDate", 0);
        Assert.True(birth.Year < 2000);
        Assert.True(ordinary.Year >= 2023);
    }

    [Fact]
    public void TheSameIndexAlwaysGivesTheSameValue()
    {
        // Determinism is the point: a preview the operator can reproduce, and a visual diff that
        // does not move underneath them between two runs.
        Assert.Equal(
            SampleValueFactory.Value(typeof(string), "CustomerName", 3),
            SampleValueFactory.Value(typeof(string), "CustomerName", 3));
        Assert.Equal(
            SampleValueFactory.Value(typeof(Guid), "Id", 3),
            SampleValueFactory.Value(typeof(Guid), "Id", 3));
    }

    [Fact]
    public void ARowCountIsClampedToWhatAPreviewCanActuallyShow()
    {
        Assert.Equal(1, new SampleDataOptions(RowsPerDataset: 0).Normalized().RowsPerDataset);
        Assert.Equal(200, new SampleDataOptions(RowsPerDataset: 10_000).Normalized().RowsPerDataset);
        Assert.Equal(5, SampleDataOptions.Default.RowsPerDataset);
    }

    [Fact]
    public void APerDatasetRowCountOverridesTheDefault()
    {
        var options = new SampleDataOptions(
            RowsPerDataset: 5,
            DatasetRowCounts: new Dictionary<string, int> { ["Detail"] = 40 });

        Assert.Equal(40, options.RowsFor("Detail"));
        Assert.Equal(5, options.RowsFor("Header"));
    }

    [Fact]
    public void AGroupedFieldRepeatsOverASmallSetSoAGroupedReportActuallyGroups()
    {
        var options = new SampleDataOptions(
            RowsPerDataset: 9,
            GroupFieldSizes: new Dictionary<string, int> { ["Region"] = 3 });

        // Nine rows over three regions, not nine regions of one row each.
        var indices = Enumerable.Range(0, 9).Select(r => options.IndexFor("Region", r)).ToList();
        Assert.Equal(new[] { 0, 1, 2, 0, 1, 2, 0, 1, 2 }, indices);
        // A field with no group size still advances per row.
        Assert.Equal(7, options.IndexFor("OrderId", 7));
    }

    [Fact]
    public void AnExportValueIsInvariantAndParseable()
    {
        Assert.Equal("2023-01-15", SampleValueFactory.ExportValue(typeof(DateTime), "OrderDate", 0));
        Assert.Equal("True", SampleValueFactory.ExportValue(typeof(bool), "IsActive", 0));
        Assert.Equal("9.99", SampleValueFactory.ExportValue(typeof(decimal), "Amount", 0));
    }
}
