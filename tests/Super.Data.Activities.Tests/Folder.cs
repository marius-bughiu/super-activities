using System.Data;
using System.Globalization;

namespace Super.Data.Activities.Tests;

/// <summary>Temporary folder of one test.</summary>
public abstract class Folder : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("super-data-").FullName;

    internal string At(string name) => Path.Combine(_path, name);

    internal string[] Names => [.. Directory.GetFileSystemEntries(_path).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        Directory.Delete(_path, recursive: true);
    }
}

internal static class Make
{
    /// <summary>Table with one column.</summary>
    internal static DataTable Column<T>(string name, params object?[] values)
    {
        var table = new DataTable { Columns = { { name, typeof(T) } } };
        foreach (var value in values) table.Rows.Add(value ?? DBNull.Value);
        return table;
    }

    internal static Dictionary<string, string> Types(string column, string type) => new() { [column] = type };

    /// <summary>
    /// Random decimals with up to 38 digits. A third ends in zeros, which .NET can drop, and a third has a last digit behind such zeros.
    /// </summary>
    internal static string[] Decimals(Random random, int scale, int count = 300) => [.. Enumerable.Range(0, count).Select(i =>
    {
        string digits = string.Concat(Enumerable.Range(0, random.Next(1, 39)).Select(_ => random.Next(10)));
        if (i % 3 > 0) digits = digits[..random.Next(1, digits.Length + 1)].PadRight(digits.Length, '0');
        if (i % 3 == 2) digits = digits[..^1] + random.Next(1, 10);
        // The files have no form of their own for a negative zero.
        bool negative = random.Next(2) == 0 && digits.Trim('0').Length > 0;
        digits = digits.TrimStart('0').PadLeft(scale + 1, '0');
        return (negative ? "-" : "") + (scale == 0 ? digits : digits.Insert(digits.Length - scale, "."));
    })];

    /// <summary>The same number in .NET, or null if .NET would round it or cannot hold it.</summary>
    internal static decimal? Exact(string digits)
    {
        static string Trim(string text) => text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;
        return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) &&
            Trim(value.ToString(CultureInfo.InvariantCulture)) == Trim(digits) ? value : null;
    }

    /// <summary>Random times of all years that .NET knows, with the first and the last one.</summary>
    internal static DateTime[] Times(Random random, long step, int count = 300) => [new(0), new(step), new(DateTime.MaxValue.Ticks / step * step),
        .. Enumerable.Range(0, count).Select(_ => new DateTime(random.NextInt64(DateTime.MaxValue.Ticks) / step * step))];

    /// <summary>One column for each supported .NET type, with a row of common values, a row of limits and a row of nulls.</summary>
    internal static DataTable EveryType(bool wholeMicroseconds = false)
    {
        var table = new DataTable();
        long step = wholeMicroseconds ? 10 : 1;
        void Add<T>(string name) => table.Columns.Add(name, typeof(T));
        Add<bool>("Flag"); Add<sbyte>("Small"); Add<short>("Short"); Add<int>("Number"); Add<long>("Long");
        Add<byte>("Byte"); Add<ushort>("UShort"); Add<uint>("UInt"); Add<ulong>("ULong"); Add<float>("Float"); Add<double>("Double");
        Add<decimal>("Amount"); Add<string>("Text"); Add<char>("Letter"); Add<byte[]>("Data"); Add<Guid>("Id");
        Add<DateTime>("Local"); Add<DateTime>("Utc"); Add<DateTimeOffset>("Moment"); Add<DateOnly>("Day"); Add<TimeOnly>("Clock"); Add<TimeSpan>("Span");
        // Another DateTime column drops the kind of its values.
        table.Columns["Utc"]!.DateTimeMode = DataSetDateTime.Utc;
        table.Rows.Add(true, (sbyte)-5, (short)300, 70000, 5_000_000_000L, (byte)200, (ushort)40000, 3_000_000_000u, 10_000_000_000_000_000_000ul, 0.1f, 0.1,
            1234.56m, "Grüße, 日本 😀", 'ß', new byte[] { 0, 255, 128 }, new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new DateTime(2024, 3, 31, 2, 30, 0).AddTicks(1234560 + step), new DateTime(2024, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9999990),
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(step), new DateOnly(2024, 2, 29), new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(step)), new TimeSpan(-3, 4, 5, 6, 7));
        table.Rows.Add(false, sbyte.MinValue, short.MinValue, int.MinValue, long.MinValue, byte.MaxValue, ushort.MaxValue, uint.MaxValue, ulong.MaxValue, float.MaxValue, double.Epsilon,
            -99999999999999999999.999999m, "", '\0', Array.Empty<byte>(), Guid.Empty,
            new DateTime(1900, 1, 1), new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTimeOffset(1969, 12, 31, 23, 59, 59, TimeSpan.Zero), DateOnly.MinValue, TimeOnly.MinValue, TimeSpan.MinValue);
        table.Rows.Add(Enumerable.Repeat<object>(DBNull.Value, table.Columns.Count).ToArray());
        return table;
    }
}

internal static class Same
{
    /// <summary>Compares names, types and values. Text for a value includes its exact digits and its kind.</summary>
    internal static void Tables(DataTable expected, DataTable actual)
    {
        Xunit.Assert.Equal(expected.Columns.Cast<DataColumn>().Select(column => (column.ColumnName, column.DataType, column.AllowDBNull, column.DateTimeMode)),
            actual.Columns.Cast<DataColumn>().Select(column => (column.ColumnName, column.DataType, column.AllowDBNull, column.DateTimeMode)));
        Xunit.Assert.Equal(expected.Rows.Count, actual.Rows.Count);
        for (int row = 0; row < expected.Rows.Count; row++)
            for (int column = 0; column < expected.Columns.Count; column++)
                Xunit.Assert.True(Equal(expected.Rows[row][column], actual.Rows[row][column]),
                    $"Row {row}, column {expected.Columns[column].ColumnName}: {expected.Rows[row][column]} and {actual.Rows[row][column]}");
    }

    private static bool Equal(object left, object right) => (left, right) switch
    {
        (byte[] one, byte[] other) => one.AsSpan().SequenceEqual(other),
        (DateTime one, DateTime other) => one.Ticks == other.Ticks && one.Kind == other.Kind,
        _ => left.Equals(right)
    };
}
