using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Security;
using System.Text.Json;
using Super.Config.Activities.ViewModels;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public Task LoadBindsLocalAndRobotInputsAndExportsTheHandleAndProvenance() =>
        Verify<LoadConfigurationViewModel>(new LoadConfiguration
        {
            File = Input<string>("path"),
            EnvironmentName = Input<string>("environment"),
            Workbook = Input<string>("workbook"),
            Rules = Input<string>("declarations"),
            Overrides = Input<Dictionary<string, string>>("overrides"),
            Assets = Input<Dictionary<string, string>>("assets"),
            Credentials = Input<Dictionary<string, SecureString>>("credentials"),
            AssetPrefix = Input<string>("prefix"),
            RequiredQueues = Input<string[]>("requiredQueues"),
            AvailableQueues = Input<string[]>("availableQueues"),
            FolderId = Input<long>("folderId"),
            RobotId = Input<long>("robotId"),
            Scope = Input<string>("scope"),
            Configuration = Output<LoadedConfiguration>("settings"),
            Provenance = Output<Dictionary<string, string>>("sources")
        }, "Load Configuration", ["File", "Configuration"]);

    [Fact]
    public Task GetRequiresOnlyTheKeyAndBindsEachTypedOutputSeparately() =>
        Verify<GetConfigValueViewModel>(new GetConfigValue
        {
            Configuration = Input<LoadedConfiguration>("settings"),
            Key = Input<string>("name"),
            ValueType = Input<string>("kind"),
            Required = Input<bool>("mustExist"),
            DefaultValue = Input<string>("fallback"),
            Found = Output<bool>("exists"),
            StringValue = Output<string>("text"),
            IntegerValue = Output<int>("count"),
            DecimalValue = Output<decimal>("amount"),
            BooleanValue = Output<bool>("enabled"),
            SecretValue = Output<SecureString>("protectedValue")
        }, "Get Config Value", ["Key", "ValueType"]);

    [Fact]
    public Task ValidateBindsOptionalRulesAndSchemaAndReturnsTheValidationReport() =>
        Verify<ValidateConfigurationViewModel>(new ValidateConfiguration
        {
            Configuration = Input<LoadedConfiguration>("settings"),
            Rules = Input<string>("declarations"),
            Schema = Input<string>("schema"),
            RequiredQueues = Input<string[]>("queues"),
            ThrowOnInvalid = Input<bool>("failFast"),
            IsValid = Output<bool>("valid"),
            Errors = Output<string[]>("errors")
        }, "Validate Configuration", ["Configuration", "IsValid"]);

    [Fact]
    public Task FlagRequiresTheKeyAndShowsTheTypeAndTheDefaultValue() =>
        Verify<GetFeatureFlagViewModel>(new GetFeatureFlag
        {
            Key = Input<string>("name"),
            ValueType = FlagValueType.Number,
            DefaultValue = Input<string>("fallback"),
            Flags = Input<string>("flags"),
            Refresh = Input<bool>("refresh"),
            TargetingKey = Input<string>("customer"),
            Attributes = Input<Dictionary<string, object>>("attributes"),
            BooleanValue = Output<bool>("enabled"),
            StringValue = Output<string>("text"),
            NumberValue = Output<decimal>("amount"),
            JsonValue = Output<string>("json"),
            Variant = Output<string>("variant"),
            Reason = Output<string>("reason"),
            Source = Output<string>("source")
        }, "Get Feature Flag", ["Key", "ValueType", "DefaultValue"]);

    [Fact]
    public Task IfFeatureEnabledShowsBothGroupsOfSteps() =>
        Verify<IfFeatureEnabledViewModel>(new IfFeatureEnabled
        {
            Key = Input<string>("name"),
            DefaultValue = Input<bool>("fallback"),
            Flags = Input<string>("flags"),
            Refresh = Input<bool>("refresh"),
            TargetingKey = Input<string>("customer"),
            Attributes = Input<Dictionary<string, object>>("attributes"),
            Then = new ActivityAction(),
            Else = new ActivityAction(),
            Enabled = Output<bool>("enabled"),
            Variant = Output<string>("variant"),
            Reason = Output<string>("reason"),
            Source = Output<string>("source")
        }, "If Feature Enabled", ["Key", "Then", "Else"]);

    private static InArgument<T> Input<T>(string name) => new(new Variable<T>(name));
    private static OutArgument<T> Output<T>(string name) => new(new Variable<T>(name));

    private static async Task Verify<TModel>(Activity activity, string title, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Config.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            e => e.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("Configuration", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        var values = fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name,
            Value = field.GetValue(activity),
            IsVisible = true
        });
        await model.InitializeAsync([.. values]);
        var controls = await model.GetBrowsablePropertiesAsync();
        foreach (var field in fields)
        {
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model));
            var control = Assert.Single(controls, p => p.Name == field.Name);
            Assert.Equal(field.PropertyType, design.PropertyType);
            Assert.False(string.IsNullOrWhiteSpace(control.DisplayName));
            Assert.Equal(field.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(field.IsDefined(typeof(RequiredArgumentAttribute)), control.IsRequired);
            Assert.Equal(field.Name == nameof(GetConfigValue.Key), control.IsRequired);
            Assert.Equal(principal.Contains(field.Name), control.IsPrincipal);
            if (field.PropertyType.IsEnum) Assert.Equal(field.GetValue(activity), control.Value);
            else Assert.Same(field.GetValue(activity), control.Value);
            if (field.GetValue(activity) is InArgument) Assert.True(control.SupportsExpressions);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
