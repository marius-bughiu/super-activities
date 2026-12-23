using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Audit.Activities.ViewModels;
using Super.Extensions;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task RegisteredDesignerBindsBothOptionalStringArguments()
    {
        var activity = new GetJobProvenance
        {
            ExpectedSbom = new InArgument<string>(new Variable<string>("approvedInventory")),
            Record = new OutArgument<string>(new Variable<string>("jobRecord"))
        };
        var type = typeof(GetJobProvenance);
        var assembly = type.Assembly;
        using var stream = assembly.GetManifestResourceStream("Super.Audit.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var metadata = JsonDocument.Parse(stream);
        var entry = Assert.Single(metadata.RootElement.GetProperty("Activities").EnumerateArray(),
            item => item.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Audit", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal("Get Job Provenance", entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal("Get Job Provenance", type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal("Get Job Provenance", activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);

        var designer = assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<GetJobProvenanceViewModel>(Activator.CreateInstance(designer, new DesignServices()));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.ExpectedSbom), Value = activity.ExpectedSbom, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Record), Value = activity.Record, IsVisible = true }
        ]);
        var properties = await model.GetBrowsablePropertiesAsync();
        var input = Assert.Single(properties, property => property.Name == nameof(activity.ExpectedSbom));
        Assert.Equal("Expected SBOM", input.DisplayName);
        Assert.Equal(typeof(InArgument<string>), model.ExpectedSbom.PropertyType);
        Assert.Equal(GetJobProvenance.ExpectedSbomDescription, input.Tooltip);
        Assert.False(input.IsRequired);
        Assert.True(input.IsPrincipal);
        Assert.True(input.SupportsExpressions);
        Assert.Same(activity.ExpectedSbom, input.Value);

        var output = Assert.Single(properties, property => property.Name == nameof(activity.Record));
        Assert.Equal("Record", output.DisplayName);
        Assert.Equal(typeof(OutArgument<string>), model.Record.PropertyType);
        Assert.Equal(GetJobProvenance.RecordDescription, output.Tooltip);
        Assert.False(output.IsRequired);
        Assert.True(output.IsPrincipal);
        Assert.Same(activity.Record, output.Value);
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
