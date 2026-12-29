# Filter a large JSON Lines export

[FilterExport.xaml](FilterExport.xaml) copies the open orders of an export to a second file. It reads
2,000 records at a time, so the size of the file does not matter. Both files stay on the local machine.

1. [Set up the local build](../README.md) of `M.Super.Json.Activities`. Copy `FilterExport.xaml`
   into the project and call it with **Invoke Workflow File**.
2. Import the arguments. Pass two different full paths as `in_InputFile` and `in_OutputFile`. Bind
   `out_Read` and `out_Written` to `Int64` variables.
3. Save these lines as the input file.

```json
{"id":"A17","status":"Open","total":29.9}
{"id":"A18","status":"Closed","total":12}
{"id":"A19","status":"Open","total":4.5}
```

The output file contains `A17` and `A19`. `out_Read` is 3 and `out_Written` is 2.

The first **Write JSON Lines** replaces the output of an earlier run with an empty file. The one inside
the scope appends each batch. **Query JSON** selects the records of a whole batch with one expression.
That needs far fewer activities than a **For Each** over single records.

If a line is not valid JSON, the scope raises an error with the line number. The output then
contains the complete batches before that line. Run the workflow again from the start after you
correct the file.
