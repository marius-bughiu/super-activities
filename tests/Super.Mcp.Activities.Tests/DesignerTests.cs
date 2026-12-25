using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Mcp.Activities.ViewModels;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Mcp.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task TheScopeStartsWithItsBodyAndTheServer()
    {
        using var model = await Verify<McpClientScopeViewModel>(new McpClientScope(), "MCP Client Scope",
            ["Body", "Transport", "Command", "Arguments", "Url", "EnvironmentVariables", "SecretVariables", "WorkingFolder", "AllowUnpinnedPackage",
                "Headers", "SecretHeaders", "BearerToken", "TokenEndpoint", "ClientId", "ClientSecret", "Scopes", "ProtocolVersion", "ConnectTimeout",
                "RequestTimeout", "ServerName"], required: ["Body"], principal: ["Body", "Transport", "Command", "Arguments", "Url"]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Equal(["Stdio", "Streamable HTTP"], model.Transport.DataSource.Items.Select(item => item.Label));
        Assert.Equal(["Automatic", "2026-07-28", "2025-11-25"], model.ProtocolVersion.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task TheOtherActivitiesShowTheirInputsFirst()
    {
        (await Verify<ListMcpToolsViewModel>(new ListMcpTools(), "List MCP Tools", ["Tools"], [], ["Tools"])).Dispose();
        (await Verify<CallMcpToolViewModel>(new CallMcpTool(), "Call MCP Tool",
            ["Tool", "ArgumentsJson", "Arguments", "Text", "IsError", "StructuredContent", "Content"], ["Tool"],
            ["Tool", "ArgumentsJson", "Arguments", "Text", "IsError"])).Dispose();
        (await Verify<ListMcpResourcesViewModel>(new ListMcpResources(), "List MCP Resources", ["Resources"], [], ["Resources"])).Dispose();
        (await Verify<ReadMcpResourceViewModel>(new ReadMcpResource(), "Read MCP Resource", ["Uri", "Text", "Contents"], ["Uri"], ["Uri", "Text"])).Dispose();
        (await Verify<GetMcpPromptViewModel>(new GetMcpPrompt(), "Get MCP Prompt", ["Prompt", "Arguments", "Text", "Messages"], ["Prompt"],
            ["Prompt", "Arguments", "Text"])).Dispose();
    }

    [Fact]
    public void StudioShowsTheAllowList()
    {
        var calls = new List<object?>();
        var settings = Proxy.For<IActivitiesSettingsService>((_, arguments) => calls.AddRange(arguments));
        McpDesignRegistration.Register(settings);
        var category = Assert.IsType<SettingsCategory>(calls[0]);
        var editor = Assert.IsType<SingleValueEditorDescription<string>>(calls[2]);
        Assert.Equal((McpSettingKeys.Category, McpSettingKeys.AllowedServers, ""), (category.Key, editor.Key, editor.DefaultValue));
        Assert.Same(category, calls[1]);
        Assert.Empty(editor.Validate(editor.Description[(editor.Description.IndexOf("Example: ") + 9)..]));
        Assert.NotEmpty(editor.Validate("{"));
    }

    [Fact]
    public void AScopeNeedsABodyAndTheAddressOfItsTransport()
    {
        static string[] Errors(McpClientScope scope) =>
            System.Activities.Validation.ActivityValidationServices.Validate(scope).Errors.Select(error => error.Message).ToArray();
        Assert.Equal(["'MCP Client Scope' requires a Body.", "'MCP Client Scope' requires a Command."], Errors(new()));
        Assert.Contains("'MCP Client Scope' requires a URL.", Errors(new() { Transport = McpServerTransport.StreamableHttp, Command = "npx" }));
        Assert.Empty(Errors(new() { Command = "npx", Body = new() { Handler = new ListMcpTools() } }));
    }

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Mcp.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(), one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal(("MCP", title), (entry.GetProperty("CategoryKey").GetString(), entry.GetProperty("DisplayNameKey").GetString()));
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
