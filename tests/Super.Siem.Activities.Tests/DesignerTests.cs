using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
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
            EventProperties = new InArgument<Dictionary<string, object>>(new Variable<Dictionary<string, object>>("approvedFields")),
            Accepted = new OutArgument<bool>(new Variable<bool>("queued"))
        }, "Send Security Event", ("EventName", "Event Name", true), ("EventProperties", "Event Properties", false),
            ("Accepted", "Accepted", false));

    [Fact]
    public Task TestBindsOnlyItsResult() =>
        Verify<TestSecuritySinkViewModel>(new TestSecuritySink
        {
            Delivered = new OutArgument<bool>(new Variable<bool>("written"))
        }, "Test Security Sink", ("Delivered", "Delivered", true));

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

    private static async Task Verify<TModel>(CodeActivity activity, string title,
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

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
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
        Assert.Contains("SUPER_SIEM_ENABLED=true", setup);
        Assert.Contains("Super Initialize", setup);

        foreach (var (name, label, principal) in fields)
        {
            var property = type.GetProperty(name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(name)!.GetValue(model));
            var control = Assert.Single(controls, item => item.Name == name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Same(property.GetValue(activity), control.Value);
            Assert.Equal(label, control.DisplayName);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(name == "EventName", property.IsDefined(typeof(RequiredArgumentAttribute)));
            Assert.Equal(name == "EventName", control.IsRequired);
            Assert.Equal(principal, control.IsPrincipal);
            Assert.True(control.SupportsExpressions || typeof(OutArgument).IsAssignableFrom(property.PropertyType));
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
