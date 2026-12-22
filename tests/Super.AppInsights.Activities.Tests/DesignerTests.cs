using System.Activities;
using System.Activities.DesignViewModels;
using System.Text.Json;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task SampleIsAvailableFromTheTestFixtureWithItsDesigner()
    {
        Assert.Equal("Super.TestFixtures", typeof(WriteMessage).Assembly.GetName().Name);
        var activity = new WriteMessage { Message = "hello" };
        using var model = CreateDesigner(typeof(WriteMessage));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(WriteMessage.Message), Value = activity.Message, IsVisible = true }
        ]);

        var message = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(WriteMessage.Message));
        Assert.True(message.IsRequired);
        Assert.True(message.IsPrincipal);
        Assert.Same(activity.Message, message.Value);
    }

    [Fact]
    public async Task SuperInitializeExposesItsInformationNote()
    {
        using var model = CreateDesigner(typeof(SuperInitialize));
        await model.InitializeAsync([]);

        var note = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == "Note");
        Assert.True(note.IsVisible);
        Assert.Equal(TextBlockWidgetLevel.Info, Assert.IsType<TextBlockWidget>(note.Widget).Level);
        Assert.Contains(SuperInitialize.MagicLabel, Assert.IsType<string>(note.Value));
    }

    [Fact]
    public async Task TrackEventBindsTheEventNameArgument()
    {
        var activity = new TrackEvent { EventName = new InArgument<string>("Invoice processed") };
        using var model = CreateDesigner(typeof(TrackEvent));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(TrackEvent.EventName), Value = activity.EventName, IsVisible = true }
        ]);

        var name = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(TrackEvent.EventName));
        Assert.True(name.IsRequired);
        Assert.True(name.IsPrincipal);
        Assert.Same(activity.EventName, name.Value);
    }

    // Follow the designer registration in the embedded metadata, including the constructor Studio calls.
    private static DesignPropertiesViewModel CreateDesigner(Type activity)
    {
        var assembly = activity.Assembly;
        var name = assembly.GetName().Name;
        using var stream = assembly.GetManifestResourceStream($"{name}.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        Assert.Equal($"{name}.dll", root.GetProperty("AssemblyRelativePath").GetString());
        var registration = Assert.Single(root.GetProperty("Activities").EnumerateArray(),
            entry => entry.GetProperty("FullName").GetString() == activity.FullName);
        var type = assembly.GetType(registration.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        return Assert.IsAssignableFrom<DesignPropertiesViewModel>(Activator.CreateInstance(type, new DesignServices()));
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
