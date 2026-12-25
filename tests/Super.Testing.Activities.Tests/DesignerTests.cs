using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Testing.Activities.ViewModels;
using Xunit;

namespace Super.Testing.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task DiffDataTables() => await Verify<DiffDataTablesViewModel>(new DiffDataTables { AreEqual = Output<bool>() }, "Diff Data Tables",
        ["Expected", "Actual", "KeyColumns", "IgnoredColumns", "CheckRowOrder", "NumericTolerance", "DateTolerance", "IgnoreCase", "TrimText",
            "EmptyEqualsNull", "ConvertText", "MaxDifferences", "AreEqual", "Differences", "DifferenceCount", "DuplicateKeys"],
        required: ["Expected", "Actual"], principal: ["Expected", "Actual", "KeyColumns", "AreEqual", "Differences"]);

    [Fact]
    public async Task VerifySnapshot() => await Verify<VerifySnapshotViewModel>(new VerifySnapshot { SnapshotName = "a.txt" }, "Verify Snapshot",
        ["Actual", "SnapshotName", "IgnoredPaths", "IgnoreArrayOrder", "ScrubPatterns", "ThrowOnMismatch", "Matches", "Diff", "Updated"],
        required: ["Actual", "SnapshotName"], principal: ["Actual", "SnapshotName", "Matches", "Diff"]);

    [Fact]
    public async Task InjectFaultNamesItsSwitch()
    {
        var model = await Verify<InjectFaultViewModel>(new InjectFault { Message = "x" }, "Inject Fault",
            ["ExceptionType", "Message", "Times"], required: [], principal: ["ExceptionType", "Times"]);
        Assert.True(model.Note.IsVisible);
        Assert.Contains("Test profile", model.Note.Value);
        Assert.Equal(0, model.Note.OrderIndex);
    }

    [Fact]
    public async Task CheckActivityRunsOffersItsChoices()
    {
        var model = await Verify<CheckActivityRunsViewModel>(new CheckActivityRuns { Check = ActivityRunCheck.NeverRan }, "Check Activity Runs",
            ["Recording", "Activity", "MatchBy", "Check", "Times", "OtherActivity", "Passed", "RunCount", "Message"],
            required: ["Recording", "Activity"], principal: ["Recording", "Activity", "Check", "Times", "Passed"]);
        Assert.Equal(["Ran N times", "Never ran", "Ran before"], model.Check.DataSource.Items.Select(item => item.Label));
        Assert.Equal(["Display name", "Designer ID (IdRef)"], model.MatchBy.DataSource.Items.Select(item => item.Label));
        model.Check.Value = ActivityRunCheck.RanBefore;
        Assert.Contains("Check", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    private static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Testing.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Testing", entry.GetProperty("CategoryKey").GetString());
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
