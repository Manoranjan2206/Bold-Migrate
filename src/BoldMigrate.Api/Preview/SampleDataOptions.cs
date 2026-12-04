using System.Globalization;

namespace BoldMigrate.Api.Preview;

/// <summary>
/// How much sample data to invent, and with what shape. Sample data exists so a report whose
/// database is unreachable - which is every Crystal report converted from a legacy .mdb, and most
/// of them converted from anything else - can still be looked at. It is a preview device only: the
/// staged report keeps the data source it was converted with, and nothing here is ever written to a
/// staged file or uploaded.
/// </summary>
/// <param name="RowsPerDataset">Rows invented for a dataset with no entry in <paramref name="DatasetRowCounts"/>.</param>
/// <param name="DatasetRowCounts">Per-dataset overrides, by dataset name.</param>
/// <param name="GroupFieldSizes">Fields that should repeat over a small set of values rather than
/// take a new one per row, by field name - what makes a grouped report actually group.</param>
/// <param name="RandomSeed">Shifts every generated value. Same seed, same data: a preview the
/// operator can reproduce, and a diff that does not move under them.</param>
public sealed record SampleDataOptions(
    int RowsPerDataset = 5,
    IReadOnlyDictionary<string, int>? DatasetRowCounts = null,
    IReadOnlyDictionary<string, int>? GroupFieldSizes = null,
    int RandomSeed = 0)
{
    public static readonly SampleDataOptions Default = new();

    /// <summary>Clamped to what a preview can actually render in front of someone.</summary>
    public SampleDataOptions Normalized() => this with
    {
        RowsPerDataset = Math.Clamp(RowsPerDataset, 1, 200),
        RandomSeed = Math.Abs(RandomSeed)
    };

    public int RowsFor(string datasetName)
    {
        if (DatasetRowCounts != null &&
            DatasetRowCounts.TryGetValue(datasetName, out var rows) &&
            rows > 0)
        {
            return Math.Clamp(rows, 1, 200);
        }
        return Math.Clamp(RowsPerDataset, 1, 200);
    }

    /// <summary>
    /// The index a field should be generated at for row <paramref name="row"/>. A grouped field wraps
    /// round its group size so the same few values repeat - without that, every "group" in a grouped
    /// report has exactly one row in it and the layout under test never gets exercised.
    /// </summary>
    public int IndexFor(string fieldName, int row)
    {
        if (GroupFieldSizes != null &&
            GroupFieldSizes.TryGetValue(fieldName, out var size) &&
            size > 0)
        {
            return row % size;
        }
        return row;
    }
}

/// <summary>
/// Deterministic, name-aware sample values. The old generator produced "CustomerName 1" and
/// "index * 10" for everything, which renders but tells the operator nothing about whether the
/// layout works: column widths, alignment and formatting all look fine against uniform filler.
/// These heuristics are carried over from the RDLDataSetEditor tool.
/// </summary>
public static class SampleValueFactory
{
    private static readonly string[] FirstNames =
        { "James", "Emma", "Liam", "Olivia", "Noah", "Ava", "William", "Sophia", "Lucas", "Isabella" };

    private static readonly string[] LastNames =
        { "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis", "Rodriguez", "Martinez" };

    private static readonly string[] Cities =
        { "New York", "Los Angeles", "Chicago", "Houston", "Phoenix", "San Antonio", "Dallas", "Austin", "Seattle", "Denver" };

    private static readonly string[] Countries =
        { "United States", "United Kingdom", "Germany", "France", "India", "Japan", "Canada", "Australia", "Brazil", "Spain" };

    private static readonly string[] Statuses =
        { "Open", "In Progress", "Approved", "Closed", "On Hold" };

    private static readonly DateTime BaseDate = new(2023, 1, 15);

    /// <summary>
    /// One value, typed for the column and shaped by its name. <paramref name="index"/> is zero-based
    /// and already carries any grouping and seed offset.
    /// </summary>
    public static object Value(Type clrType, string columnName, int index)
    {
        var name = (columnName ?? string.Empty).ToLowerInvariant();

        if (clrType == typeof(DateTime))
        {
            return name.Contains("birth") || name.Contains("dob")
                ? new DateTime(1980, 3, 15).AddDays(index * 120)
                : BaseDate.AddDays(index * 7);
        }
        if (clrType == typeof(bool)) return index % 2 == 0;
        if (clrType == typeof(Guid)) return DeterministicGuid(index);
        if (clrType == typeof(TimeSpan)) return TimeSpan.FromMinutes(30 * (index + 1));

        if (clrType == typeof(short)) return (short)WholeNumber(name, index);
        if (clrType == typeof(byte)) return (byte)Math.Clamp(WholeNumber(name, index), 0, 255);
        if (clrType == typeof(int)) return WholeNumber(name, index);
        if (clrType == typeof(long)) return (long)WholeNumber(name, index);

        if (clrType == typeof(decimal)) return (decimal)Money(name, index);
        if (clrType == typeof(double)) return Math.Round(Money(name, index), 2);
        if (clrType == typeof(float)) return (float)Math.Round(Money(name, index), 2);

        return Text(name, index);
    }

    /// <summary>The same value rendered for a JSON or CSV export, in an invariant, parseable form.</summary>
    public static string ExportValue(Type clrType, string columnName, int index)
    {
        var value = Value(clrType, columnName, index);
        return value switch
        {
            DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            bool b => b ? "True" : "False",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    private static int WholeNumber(string name, int index)
    {
        if (name.Contains("age")) return 20 + index % 50;
        if (name.Contains("quantity") || name.Contains("qty")) return 1 + index % 100;
        if (name.Contains("year")) return 2020 + index % 6;
        if (name.Contains("id") || name.Contains("number") || name.Contains("no")) return 1000 + index;
        return index + 1;
    }

    private static double Money(string name, int index)
    {
        if (name.Contains("price") || name.Contains("amount") || name.Contains("cost") ||
            name.Contains("total") || name.Contains("salary") || name.Contains("revenue"))
        {
            return 9.99 + index * 15.50;
        }
        if (name.Contains("percent") || name.Contains("rate") || name.Contains("discount"))
        {
            return Math.Round((index % 20) * 5.0, 2);
        }
        return Math.Round(1.1 + index, 2);
    }

    private static string Text(string name, int index)
    {
        var first = FirstNames[index % FirstNames.Length];
        var last = LastNames[index % LastNames.Length];

        if (name.Contains("firstname") || name == "fname" || name == "forename") return first;
        if (name.Contains("lastname") || name == "lname" || name == "surname") return last;
        if (name == "name" || name.Contains("fullname") || name.Contains("customername") ||
            name.Contains("employeename") || name.Contains("contactname"))
        {
            return $"{first} {last}";
        }
        if (name.Contains("email")) return $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}@example.com";
        if (name.Contains("phone") || name.Contains("mobile")) return $"+1 555 {1000 + index:0000}";
        if (name.Contains("city") || name.Contains("town")) return Cities[index % Cities.Length];
        if (name.Contains("country")) return Countries[index % Countries.Length];
        if (name.Contains("status") || name.Contains("state")) return Statuses[index % Statuses.Length];
        if (name.Contains("address")) return $"{10 + index} {LastNames[index % LastNames.Length]} Street";
        if (name.Contains("company") || name.Contains("organisation") || name.Contains("organization"))
        {
            return $"{LastNames[index % LastNames.Length]} & Co.";
        }
        if (name.Contains("currency")) return index % 2 == 0 ? "USD" : "EUR";

        // Nothing recognised: two letters and a counter, which at least varies in width.
        var letter = (char)('A' + index % 26);
        return $"{letter}{letter}{index / 26}";
    }

    private static Guid DeterministicGuid(int index)
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(index + 1).CopyTo(bytes, 0);
        return new Guid(bytes);
    }
}
