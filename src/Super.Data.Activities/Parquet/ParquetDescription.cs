using System.Data;

namespace Super.Data.Activities;

/// <summary>Lists the columns of a Parquet file as a table.</summary>
internal static class ParquetDescription
{
    internal static DataTable Create(ParquetSource source)
    {
        var table = new DataTable("Columns");
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Type", typeof(string));
        table.Columns.Add("Nullable", typeof(bool));
        table.Columns.Add("NetType", typeof(string));
        table.Columns.Add("ParquetType", typeof(string));
        foreach (var (field, node) in source.Fields.Zip(source.Metadata.Root.Nodes))
            table.Rows.Add(field.Name, field.Type.ToString(), field.Nullable, field.Type.ClrType.Name, ParquetTypes.Describe(node));
        table.AcceptChanges();
        return table;
    }
}
