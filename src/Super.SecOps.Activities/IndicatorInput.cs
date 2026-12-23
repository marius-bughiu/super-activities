using System.Collections;
using System.Data;

namespace Super.SecOps.Activities;

/// <summary>Reads the lists that workflows usually have: indicators, texts or a column of a DataTable.</summary>
internal static class IndicatorInput
{
    /// <summary>
    /// Returns every item with its position. An item is an <see cref="Indicator"/> or a text. Empty items are left out.
    /// </summary>
    internal static IEnumerable<(object Item, int Index)> Read(object? input, string name, string? column = null)
    {
        IEnumerable items = input switch
        {
            null => throw new ArgumentException($"{name} is empty. Bind a list of indicators or texts."),
            string or Indicator => new[] { input },
            DataTable table => Column(table, column),
            IEnumerable list => list,
            _ => throw new ArgumentException($"{name} must be a list of indicators or texts, or a DataTable. It is {input.GetType().Name}.")
        };
        int index = -1;
        foreach (object? item in items)
        {
            index++;
            if (item is Indicator)
                yield return (item, index);
            else if (item is not (null or DBNull) && item.ToString() is { } text && !string.IsNullOrWhiteSpace(text))
                yield return (text.Trim(), index);
        }
    }

    private static IEnumerable Column(DataTable table, string? column)
    {
        if (table.Columns.Count == 0)
            throw new ArgumentException("The DataTable has no columns.");
        if (!string.IsNullOrEmpty(column) && !table.Columns.Contains(column))
            throw new ArgumentException($"The DataTable has no column {column}.");
        var source = string.IsNullOrEmpty(column) ? table.Columns[0] : table.Columns[column]!;
        return table.Rows.Cast<DataRow>().Select(row => row.RowState == DataRowState.Deleted ? null : row[source]);
    }
}
