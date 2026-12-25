# Load a CSV export through Parquet

[LoadOrders.xaml](LoadOrders.xaml) shows the [data file activities](../../docs/data-files.md) in Visual Basic. It needs no
network and no credentials.

| Step | Result |
| --- | --- |
| **Read YAML** | The status, batch size and column types in [settings.yaml](settings.yaml). |
| **Convert CSV to Parquet** | [orders.csv](orders.csv) as a Parquet file. `OrderId` keeps its zeros, because it has no type. |
| **For Each Data Batch** | The sum of the open amounts, two rows at a time. The missing amount of order 0003 stays missing. |

## Run it

1. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.Data.Activities`. Copy the three
   files into it.
2. Call `LoadOrders.xaml` with **Invoke Workflow File**. Pass `orders.csv` as `in_CsvFile`, `settings.yaml` as
   `in_SettingsFile` and `orders.parquet` as `in_ParquetFile`.
3. Bind `out_Total` to a Decimal and `out_Rows` to an Int64 variable. The total is 3250.50 and the file has four rows.

The [test](../../tests/Super.Data.Activities.Tests/SampleTests.cs) runs the workflow with the same files.
