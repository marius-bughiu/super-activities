using System.Data;

namespace Super.Data.Activities;

/// <summary>Chooses the stored type of each column of a table. The values decide about precision, never a default that would cut them.</summary>
internal static class ColumnInference
{
    internal static DataField[] Read(DataTable table, IReadOnlyDictionary<string, string>? types, CancellationToken cancellation)
    {
        CheckNames(types, table.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
        return [.. table.Columns.Cast<DataColumn>().Select(column =>
        {
            cancellation.ThrowIfCancellationRequested();
            var type = types is not null && types.TryGetValue(column.ColumnName, out var text) ? ColumnType.Parse(text, column.ColumnName) : Infer(table, column);
            return new DataField(column.ColumnName, type, column.AllowDBNull);
        })];
    }

    /// <summary>Types for a file with a given schema. The schema decides, so a type that depends on the values is not needed.</summary>
    internal static DataField[] ForSchema(DataTable table) =>
        [.. table.Columns.Cast<DataColumn>().Select(column => new DataField(column.ColumnName,
            new(ByClrType(column.DataType) ?? ColumnKind.Json), column.AllowDBNull))];

    private static ColumnKind? ByClrType(Type clr)
    {
        foreach (var kind in Enum.GetValues<ColumnKind>())
            if (kind != ColumnKind.Json && new ColumnType(kind).ClrType == clr) return kind;
        return null;
    }

    internal static void CheckNames(IReadOnlyDictionary<string, string>? types, IEnumerable<string> columns)
    {
        if (types is null) return;
        var known = columns.ToHashSet(StringComparer.Ordinal);
        foreach (var name in types.Keys)
            if (!known.Contains(name)) throw new ArgumentException($"ColumnTypes names the column '{name}', which does not exist. Names are case-sensitive.");
    }

    /// <summary>Rows that were not deleted.</summary>
    internal static IEnumerable<DataRow> Rows(DataTable table) =>
        table.Rows.Cast<DataRow>().Where(row => row.RowState != DataRowState.Deleted);

    private static ColumnType Infer(DataTable table, DataColumn column)
    {
        var clr = column.DataType;
        // Read Range of the Excel activities creates columns of type Object.
        if (clr == typeof(object))
        {
            var found = Values(table, column).Select(value => value.GetType()).Distinct().Take(3).ToArray();
            if (found.Length > 1) throw Fail(column, $"has values of several types, such as {found[0].Name} and {found[1].Name}. Set its type in ColumnTypes");
            clr = found.Length == 0 ? typeof(string) : found[0];
        }
        if (clr == typeof(decimal)) return Decimal(table, column);
        if (clr == typeof(DateTime)) return DateTimes(table, column);
        if (clr == typeof(DateTimeOffset))
        {
            if (Values(table, column).Any(value => ((DateTimeOffset)value).Offset != TimeSpan.Zero))
                throw Fail(column, "has time zone offsets, which the file cannot keep. Set its type in ColumnTypes to timestamp_utc to store UTC times, or to string to keep the offsets as text");
            return Unit(new(ColumnKind.TimestampUtc), Values(table, column).Select(value => ((DateTimeOffset)value).Ticks));
        }
        if (clr == typeof(TimeOnly)) return Unit(new(ColumnKind.Time), Values(table, column).Select(value => ((TimeOnly)value).Ticks));
        if (ByClrType(clr) is { } known) return new(known);
        throw Fail(column, $"has the type {clr.Name}, which has no counterpart in the file. Convert it to JSON text or another type");
    }

    private static ColumnType Decimal(DataTable table, DataColumn column)
    {
        int places = 0, digits = 0;
        foreach (decimal value in Values(table, column))
        {
            var (number, scale) = Cell.Split(value);
            places = Math.Max(places, scale);
            digits = Math.Max(digits, number.IsZero ? 0 : System.Numerics.BigInteger.Abs(number).ToString().Length - scale);
        }
        if (places + digits > ColumnType.MaxPrecision)
            throw Fail(column, $"needs {digits} digits before and {places} after the decimal point. A file keeps {ColumnType.MaxPrecision} in total. Round the values or store text");
        return new(ColumnKind.Decimal, Precision: ColumnType.MaxPrecision, Scale: places);
    }

    private static ColumnType DateTimes(DataTable table, DataColumn column)
    {
        // A column drops the kind of its values, except in a column for UTC or for objects.
        var utc = column.DateTimeMode == DataSetDateTime.Utc && column.DataType == typeof(DateTime) ? [true] : Values(table, column).Select(value => ((DateTime)value).Kind == DateTimeKind.Utc).Distinct().Take(2).ToArray();
        if (utc.Length > 1) throw Fail(column, "mixes UTC and other DateTime values. Convert them to one kind");
        return Unit(new(utc is [true] ? ColumnKind.UtcDateTime : ColumnKind.Timestamp), Values(table, column).Select(value => ((DateTime)value).Ticks));
    }

    // Most readers expect microseconds. DateTime.Now has steps of 100 ns.
    private static ColumnType Unit(ColumnType type, IEnumerable<long> ticks) =>
        ticks.Any(one => one % 10 != 0) ? type with { Unit = TimeUnit.Nanoseconds } : type;

    private static IEnumerable<object> Values(DataTable table, DataColumn column) =>
        Rows(table).Select(row => row[column]).Where(value => value is not DBNull);

    private static ArgumentException Fail(DataColumn column, string problem) => new($"Column '{column.ColumnName}' {problem}.");
}
