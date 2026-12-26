using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.CodingAgents.Activities.ViewModels;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.CodingAgents.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task TheScopeStartsWithTheAgentAndItsAccess()
    {
        using var model = await Verify<CodingAgentScopeViewModel>(new CodingAgentScope(), "Coding Agent Scope",
            ["Body", "Agent", "WorkingFolder", "ApiKey", "Access", "Timeout", "MaxTurns", "MaxCostUsd", "KeepSessions", "Program",
                "EnvironmentVariables", "SecretVariables"], required: ["Body", "WorkingFolder"], principal: ["Body", "Agent", "WorkingFolder", "ApiKey", "Access"]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Equal(["Claude Code", "Codex"], model.Agent.DataSource.Items.Select(item => item.Label));
        Assert.Equal(["Read only", "Edit files"], model.Access.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task TheStepStartsWithThePromptAndItsText() =>
        (await Verify<RunCodingAgentViewModel>(new RunCodingAgent(), "Run Coding Agent",
            ["Prompt", "OutputSchema", "Model", "ContinueSession", "Text", "StructuredOutput", "SessionId", "InputTokens", "OutputTokens", "CostUsd", "DeniedTools"],
            ["Prompt"], ["Prompt", "Text"])).Dispose();

    [Fact]
    public void StudioShowsTheLimit()
    {
        var calls = new List<object?>();
        CodingAgentDesignRegistration.Register(Proxy.For<IActivitiesSettingsService>((_, arguments) => calls.AddRange(arguments)));
        var category = Assert.IsType<SettingsCategory>(calls[0]);
        var editor = Assert.IsType<SingleValueEditorDescription<string>>(calls[2]);
        Assert.Equal((CodingAgentSettingKeys.Category, CodingAgentSettingKeys.MaxAccess, ""), (category.Key, editor.Key, editor.DefaultValue));
        Assert.Same(category, calls[1]);
        Assert.Empty(editor.Validate("Off"));
        Assert.NotEmpty(editor.Validate("All"));
    }

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.CodingAgents.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(), one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal(("Coding agents", title), (entry.GetProperty("CategoryKey").GetString(), entry.GetProperty("DisplayNameKey").GetString()));
        Assert.Equal((title, title), (type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName, activity.DisplayName));

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties().Where(property => property.DeclaringType!.Assembly == type.Assembly).ToList();
        Assert.Equal(order.Order(), fields.Select(field => field.Name).Order());
        await model.InitializeAsync([.. fields.Select(field => new DisplayPropertyValue { Name = field.Name, Value = field.GetValue(activity), IsVisible = true })]);
        var controls = (await model.GetBrowsablePropertiesAsync()).Where(control => order.Contains(control.Name)).ToList();
        Assert.Equal(order, controls.OrderBy(control => control.OrderIndex).Select(control => control.Name));
        Assert.Equal(required.Order(), controls.Where(control => control.IsRequired).Select(control => control.Name).Order());
        Assert.Equal(principal.Order(), controls.Where(control => control.IsPrincipal).Select(control => control.Name).Order());
        foreach (var field in fields)
        {
            var control = controls.Single(one => one.Name == field.Name);
            Assert.Equal(field.PropertyType, Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model)).PropertyType);
            Assert.Equal(field.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            if (field.PropertyType.IsSubclassOf(typeof(Argument))) Assert.Equal(control.IsRequired, field.IsDefined(typeof(RequiredArgumentAttribute)));
        }
        return model;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }

    private class Proxy : DispatchProxy
    {
        private Action<string, object?[]> _call = null!;

        internal static T For<T>(Action<string, object?[]> call)
        {
            var proxy = Create<T, Proxy>();
            ((Proxy)(object)proxy!)._call = call;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            _call(method!.Name, arguments ?? []);
            return null;
        }
    }
}
