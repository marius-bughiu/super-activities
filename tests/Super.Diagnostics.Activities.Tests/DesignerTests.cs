using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Diagnostics.Activities.ViewModels;
using Super.Extensions;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public Task GetBindsTheSnapshotAndCountersToTypedOutputs() =>
        Verify<GetFlightRecorderViewModel>(new GetFlightRecorder
        {
            Json = new OutArgument<string>(new Variable<string>("history")),
            Count = new OutArgument<int>(new Variable<int>("retained")),
            Dropped = new OutArgument<long>(new Variable<long>("discarded")),
            Enabled = new OutArgument<bool>(new Variable<bool>("active"))
        }, "Get Flight Recorder", ("Json", "JSON", true), ("Count", "Count", false),
            ("Dropped", "Dropped", false), ("Enabled", "Enabled", true));

    [Fact]
    public Task SummaryBindsTheDocumentTheTableAndTheirState() =>
        Verify<GetRunSummaryViewModel>(new GetRunSummary
        {
            Json = new OutArgument<string>(new Variable<string>("summary")),
            Table = new OutArgument<DataTable>(new Variable<DataTable>("rows")),
            Partial = new OutArgument<bool>(new Variable<bool>("partial")),
            Available = new OutArgument<bool>(new Variable<bool>("available"))
        }, "Get Run Summary", ("Json", "JSON", true), ("Table", "Table", true),
            ("Partial", "Partial", false), ("Available", "Available", false));

    [Fact]
    public Task FlushBindsOnlyTheWriteResult() =>
        Verify<FlushFlightRecorderViewModel>(new FlushFlightRecorder
        {
            Written = new OutArgument<bool>(new Variable<bool>("accepted"))
        }, "Flush Flight Recorder", ("Written", "Written", true));

    [Fact]
    public Task SaveBindsOptionalFailureDetailsAndLocalSnapshotResults() =>
        Verify<SaveFailureSnapshotViewModel>(new SaveFailureSnapshot
        {
            Failure = new InArgument<Exception>(new Variable<Exception>("transactionError")),
            Variables = new InArgument<Dictionary<string, object>>(new Variable<Dictionary<string, object>>("approved")),
            ScreenshotReference = new InArgument<string>(new Variable<string>("screenshotName")),
            FilePath = new OutArgument<string>(new Variable<string>("snapshotPath")),
            Json = new OutArgument<string>(new Variable<string>("snapshotJson")),
            Saved = new OutArgument<bool>(new Variable<bool>("snapshotSaved"))
        }, "Save Failure Snapshot", ("Failure", "Failure", true), ("Variables", "Variables", false),
            ("ScreenshotReference", "Screenshot reference", false), ("FilePath", "File path", true),
            ("Json", "JSON", false), ("Saved", "Saved", true));

    [Fact]
    public void StandaloneActivitiesReturnInactiveResultsWithoutAnInitializer()
    {
        var result = WorkflowInvoker.Invoke(new GetFlightRecorder());
        Assert.Equal(string.Empty, result["Json"]);
        Assert.Equal(0, result["Count"]);
        Assert.Equal(0L, result["Dropped"]);
        Assert.False(Assert.IsType<bool>(result["Enabled"]));
        Assert.False(Assert.IsType<bool>(WorkflowInvoker.Invoke(new FlushFlightRecorder())["Written"]));
        var snapshot = WorkflowInvoker.Invoke(new SaveFailureSnapshot());
        Assert.False(Assert.IsType<bool>(snapshot["Saved"]));
        Assert.Equal(string.Empty, snapshot["FilePath"]);
        Assert.Equal(string.Empty, snapshot["Json"]);
    }

    private static async Task Verify<TModel>(CodeActivity activity, string title,
        params (string Name, string Label, bool Principal)[] fields) where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Diagnostics.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            e => e.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("Diagnostics", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Assert.Equal(fields.Select(f => f.Name).Order(), properties.Select(p => p.Name).Order());

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var values = properties.Select(p => new DisplayPropertyValue
        {
            Name = p.Name, Value = p.GetValue(activity), IsVisible = true
        });
        await model.InitializeAsync([.. values]);
        var controls = await model.GetBrowsablePropertiesAsync();
        var note = Assert.Single(controls, p => p.Name == "Note");
        Assert.True(note.IsVisible);
        Assert.Equal(TextBlockWidgetLevel.Info, Assert.IsType<TextBlockWidget>(note.Widget).Level);
        var setup = Assert.IsType<string>(note.Value);
        if (activity is SaveFailureSnapshot)
        {
            Assert.Contains("SUPER_FAILURE_SNAPSHOT=true", setup);
            Assert.Contains("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY", setup);
        }
        else if (activity is not GetRunSummary) Assert.Contains("SUPER_FLIGHT_RECORDER=true", setup);
        Assert.Contains("Super Initialize", setup);
        Assert.Contains("Additional events", setup);
        if (activity is not GetRunSummary) Assert.Contains("Run lifecycle", setup);
        Assert.Contains("Activity faults", setup);

        foreach (var (name, label, principal) in fields)
        {
            var property = type.GetProperty(name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(name)!.GetValue(model));
            var control = Assert.Single(controls, p => p.Name == name);
            bool input = name is "Failure" or "Variables" or "ScreenshotReference";
            Assert.Equal(input ? typeof(InArgument<>) : typeof(OutArgument<>), property.PropertyType.GetGenericTypeDefinition());
            if (input) Assert.True(control.SupportsExpressions);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Equal(label, control.DisplayName);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.False(control.IsRequired);
            Assert.Equal(principal, control.IsPrincipal);
            Assert.Same(property.GetValue(activity), control.Value);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
