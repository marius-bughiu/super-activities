using System.Activities;
using System.Activities.DesignViewModels;
using System.ComponentModel;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task LegacyDescriptorDoesNotAddABrowsableMemberToTheRegisteredViewModel()
    {
        SuperExtensions.Clear();
        try
        {
#pragma warning disable CS0618 // Compare the old descriptor with the real activity view model.
            SuperExtensions.EnableDesignTime([new LegacyExtension()]);
#pragma warning restore CS0618
            var activity = new WriteMessage { Message = "hello" };
            Assert.NotNull(TypeDescriptor.GetProperties(activity)["MaxRetries"]);
            using var model = CreateDesigner(typeof(WriteMessage));
            await model.InitializeAsync([
                new DisplayPropertyValue { Name = nameof(WriteMessage.Message), Value = activity.Message, IsVisible = true }
            ]);
            var properties = await model.GetBrowsablePropertiesAsync();
            Assert.Contains(properties, p => p.Name == nameof(WriteMessage.Message));
            Assert.DoesNotContain(properties, p => p.Name == "MaxRetries");
        }
        finally { SuperExtensions.Clear(); }
    }

    private sealed class LegacyExtension : IActivityExtension
    {
        public string Name => "Legacy";
        public IReadOnlyList<ExtensionPropertyDefinition> Properties { get; } = [new("MaxRetries", typeof(int))];
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnBeforeExecute(ExtensionExecutionContext context) { }
        public void OnAfterExecute(ExtensionExecutionContext context) { }
    }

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
    public async Task SuperInitializeBindsOptionalLabels()
    {
        using var model = CreateDesigner(typeof(SuperInitialize));
        string[] labels = [nameof(SuperInitialize.RobotName), nameof(SuperInitialize.FolderName),
            nameof(SuperInitialize.TenantName), nameof(SuperInitialize.OrganizationId)];
        var inputs = labels.Select(label => new DisplayPropertyValue
        {
            Name = label, Value = new InArgument<string>("Example"), IsVisible = true
        }).ToArray();
        await model.InitializeAsync(inputs);
        var properties = await model.GetBrowsablePropertiesAsync();
        foreach (var input in inputs)
        {
            var property = Assert.Single(properties, p => p.Name == input.Name);
            Assert.False(property.IsRequired);
            Assert.Same(input.Value, property.Value);
        }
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
        var entry = Assert.Single(ActivityMetadata.Read(activity.Assembly), r => r.FullName == activity.FullName);
        return entry.CreateDesigner(activity.Assembly);
    }
}
