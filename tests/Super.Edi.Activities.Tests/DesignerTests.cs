using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Edi.Activities.ViewModels;
using Xunit;

namespace Super.Edi.Activities.Tests;

public sealed class DesignerTests
{
    private static readonly string[] Parse = ["FilePath", "Text", "Encoding", "Map", "FailOnIssues", "Json", "Tables", "Issues"];
    private static readonly string[] Build = ["Json", "Tables", "Map", "Header", "ControlNumber", "Timestamp", "OutputPath", "Encoding", "Output"];
    private static readonly string[] Answer = ["ControlNumber", "RejectedReferences", "Version", "Timestamp", "OutputPath", "Encoding", "Acknowledgment", "IsAccepted", "Issues"];

    [Fact]
    public async Task ParseX12() => await Verify<ParseX12ViewModel>(new ParseX12 { Text = "x", Tables = Output<DataSet>() }, "Parse X12", Parse, [], ["FilePath", "Map", "Json"]);

    [Fact]
    public async Task ParseEdifact() => await Verify<ParseEdifactViewModel>(new ParseEdifact { FilePath = "x" }, "Parse EDIFACT", Parse, [], ["FilePath", "Map", "Json"]);

    [Fact]
    public async Task BuildX12() => await Verify<BuildX12ViewModel>(new BuildX12 { Json = "x" }, "Build X12", Build, [], ["Json", "Header", "Output"]);

    [Fact]
    public async Task BuildEdifact() => await Verify<BuildEdifactViewModel>(new BuildEdifact { Header = "x" }, "Build EDIFACT", Build, [], ["Json", "Header", "Output"]);

    [Fact]
    public async Task SplitEdiInterchangeOffersTheLevels()
    {
        var model = await Verify<SplitEdiInterchangeViewModel>(new SplitEdiInterchange { SplitBy = EdiSplitLevel.Group }, "Split EDI Interchange",
            ["FilePath", "Text", "Encoding", "SplitBy", "OutputFolder", "FailOnIssues", "Interchanges", "Files", "Issues"], [], ["FilePath", "SplitBy", "OutputFolder", "Files"]);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.SplitBy.Widget.Type);
        Assert.Equal(["Transaction", "Group", "Interchange"], model.SplitBy.DataSource.Items.Select(item => item.Label));
        model.SplitBy.Value = EdiSplitLevel.Interchange;
        Assert.Contains("SplitBy", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task CreateX12AcknowledgmentOffersBothTypes()
    {
        var model = await Verify<CreateX12AcknowledgmentViewModel>(new CreateX12Acknowledgment { Text = "x" }, "Create X12 Acknowledgment",
            ["FilePath", "Text", "Type", .. Answer], ["ControlNumber"], ["FilePath", "Type", "ControlNumber", "Acknowledgment"]);
        Assert.Equal(["Functional997", "Implementation999"], model.Type.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task CreateContrlAcknowledgment() => await Verify<CreateContrlAcknowledgmentViewModel>(new CreateContrlAcknowledgment { Text = "x" },
        "Create CONTRL Acknowledgment", ["FilePath", "Text", .. Answer], ["ControlNumber"], ["FilePath", "ControlNumber", "Acknowledgment"]);

    private static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Edi.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("EDI", entry.GetProperty("CategoryKey").GetString());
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
            Assert.Equal(control.IsRequired, field.IsDefined(typeof(RequiredArgumentAttribute)));
        }
        return model;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
