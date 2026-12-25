using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.AppInsights.Activities.Tests;
using Super.Extensions;
using Super.Siem.Activities.ViewModels;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Siem.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public Task SendRequiresOnlyTheEventNameAndBindsItsPropertiesAndResult() =>
        Verify<SendSecurityEventViewModel>(new SendSecurityEvent
        {
            EventName = new InArgument<string>(new Variable<string>("businessEvent")),
            EventProperties = { ["Region"] = new InArgument<string>(new Variable<string>("region")) },
            Accepted = new OutArgument<bool>(new Variable<bool>("queued"))
        }, "Send Security Event", ("EventName", "Event Name", true), ("EventProperties", "Event Properties", false),
            ("Accepted", "Accepted", false));

    [Fact]
    public Task SendToSplunkAlsoOffersAnIndexAndASourceType() =>
        Verify<SendSplunkEventViewModel>(new SendSplunkEvent
        {
            EventName = new InArgument<string>(new Variable<string>("businessEvent")),
            EventProperties = { ["Region"] = new InArgument<string>(new Variable<string>("region")) },
            Index = new InArgument<string>(new Variable<string>("index")),
            SourceType = new InArgument<string>(new Variable<string>("sourceType")),
            Accepted = new OutArgument<bool>(new Variable<bool>("queued"))
        }, "Send Splunk Event", ("EventName", "Event Name", true), ("EventProperties", "Event Properties", false),
            ("Index", "Index", false), ("SourceType", "Source Type", false), ("Accepted", "Accepted", false));

    // The same rows as in Track Event, so that they can be copied between both activities.
    [Fact]
    public async Task EventPropertiesAreRowsWithAFixedKeyAndATypedExpression()
    {
        var activity = new SendSecurityEvent { EventName = "OrderExported" };
        using var model = new SendSecurityEventViewModel(new DesignServices());
        await model.InitializeAsync([new DisplayPropertyValue
        {
            Name = nameof(SendSecurityEvent.EventProperties), Value = activity.EventProperties, IsVisible = true
        }]);
        var grid = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(SendSecurityEvent.EventProperties));
        Assert.True(grid.IsCollection);
        Assert.Equal(ViewModelWidgetType.Dictionary, grid.Widget.Type);
        Assert.Equal(["Event Properties", "Key", "Value"], new[]
        {
            WidgetMetadataConstants.DictionaryCt.WindowTitle, WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle,
            WidgetMetadataConstants.DictionaryCt.ColumnValueTitle
        }.Select(key => grid.Widget.Metadata[key]));

        var count = new Variable<int>("count", 6);
        // A row can have the name of an activity input.
        model.EventProperties.Value = new()
        {
            [nameof(SendSecurityEvent.EventName)] = new InArgument<string>("Batch"),
            ["ItemCount"] = new InArgument<int>(context => count.Get(context) + 1)
        };
        var changes = await model.AcceptChangesAsync();
        Assert.Contains(nameof(SendSecurityEvent.EventProperties), changes.ChangedPropertyNames);
        activity.EventProperties = Assert.IsType<Dictionary<string, InArgument>>(grid.Value);

        var memory = new Memory();
        Assert.Null(SecurityTestData.Run(new Sequence { Variables = { count }, Activities = { activity } }, [new SecurityEventForwarder(
            new SecuritySettings { Enabled = true, Destinations = [new(memory.Open)], Properties = new HashSet<string> { "EventName", "ItemCount" } })]));
        var record = Assert.Single(memory.Actions);
        Assert.Equal(("OrderExported", "Batch", "7"), (record.Text(SecurityTestData.Security + "label"),
            record.Text(TelemetryConventions.PropertyPrefix + "EventName"), record.Text(TelemetryConventions.PropertyPrefix + "ItemCount")));
    }

    [Fact]
    public Task TestBindsOnlyItsResult() =>
        Verify<TestSecuritySinkViewModel>(new TestSecuritySink
        {
            Delivered = new OutArgument<bool>(new Variable<bool>("written"))
        }, "Test Security Sink", ("Delivered", "Delivered", true));

    private static readonly (string, string, bool)[] Connection =
    [
        ("Scope", "Scope", false), ("OrchestratorUrl", "Orchestrator URL", false), ("IncludeRawRecord", "Include Raw Record", false)
    ];

    private static readonly (string, string, bool)[] Window =
    [
        ("From", "From", true), ("To", "To", true), ("Records", "Records", false), ("ReadUntil", "Read Until", false), .. Connection
    ];

    [Fact]
    public Task ReadAuditEventsOffersTheThreeAudits() =>
        Verify<ReadOrchestratorAuditEventsViewModel>(new ReadOrchestratorAuditEvents
        {
            Source = OrchestratorEventSource.OrganizationAudit, From = new InArgument<DateTimeOffset>(new Variable<DateTimeOffset>("from")),
            Records = new OutArgument<string[]>(new Variable<string[]>("records"))
        }, "Read Orchestrator Audit Events", [("Source", "Source", true), ("Organization", "Organization", false), .. Window]);

    [Fact]
    public Task ReadJobEventsNeedsAFolder() =>
        Verify<ReadJobEventsViewModel>(new ReadJobEvents { FolderPath = new InArgument<string>(new Variable<string>("folder")) },
            "Read Job Events", [("FolderPath", "Folder", true), .. Window]);

    [Fact]
    public Task ForwardNeedsASourceAndACheckpoint() =>
        Verify<ForwardOrchestratorEventsViewModel>(new ForwardOrchestratorEvents
        {
            Source = OrchestratorEventSource.Jobs, CheckpointAsset = new InArgument<string>(new Variable<string>("asset")),
            Completed = new OutArgument<bool>(new Variable<bool>("completed"))
        }, "Forward Orchestrator Events",
        [
            ("Source", "Source", true), ("FolderPath", "Folder", true), ("CheckpointAsset", "Checkpoint Asset", true),
            ("CheckpointFolder", "Checkpoint Folder", true), ("Organization", "Organization", false), ("Start", "Start", false),
            ("OverlapMinutes", "Overlap Minutes", false), ("CheckpointScope", "Checkpoint Scope", false),
            ("ForwardedCount", "Forwarded Count", false), ("Completed", "Completed", false), .. Connection
        ]);

    [Fact]
    public void StudioOffersOnlyTheSettingsThatAProjectOwns()
    {
        var studio = new StubSettingsService();
        SiemDesignRegistration.Register(studio);

        Assert.Equal(SiemSettingKeys.Category, Assert.Single(studio.Categories).Key);
        Assert.Equal(["Super.Siem.ActivityMap", "Super.Siem.Properties"], studio.Settings.Select(setting => setting.Key));
        var settings = studio.Settings.Cast<SingleValueEditorDescription<string>>().ToArray();
        Assert.All(settings, setting =>
        {
            Assert.Empty(setting.DefaultValue);
            Assert.Empty(setting.Validate(""));
            Assert.Empty(setting.Validate("asset:Security"));
            Assert.NotEmpty(setting.Validate("not valid, {"));
        });
        Assert.Empty(settings[0].Validate("""{"Company.Upload":"http.request","UiPath.Core.Activities.MoveFile":"off"}"""));
        Assert.NotEmpty(settings[0].Validate("""{"Company.Upload":"unknown"}"""));
        Assert.Empty(settings[1].Validate("Region, OrderCount"));
        Assert.NotEmpty(settings[1].Validate("Region.Name"));
    }

    private static async Task Verify<TModel>(Activity activity, string title,
        params (string Name, string Label, bool Principal)[] fields) where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Siem.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            item => item.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("Security", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(type.Name + ".svg", entry.GetProperty("IconKey"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()?.Description, entry.GetProperty("DescriptionKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.DeclaringType!.Assembly == type.Assembly).ToArray();
        Assert.Equal(fields.Select(f => f.Name).Order(), properties.Select(p => p.Name).Order());
        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var values = properties.Select(property => new DisplayPropertyValue
        {
            Name = property.Name, Value = property.GetValue(activity), IsVisible = true
        });
        await model.InitializeAsync([.. values]);
        var controls = await model.GetBrowsablePropertiesAsync();
        var note = Assert.Single(controls, control => control.Name == "Note");
        Assert.True(note.IsVisible);
        Assert.Equal(TextBlockWidgetLevel.Info, Assert.IsType<TextBlockWidget>(note.Widget).Level);
        var setup = Assert.IsType<string>(note.Value);
        // The reading activities send nothing, so they need no forwarder.
        Assert.All(activity is ReadEventsActivity ? new[] { "**Scope**", "**Orchestrator URL**" } : ["SUPER_SIEM_ENABLED=true", "Super Initialize"],
            part => Assert.Contains(part, setup));

        foreach (var (name, label, principal) in fields)
        {
            var property = type.GetProperty(name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(name)!.GetValue(model));
            var control = Assert.Single(controls, item => item.Name == name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Equal(property.GetValue(activity), control.Value);
            Assert.Equal(label, control.DisplayName);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(name is "EventName" or "From" or "CheckpointAsset" or "CheckpointFolder" || type == typeof(ReadJobEvents) && name == "FolderPath",
                property.IsDefined(typeof(RequiredArgumentAttribute)));
            Assert.Equal(property.IsDefined(typeof(RequiredArgumentAttribute)), control.IsRequired);
            Assert.Equal(principal, control.IsPrincipal);
            Assert.True(control.SupportsExpressions || control.IsCollection || control.Widget?.Type == ViewModelWidgetType.Dropdown || typeof(OutArgument).IsAssignableFrom(property.PropertyType));
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
