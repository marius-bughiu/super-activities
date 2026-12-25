using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Data.Activities.ViewModels;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task ReadParquet() => await Verify<ReadParquetViewModel>(new ReadParquet { FilePath = "x", Table = Output<DataTable>() }, "Read Parquet",
        ["FilePath", "Columns", "TextColumns", "MaxRows", "Table"], required: ["FilePath"], principal: ["FilePath", "Table"]);

    [Fact]
    public async Task WriteParquetOffersTheCompressions()
    {
        var model = await Verify<WriteParquetViewModel>(new WriteParquet { FilePath = "x", Compression = ParquetCompression.Gzip }, "Write Parquet",
            ["FilePath", "Table", "ColumnTypes", "Compression", "RowGroupSize", "RowCount"], required: ["FilePath", "Table"], principal: ["FilePath", "Table"]);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Compression.Widget.Type);
        Assert.Equal(["Snappy", "Zstandard", "Gzip", "None"], model.Compression.DataSource.Items.Select(item => item.Label));
        model.Compression.Value = ParquetCompression.Zstandard;
        Assert.Contains("Compression", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task GetParquetSchema() => await Verify<GetParquetSchemaViewModel>(new GetParquetSchema { FilePath = "x" }, "Get Parquet Schema",
        ["FilePath", "Columns", "RowCount", "RowGroupCount"], required: ["FilePath"], principal: ["FilePath", "Columns"]);

    [Fact]
    public async Task ReadAvro() => await Verify<ReadAvroViewModel>(new ReadAvro { FilePath = "x", Schema = Output<string>() }, "Read Avro",
        ["FilePath", "Columns", "TextColumns", "MaxRows", "Table", "Schema"], required: ["FilePath"], principal: ["FilePath", "Table"]);

    [Fact]
    public async Task WriteAvro() => await Verify<WriteAvroViewModel>(new WriteAvro { FilePath = "x" }, "Write Avro",
        ["FilePath", "Table", "Schema", "SchemaFile", "ColumnTypes", "Compression", "RowCount"], required: ["FilePath", "Table"], principal: ["FilePath", "Table"]);

    [Fact]
    public async Task ForEachDataBatchHasABody()
    {
        var model = await Verify<ForEachDataBatchViewModel>(new ForEachDataBatch { FilePath = "x" }, "For Each Data Batch",
            ["Body", "FilePath", "BatchSize", "Columns", "TextColumns", "RowCount"], required: ["Body", "FilePath"], principal: ["Body", "FilePath"]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Equal("batch", model.Body.Value.Argument.Name);
    }

    [Fact]
    public async Task ConvertCsvToParquet() => await Verify<ConvertCsvToParquetViewModel>(new ConvertCsvToParquet { SourceFile = "x" }, "Convert CSV to Parquet",
        ["SourceFile", "TargetFile", "ColumnTypes", "Delimiter", "HasHeader", "Culture", "Encoding", "Compression", "RowGroupSize", "RowCount"],
        required: ["SourceFile", "TargetFile"], principal: ["SourceFile", "TargetFile", "ColumnTypes"]);

    [Fact]
    public async Task ConvertParquetToCsv() => await Verify<ConvertParquetToCsvViewModel>(new ConvertParquetToCsv { SourceFile = "x" }, "Convert Parquet to CSV",
        ["SourceFile", "TargetFile", "Columns", "Delimiter", "HasHeader", "RowCount"], required: ["SourceFile", "TargetFile"], principal: ["SourceFile", "TargetFile"]);

    [Fact]
    public async Task ReadYaml() => await Verify<ReadYamlViewModel>(new ReadYaml { Text = "x" }, "Read YAML",
        ["FilePath", "Text", "AllDocuments", "Result"], required: [], principal: ["FilePath", "Result"]);

    [Fact]
    public async Task WriteYaml() => await Verify<WriteYamlViewModel>(new WriteYaml { FilePath = "x" }, "Write YAML",
        ["Value", "FilePath", "Text"], required: ["Value"], principal: ["Value", "FilePath"]);

    [Fact]
    public async Task ConvertYamlToJson() => await Verify<ConvertYamlToJsonViewModel>(new ConvertYamlToJson { Text = "x" }, "Convert YAML to JSON",
        ["FilePath", "Text", "AllDocuments", "Indented", "Json"], required: [], principal: ["FilePath", "Json"]);

    private static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Data.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Data Files", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties().Where(property => property.DeclaringType!.Assembly == type.Assembly).ToList();
        Assert.Equal(order.Order(), fields.Select(field => field.Name).Order());
        await model.InitializeAsync([.. fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name,
            Value = field.GetValue(activity),
            IsVisible = true
        })]);
        var controls = (await model.GetBrowsablePropertiesAsync()).Where(control => order.Contains(control.Name)).ToList();
        Assert.Equal(order, controls.OrderBy(control => control.OrderIndex).Select(control => control.Name));
        Assert.Equal(required.Order(), controls.Where(control => control.IsRequired).Select(control => control.Name).Order());
        Assert.Equal(principal.Order(), controls.Where(control => control.IsPrincipal).Select(control => control.Name).Order());
        foreach (var field in fields)
        {
            var control = controls.Single(one => one.Name == field.Name);
            Assert.Equal(field.PropertyType, Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model)).PropertyType);
            Assert.Equal(field.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(field.GetValue(activity), control.Value);
            // The body is required by validation, not by an attribute.
            Assert.Equal(control.IsRequired, field.Name == "Body" || field.IsDefined(typeof(RequiredArgumentAttribute)));
        }
        return model;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
