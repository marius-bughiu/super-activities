using System.Collections;
using System.Data;
using System.Globalization;

namespace Super.Activities;

/// <summary>Checks one table and copies each of its rows into one of two new tables. Never changes the input.</summary>
internal sealed class TableCheck(DataTable table, bool includeValues)
{
    internal const string ReasonsColumn = "ValidationErrors";
    private readonly List<DataValidationError> _columnErrors = [];
    // Null for a row without problems.
    private readonly List<DataValidationError>?[] _rowErrors = new List<DataValidationError>?[table.Rows.Count];

    /// <summary>The problems of the columns, then those of each row in the order of the table.</summary>
    internal DataValidationError[] Errors => [.. _columnErrors, .. _rowErrors.SelectMany(row => row ?? [])];

    internal void Run(FieldRules[] fields, ValueReader reader, bool allowExtraColumns)
    {
        // Prefers the exact name and then ignores case, like every lookup by name in a DataTable.
        var columns = Array.ConvertAll(fields, field => table.Columns.IndexOf(field.Field) is >= 0 and var index ? table.Columns[index] : null);
        for (var field = 0; field < fields.Length; field++)
        {
            if (columns[field] == null) _columnErrors.Add(new(fields[field].Field, null, "missing", "The column is missing."));
        }
        if (!allowExtraColumns)
        {
            // The first row of a file without a header becomes the names. Treat an unknown name like a rejected value.
            foreach (var column in table.Columns.Cast<DataColumn>().Except(columns.OfType<DataColumn>()))
                _columnErrors.Add(new(column.ColumnName, null, DataValidationError.ExtraColumn,
                    ValidationReport.Message($"Column {column.Ordinal + 1} is not listed in Rules.", includeValues, column.ColumnName)));
        }

        foreach (var index in Rows())
        {
            for (var field = 0; field < fields.Length; field++)
            {
                if (columns[field] is not { } column) continue;
                var value = table.Rows[index][column];
                foreach (var (rule, message) in fields[field].Check(value, reader)) Add(index, column, rule, message, value);
            }
        }
        foreach (var key in fields.Zip(columns).Where(item => item.First.Key != null)
            // A rule without a name makes a key of its own.
            .GroupBy(item => (item.First.Key!.ToUpperInvariant(), item.First.Key == "" ? item.First.Field : null)))
        {
            // Without one of its columns a longer key would report rows that differ only in that column.
            if (key.All(item => item.Second != null)) CheckKey([.. key.Select(item => item.Second!)]);
        }
    }

    /// <summary>Copies the rows without or with problems. The second table names the problems in an added last column.</summary>
    internal DataTable Copy(bool withErrors)
    {
        // Clone would also copy keys, computed columns and read-only flags, which can reject a row or the added column.
        var copy = new DataTable(table.TableName) { Locale = table.Locale, CaseSensitive = table.CaseSensitive };
        foreach (DataColumn column in table.Columns)
            copy.Columns.Add(new DataColumn(column.ColumnName, column.DataType) { Caption = column.Caption, DateTimeMode = column.DateTimeMode });
        DataColumn? reasons = null;
        if (withErrors)
        {
            var name = ReasonsColumn;
            for (var number = 2; copy.Columns.Contains(name); number++) name = ReasonsColumn + number;
            reasons = copy.Columns.Add(name, typeof(string));
        }
        // A long table with many wrong columns would need hundreds of megabytes for a text of its own in every row.
        var shared = Explain(_columnErrors);
        foreach (var index in Rows())
        {
            // With a missing or extra column this can be the wrong table, so none of its rows is valid.
            var errors = _rowErrors[index];
            if ((errors != null || _columnErrors.Count > 0) != withErrors) continue;
            var row = copy.Rows.Add(table.Rows[index].ItemArray);
            if (reasons != null) row[reasons] = errors == null ? shared : Explain(_columnErrors.Concat(errors));
        }
        return copy;
    }

    private static string Explain(IEnumerable<DataValidationError> errors) => string.Join(" ", errors.Select(error => error.Reason));

    // Reading a deleted row fails. It is no longer part of the data and belongs to neither table.
    private IEnumerable<int> Rows() => Enumerable.Range(0, table.Rows.Count).Where(index => table.Rows[index].RowState != DataRowState.Deleted);

    // Reports every row of a repeated key, because nothing tells which one is right.
    private void CheckKey(DataColumn[] columns)
    {
        var message = columns.Length == 1 ? "The value" : $"The combination of {string.Join(", ", columns.Select(column => ValueText.Describe(column.ColumnName)))}";
        void Report(int index, int other) => Add(index, columns[0], "unique", $"{message} is also in row {other + 1}.",
            Array.ConvertAll(columns, column => table.Rows[index][column]));

        var first = new Hashtable(StructuralComparisons.StructuralEqualityComparer);
        var repeated = new HashSet<int>();
        foreach (var index in Rows())
        {
            var values = Array.ConvertAll(columns, column => table.Rows[index][column]);
            // The required rule reports an incomplete key.
            if (Array.Exists(values, ValueReader.IsBlank)) continue;
            var key = Array.ConvertAll(values, Comparable);
            if (first[key] is not int other) first[key] = index;
            else
            {
                if (repeated.Add(other)) Report(other, index);
                Report(index, other);
            }
        }
    }

    // Excel can store the same number as text in one row and as a number in the next. Numbers of different types
    // are the same key too. This keeps every digit of a Double, because two long numbers must stay different.
    private static object Comparable(object value)
    {
        if (value is not (decimal or double or float)) return ValueReader.Text(value) ?? value;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        // Decimal has no room for some very small and very large numbers.
        return ValueReader.ParseNumber(text, CultureInfo.InvariantCulture) is { Lost: 0, Value: var number }
            ? number.ToString("0.############################", CultureInfo.InvariantCulture) : text;
    }

    private void Add(int index, DataColumn column, string rule, string message, params object?[] values) =>
        (_rowErrors[index] ??= []).Add(new(column.ColumnName, index + 1, rule, ValidationReport.Message(message, includeValues, values)));
}
