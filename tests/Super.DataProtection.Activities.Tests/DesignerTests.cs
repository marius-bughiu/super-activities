using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.DataProtection.Activities.ViewModels;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task RedactTextShowsTheTextAndTheResult() => (await Verify<RedactTextViewModel>(
        new RedactText { Text = "text", RedactedText = Output<string>(), Findings = Output<SensitiveFinding[]>() }, "Redact Text",
        ["Text", "RedactedText", "Detectors", "Patterns", "Findings"], required: ["Text"], principal: ["Text", "RedactedText"])).Dispose();

    [Fact]
    public async Task MaskValueOffersItsFormats()
    {
        using var model = await Verify<MaskValueViewModel>(new MaskValue { Value = "value", Format = MaskFormat.Phone }, "Mask Value",
            ["Value", "Format", "Pattern", "MaskedValue"], required: ["Value"], principal: ["Value", "Format", "Pattern", "MaskedValue"]);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Format.Widget.Type);
        Assert.Equal(["Card", "Email", "Phone", "Custom"], model.Format.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task TokenizeValueRequiresAKey() => (await Verify<TokenizeValueViewModel>(
        new TokenizeValue { Value = "value", Key = Make.KeyInput() }, "Tokenize Value", ["Value", "Key", "KeyId", "Context", "Token"],
        required: ["Value", "Key"], principal: ["Value", "Key", "Context", "Token"])).Dispose();

    [Fact]
    public async Task DetokenizeValueRequiresAKey() => (await Verify<DetokenizeValueViewModel>(
        new DetokenizeValue { Token = "token", Key = Make.KeyInput() }, "Detokenize Value", ["Token", "Key", "Context", "Value"],
        required: ["Token", "Key"], principal: ["Token", "Key", "Context", "Value"])).Dispose();

    [Fact]
    public async Task HashForJoinRequiresAKey() => (await Verify<HashForJoinViewModel>(
        new HashForJoin { Value = "value", Key = Make.KeyInput() }, "Hash for Join", ["Value", "Key", "Hash"],
        required: ["Value", "Key"], principal: ["Value", "Key", "Hash"])).Dispose();

    private static OutArgument<T> Output<T>() => new(new Variable<T>("result"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.DataProtection.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Data Protection", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Equal(order.Order(), fields.Select(field => field.Name).Order());
        await model.InitializeAsync([.. fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name, Value = field.GetValue(activity), IsVisible = true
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
