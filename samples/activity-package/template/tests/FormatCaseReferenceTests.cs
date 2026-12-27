using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Text.Json;
using SampleCompany.Activities.ViewModels;
using Xunit;

namespace SampleCompany.Activities.Tests;

public sealed class FormatCaseReferenceTests
{
    [Theory]
    [InlineData(1, "CASE-000001")]
    [InlineData(42, "CASE-000042")]
    [InlineData(999999, "CASE-999999")]
    public void WorkflowReturnsTheReference(int number, string expected)
    {
        var output = WorkflowInvoker.Invoke(new FormatCaseReference { Number = number });
        Assert.Equal(expected, output[nameof(FormatCaseReference.Reference)]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000000)]
    public void RejectsNumbersOutsideTheRange(int number)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => WorkflowInvoker.Invoke(new FormatCaseReference { Number = number }));
        Assert.Equal(nameof(FormatCaseReference.Number), error.ParamName);
    }

    [Fact]
    public async Task EmbeddedRegistrationLoadsTheDesignerAndBindsBothArguments()
    {
        var assembly = typeof(FormatCaseReference).Assembly;
        var name = assembly.GetName().Name;
        using var stream = assembly.GetManifestResourceStream($"{name}.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var metadata = JsonDocument.Parse(stream);
        Assert.Equal($"{name}.dll", metadata.RootElement.GetProperty("AssemblyRelativePath").GetString());
        var entry = Assert.Single(metadata.RootElement.GetProperty("Activities").EnumerateArray());
        Assert.Equal(typeof(FormatCaseReference).FullName, entry.GetProperty("FullName").GetString());
        var icon = entry.GetProperty("IconKey").GetString();
        Assert.Contains($"{name}.Resources.Icons.{icon}", assembly.GetManifestResourceNames());

        var designer = assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true);
        using var model = Assert.IsType<FormatCaseReferenceViewModel>(
            Activator.CreateInstance(designer!, new DesignServices()));
        var activity = new FormatCaseReference { Number = 42, Reference = new Variable<string>("result") };
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Number), Value = activity.Number, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Reference), Value = activity.Reference, IsVisible = true }
        ]);
        Assert.True(model.Number.IsRequired);
        Assert.Same(activity.Number, model.Number.Value);
        Assert.Same(activity.Reference, model.Reference.Value);
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
