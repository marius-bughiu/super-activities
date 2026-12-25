using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Coordination.Activities.ViewModels;
using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class DesignerTests
{
    private static readonly string[] Settings = ["Provider", "ConnectionString", "WaitTimeout", "LeaseDuration"];
    private static readonly string[] State = ["SharedBy", "Provider", "ConnectionString"];
    private static readonly string[] Key = ["Key", "KeyScope", "QueueItem"];

    [Fact]
    public async Task LockScopeStartsWithItsBodyAndResource()
    {
        using var model = await Verify<LockScopeViewModel>(Make.Lock(new Sequence()), "Lock Scope",
            ["Body", "Resource", .. Settings], required: ["Body", "Resource", "ConnectionString"],
            principal: ["Body", "Resource", "Provider", "ConnectionString"]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Provider.Widget.Type);
        Assert.Equal(["SQL Server", "PostgreSQL", "Redis", "Azure Blob"], model.Provider.DataSource.Items.Select(item => item.Label));
        model.Provider.Value = CoordinationProvider.Redis;
        Assert.Contains("Provider", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task SemaphoreScopeAddsTheLimit() =>
        (await Verify<SemaphoreScopeViewModel>(Make.Ready(new SemaphoreScope { Resource = "exports", Body = Make.Body() }),
            "Semaphore Scope", ["Body", "Resource", "MaxHolders", .. Settings],
            required: ["Body", "Resource", "ConnectionString"],
            principal: ["Body", "Resource", "MaxHolders", "Provider", "ConnectionString"])).Dispose();

    [Fact]
    public async Task EnsureSingleInstanceOffersItsThreeModes()
    {
        var activity = Make.Ready(new EnsureSingleInstance { Body = Make.Body(), Entered = Output<bool>("entered") });
        using var model = await Verify<EnsureSingleInstanceViewModel>(activity, "Ensure Single Instance",
            ["Body", "WhenRunning", "InstanceKey", .. Settings, "Entered"], required: ["Body", "ConnectionString"],
            principal: ["Body", "WhenRunning", "Provider", "ConnectionString"]);
        Assert.Equal(["Exit", "Wait", "Fail"], model.WhenRunning.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task AcquireLockNeedsAVariableForTheHandle() =>
        (await Verify<AcquireLockViewModel>(Make.Ready(new AcquireLock { Resource = "ledger", Handle = Output<LockHandle?>("handle") }),
            "Acquire Lock", ["Resource", "Handle", .. Settings], required: ["Resource", "Handle", "ConnectionString"],
            principal: ["Resource", "Handle", "Provider", "ConnectionString"])).Dispose();

    [Fact]
    public async Task ReleaseLockNeedsOnlyTheHandle() =>
        (await Verify<ReleaseLockViewModel>(new ReleaseLock { Handle = new(new Variable<LockHandle?>("handle")), WasHeld = Output<bool>("held") },
            "Release Lock", ["Handle", "WasHeld"], required: ["Handle"], principal: ["Handle"])).Dispose();

    [Fact]
    public async Task RunOnceShowsTheKeyBeforeTheServer()
    {
        var activity = Make.Ready(new RunOnce { Key = "INV-1/post", Body = Make.Body(), Skipped = Output<bool>("skipped"),
            Outputs = new(new Variable<Dictionary<string, object>>("outputs")) });
        using var model = await Verify<RunOnceViewModel>(activity, "Run Once",
            ["Body", .. Key, .. Settings, "Retention", "Outputs", "Skipped"], required: ["Body", "Key", "ConnectionString"],
            principal: ["Body", .. Key, "Provider", "ConnectionString"]);
        Assert.Equal(["Global", "Queue item", "Job"], model.KeyScope.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task WasStepDoneReturnsTheStoredOutputs() =>
        (await VerifyStep<WasStepDoneViewModel>(new WasStepDone { IsDone = Output<bool>("done"), Outputs = Output<Dictionary<string, object>>("outputs") },
            "Was Step Done", "IsDone", "Outputs")).Dispose();

    [Fact]
    public async Task MarkStepDoneTakesTheRetention() =>
        (await VerifyStep<MarkStepDoneViewModel>(new MarkStepDone { AlreadyDone = Output<bool>("done") },
            "Mark Step Done", "Retention", "Outputs", "AlreadyDone")).Dispose();

    [Fact]
    public async Task ClearIdempotencyKeyReportsTheResult() =>
        (await VerifyStep<ClearIdempotencyKeyViewModel>(new ClearIdempotencyKey { WasCleared = Output<bool>("cleared") },
            "Clear Idempotency Key", "WasCleared")).Dispose();

    [Fact]
    public async Task RateLimitScopeShowsTheLimitBeforeTheServer()
    {
        using var model = await Verify<RateLimitScopeViewModel>(Make.Limit(new Sequence()), "Rate Limit Scope",
            ["Body", "Resource", "Permits", "Interval", .. State, "WaitTimeout", "Burst"], required: ["Body", "Resource"],
            principal: ["Body", "Resource", "Permits", "Interval", .. State]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Equal(["All jobs", "This job"], model.SharedBy.DataSource.Items.Select(item => item.Label));
        // Azure Blob keeps locks only.
        Assert.Equal(["SQL Server", "PostgreSQL", "Redis"], model.Provider.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task CircuitBreakerScopeShowsWhenItOpens() =>
        (await Verify<CircuitBreakerScopeViewModel>(Make.Circuit(new Sequence()), "Circuit Breaker Scope",
            ["Body", "Resource", "FailureThreshold", "BreakDuration", .. State, "FailureWindow", "LeaseDuration", "CountOn", "NeverCountOn"],
            required: ["Body", "Resource"],
            principal: ["Body", "Resource", "FailureThreshold", "BreakDuration", .. State])).Dispose();

    [Fact]
    public async Task GetCircuitStateReturnsTwoResults() =>
        (await Verify<GetCircuitStateViewModel>(new GetCircuitState { Resource = "api", State = Output<CircuitState>("state"), RetryAfter = Output<TimeSpan>("time") },
            "Get Circuit State", ["Resource", .. State, "State", "RetryAfter"], required: ["Resource"], principal: ["Resource", .. State])).Dispose();

    [Fact]
    public async Task ResetCircuitReportsTheResult() =>
        (await Verify<ResetCircuitViewModel>(new ResetCircuit { Resource = "api", WasOpen = Output<bool>("open") },
            "Reset Circuit", ["Resource", .. State, "WasOpen"], required: ["Resource"], principal: ["Resource", .. State])).Dispose();

    private static Task<TModel> VerifyStep<TModel>(StepActivity activity, string title, params string[] own) where TModel : StepViewModel
    {
        (activity.Key, activity.ConnectionString) = ("INV-1/post", Make.Connected);
        return Verify<TModel>(activity, title, [.. Key, "Provider", "ConnectionString", .. own],
            required: ["Key", "ConnectionString"], principal: [.. Key, "Provider", "ConnectionString"]);
    }

    private static OutArgument<T> Output<T>(string name) => new(new Variable<T>(name));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Coordination.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Coordination", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties().Where(property => property.DeclaringType!.Assembly == type.Assembly).ToList();
        Assert.Equal(order.Order(), fields.Select(field => field.Name).Order());
        await model.InitializeAsync([.. fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name,
            Value = field.GetValue(activity),
            IsVisible = true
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
            // Validation asks for the same inputs. A missing body has its own error.
            if (field.PropertyType.IsSubclassOf(typeof(Argument)))
                Assert.Equal(control.IsRequired, field.IsDefined(typeof(RequiredArgumentAttribute)));
        }
        return model;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
