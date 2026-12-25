using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Extensions;
using Super.Governance.Activities.ViewModels;
using Super.Json.Activities;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;
using static Super.Extensions.Tests.AnalyzerProxy;
using static Super.Governance.Activities.Tests.AiUsageJob;

namespace Super.Governance.Activities.Tests;

public sealed class GetAiUsageSummaryTests : IDisposable
{
    private readonly AiUsageJob _job = new();
    private readonly Variable<string> _json = new();
    private readonly Variable<DataTable> _table = new();
    private readonly Variable<long> _calls = new();
    private readonly Variable<bool> _usedUp = new(), _available = new();
    private (string Json, DataTable Table, long Calls, bool UsedUp, bool Available) _read;

    public void Dispose() => _job.Dispose();

    private Sequence Read(bool fail = false) => new()
    {
        Variables = { _json, _table, _calls, _usedUp, _available },
        Activities =
        {
            new GetAiUsageSummary
            {
                FailIfBudgetUsedUp = fail, Json = new(_json), Table = new(_table), Calls = new(_calls), BudgetUsedUp = new(_usedUp), Available = new(_available)
            },
            new Outputs(read => _read = read) { Json = new(_json), Table = new(_table), Calls = new(_calls), UsedUp = new(_usedUp), Available = new(_available) }
        }
    };

    private JsonElement Json()
    {
        Assert.Empty(JsonSchemaValidator.Validate(_read.Json, AiUsageData.Read("usage.schema.json")));
        return JsonDocument.Parse(_read.Json).RootElement;
    }

    [Fact]
    public void AWorkflowReadsItsUsageWhileItRuns()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"units":{"AIU":5}}}""";
        Assert.Null(_job.Run(GenAi(), GenAi(), new AskModel(AskModel.Call(cost: 0.5m)), Read(fail: true)));
        Assert.Equal((3, false, true), (_read.Calls, _read.UsedUp, _read.Available));
        var json = Json();
        Assert.True(json.GetProperty("partial").GetBoolean());
        Assert.Equal("Invoice import", json.GetProperty("processName").GetString());
        Assert.Contains("not billing data", json.GetProperty("ai").GetProperty("note").GetString());
        object Cell(string section, string name, string column) => _read.Table.Select($"Section = '{section}' AND Name = '{name}'").Single()[column];
        Assert.Contains("not billing data", (string)Cell("Note", "Note", "Detail"));
        Assert.Equal((3d, 2d, 0.5, 2d), (Cell("Usage", "Calls", "Value"), Cell("Units", "AIU", "Value"), Cell("Cost", "USD", "Value"), Cell("Calls", "uipath-uipath-airdk", "Value")));
        Assert.Equal((2d, "Limit 5"), (Cell("Budget", "job.units.AIU", "Value"), Cell("Budget", "job.units.AIU", "Detail")));
        // The activity reads the counts and is no call itself.
        Assert.Equal(3, _job.Usage.GetProperty("calls").GetInt64());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ItStopsAWorkflowBeforeTheNextStepOfUiPathOnlyIfAsked(bool fail)
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1}}""";
        var error = _job.Run(GenAi(), Read(fail), GenAi());
        Assert.Equal(fail, error is AiBudgetExceededException);
        Assert.Equal(fail ? 1 : 2, _job.Usage.GetProperty("calls").GetInt64());
        if (!fail) Assert.Equal((1, true), (_read.Calls, _read.UsedUp));
    }

    [Fact]
    public void WithoutSuperInitializeItReturnsZeros()
    {
        WorkflowInvoker.Invoke(Read(fail: true));
        Assert.Equal((0, false, false), (_read.Calls, _read.UsedUp, _read.Available));
        Assert.False(Json().GetProperty("available").GetBoolean());
        Assert.Contains("not billing data", (string)_read.Table.Rows[0]["Detail"]);
    }

    [Fact]
    public async Task TheDesignerShowsEveryPropertyAndSaysThatTheNumbersAreEstimates()
    {
        var type = typeof(GetAiUsageSummary);
        using var stream = type.Assembly.GetManifestResourceStream("Super.Governance.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray());
        Assert.Equal((type.FullName, "Get AI Usage Summary"), (entry.GetProperty("FullName").GetString(), entry.GetProperty("DisplayNameKey").GetString()));
        Assert.Equal(typeof(GetAiUsageSummaryViewModel).FullName, entry.GetProperty("ViewModelType").GetString());

        var activity = new GetAiUsageSummary();
        Assert.Equal("Get AI Usage Summary", activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        using var model = new GetAiUsageSummaryViewModel(new Services());
        await model.InitializeAsync([.. properties.Select(p => new DisplayPropertyValue { Name = p.Name, Value = p.GetValue(activity), IsVisible = true })]);
        var controls = await model.GetBrowsablePropertiesAsync();
        Assert.Contains("not billing data", (string)Assert.Single(controls, p => p.Name == "Note").Value);
        foreach (var property in properties)
        {
            var control = Assert.Single(controls, p => p.Name == property.Name);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()!.Description, control.Tooltip);
            Assert.Equal(property.Name is "FailIfBudgetUsedUp" or "Json", control.IsPrincipal);
        }
    }

    [Fact]
    public void StudioShowsTheProjectSettingsAndNotThoseOfTheOperator()
    {
        var settings = new List<SingleValueEditorDescription<string>>();
        GovernanceDesignRegistration.Register(For<IActivitiesSettingsService>((_, args) =>
        {
            settings.AddRange(args!.OfType<SingleValueEditorDescription<string>>());
            return null;
        }));
        Assert.Equal([GovernanceSettingKeys.AiBudget, GovernanceSettingKeys.AiCatalog], settings.Select(item => item.Key));
        var budget = settings[0];
        Assert.Equal("", budget.DefaultValue);
        Assert.All(new[] { "", "asset:Budget", """{"job":{"calls":3}}""" }, text => Assert.Equal("", budget.Validate(text)));
        Assert.Contains("job", budget.Validate("secret-text"));
        Assert.DoesNotContain("secret-text", budget.Validate("secret-text"));
    }

    private sealed class Outputs(Action<(string, DataTable, long, bool, bool)> read) : CodeActivity
    {
        public InArgument<string> Json { get; set; } = null!;
        public InArgument<DataTable> Table { get; set; } = null!;
        public InArgument<long> Calls { get; set; } = null!;
        public InArgument<bool> UsedUp { get; set; } = null!;
        public InArgument<bool> Available { get; set; } = null!;

        protected override void Execute(CodeActivityContext context) =>
            read((Json.Get(context), Table.Get(context), Calls.Get(context), UsedUp.Get(context), Available.Get(context)));
    }

    private sealed class Services : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
