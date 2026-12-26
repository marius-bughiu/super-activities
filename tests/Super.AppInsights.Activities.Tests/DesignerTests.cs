using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Security;
using Super.Activities;
using Super.Activities.ViewModels;
using Super.AppInsights.Activities.ViewModels;
using Super.Extensions;
using Super.Extensions.ViewModels;
using Super.Json.Activities;
using Super.Json.Activities.ViewModels;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task ValidateJsonSchemaBindsQueueDataAndTypedValidationOutputs()
    {
        var activity = new ValidateJsonSchema
        {
            Data = new InArgument<object>(_ => new Dictionary<string, object>()),
            Schema = new InArgument<string>("{}"),
            ThrowOnInvalid = new InArgument<bool>(true),
            IsValid = new OutArgument<bool>(new Variable<bool>("valid")),
            Errors = new OutArgument<JsonValidationError[]>(new Variable<JsonValidationError[]>("errors"))
        };
        using var model = Assert.IsType<ValidateJsonSchemaViewModel>(CreateDesigner(typeof(ValidateJsonSchema)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Data), Value = activity.Data, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Schema), Value = activity.Schema, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.ThrowOnInvalid), Value = activity.ThrowOnInvalid, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.IsValid), Value = activity.IsValid, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Errors), Value = activity.Errors, IsVisible = true }
        ]);

        Assert.True(model.Data.IsRequired);
        Assert.True(model.Data.IsPrincipal);
        Assert.True(model.Data.SupportsExpressions);
        Assert.Same(activity.Data, model.Data.Value);
        Assert.True(model.Schema.IsRequired);
        Assert.True(model.Schema.IsPrincipal);
        Assert.Same(activity.Schema, model.Schema.Value);
        Assert.False(model.ThrowOnInvalid.IsRequired);
        Assert.Same(activity.ThrowOnInvalid, model.ThrowOnInvalid.Value);
        Assert.False(model.IsValid.IsRequired);
        Assert.Same(activity.IsValid, model.IsValid.Value);
        Assert.False(model.Errors.IsRequired);
        Assert.Same(activity.Errors, model.Errors.Value);
    }

    [Fact]
    public async Task QueryJsonDesignerOffersBothLanguagesAndTypedOutputs()
    {
        var query = new QueryJson<string>
        {
            Document = new InArgument<object>(_ => "{}"),
            Query = "$.id",
            Values = new OutArgument<string[]>(new Variable<string[]>("ids"))
        };
        // The registration supplies the type argument.
        using var model = Assert.IsType<QueryJsonViewModel<string>>(CreateDesigner(typeof(QueryJson<>)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(query.Document), Value = query.Document, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(query.Query), Value = query.Query, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(query.Language), Value = query.Language, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(query.Values), Value = query.Values, IsVisible = true }
        ]);
        Assert.All(new DesignProperty[] { model.Document, model.Query }, property =>
        {
            Assert.True(property.IsRequired);
            Assert.True(property.IsPrincipal);
        });
        Assert.Same(query.Document, model.Document.Value);
        Assert.Same(query.Values, model.Values.Value);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Language.Widget.Type);
        Assert.Equal(["JSONPath", "JMESPath"], model.Language.DataSource.Items.Select(x => x.Label));
        model.Language.Value = JsonQueryLanguage.JmesPath;
        Assert.Contains(nameof(query.Language), (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task ReadJsonLinesDesignerShowsTheBodyWithItsRecordsArgument()
    {
        var scope = new ReadJsonLines { FilePath = "export.jsonl" };
        using var model = Assert.IsType<ReadJsonLinesViewModel>(CreateDesigner(typeof(ReadJsonLines)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(scope.Body), Value = scope.Body, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.FilePath), Value = scope.FilePath, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.BatchSize), Value = scope.BatchSize, IsVisible = true }
        ]);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.True(model.Body.IsPrincipal);
        Assert.Same(scope.Body, model.Body.Value);
        Assert.Equal("records", model.Body.Value.Argument.Name);
        Assert.Same(scope.FilePath, model.FilePath.Value);
        Assert.Same(scope.BatchSize, model.BatchSize.Value);
    }

    [Fact]
    public async Task RetryDesignerBindsBothActionsConditionAndStrategy()
    {
        var scope = new RetryWithBackoff
        {
            Body = new ActivityAction { Handler = new Sequence() },
            BeforeRetry = new ActivityAction { Handler = new Sequence() },
            Condition = new System.Activities.Expressions.Literal<bool>(true)
        };
        using var model = Assert.IsType<RetryWithBackoffViewModel>(CreateDesigner(typeof(RetryWithBackoff)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(scope.Body), Value = scope.Body, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.BeforeRetry), Value = scope.BeforeRetry, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Condition), Value = scope.Condition, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Strategy), Value = scope.Strategy, IsVisible = true }
        ]);
        Assert.True(model.Body.IsRequired);
        Assert.Same(scope.Body, model.Body.Value);
        Assert.False(model.BeforeRetry.IsRequired);
        Assert.Same(scope.BeforeRetry, model.BeforeRetry.Value);
        Assert.Same(scope.Condition, model.Condition.Value);
        Assert.True(model.Condition.SupportsExpressions);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Strategy.Widget.Type);
        Assert.Equal(["Fixed", "Exponential", "Decorrelated jitter"], model.Strategy.DataSource.Items.Select(x => x.Label));
        model.Strategy.Value = BackoffStrategy.DecorrelatedJitter;
        Assert.Contains(nameof(scope.Strategy), (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task PollDesignerBindsTheBodyAndTheTypedValueConditionAndResult()
    {
        var status = new Variable<string>("status");
        var scope = new PollUntil<string>
        {
            Body = new ActivityAction { Handler = new Sequence() },
            Value = new System.Activities.Expressions.Literal<string>("Running"),
            Condition = new System.Activities.Expressions.Literal<bool>(true),
            Result = status
        };
        // The registration supplies the type argument.
        using var model = Assert.IsType<PollUntilViewModel<string>>(CreateDesigner(typeof(PollUntil<>)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(scope.Body), Value = scope.Body, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Value), Value = scope.Value, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Condition), Value = scope.Condition, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Strategy), Value = scope.Strategy, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Result), Value = scope.Result, IsVisible = true }
        ]);
        Assert.All(new DesignProperty[] { model.Body, model.Value, model.Condition }, property =>
        {
            Assert.True(property.IsRequired);
            Assert.True(property.IsPrincipal);
        });
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.Same(scope.Body, model.Body.Value);
        Assert.Same(scope.Value, model.Value.Value);
        Assert.True(model.Value.SupportsExpressions);
        Assert.Same(scope.Condition, model.Condition.Value);
        Assert.True(model.Condition.SupportsExpressions);
        Assert.Same(scope.Result, model.Result.Value);
        Assert.Equal(["Fixed", "Exponential", "Decorrelated jitter"], model.Strategy.DataSource.Items.Select(x => x.Label));
        model.Strategy.Value = BackoffStrategy.Fixed;
        Assert.Contains(nameof(scope.Strategy), (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task ValidateArgumentsEditsItsRulesInATable()
    {
        var errors = new Variable<DataValidationError[]>("errors");
        var activity = new ValidateArguments { Rules = new() { ["amount"] = "number" }, Errors = errors };
        using var model = Assert.IsType<ValidateArgumentsViewModel>(CreateDesigner(typeof(ValidateArguments)));
        await model.InitializeAsync(Values(activity));
        AssertRuleTable(model.Rules, activity.Rules, "Argument or variable");
        Assert.Same(activity.Culture, model.Culture.Value);
        Assert.Same(activity.ThrowOnInvalid, model.ThrowOnInvalid.Value);
        Assert.Same(activity.IncludeRejectedValues, model.IncludeRejectedValues.Value);
        Assert.Same(activity.IsValid, model.IsValid.Value);
        Assert.Same(activity.Errors, model.Errors.Value);

        model.Rules.Value = new() { ["amount"] = "number ..10", ["due"] = new InArgument<string>(_ => "required; date") };
        Assert.Contains(nameof(activity.Rules), (await model.AcceptChangesAsync()).ChangedPropertyNames);
        activity.Rules = model.Rules.Value;
        var error = Assert.Throws<DataValidationException>(() => WorkflowInvoker.Invoke(new Sequence
        {
            Variables = { new Variable<int>("amount", 11), new Variable<string>("due", "2026-12-31"), errors },
            Activities = { activity }
        }));
        Assert.Equal("The value must be at most 10.", Assert.Single(error.Errors).Message);
    }

    [Fact]
    public async Task ValidateDataTableBindsTheTableItsRulesAndTheSeparatedRows()
    {
        var table = new DataTable { Columns = { "Amount" }, Rows = { "5", "eleven" } };
        var (valid, invalid) = (new Variable<DataTable>("valid"), new Variable<DataTable>("invalid"));
        var activity = new ValidateDataTable
        {
            DataTable = new InArgument<DataTable>(_ => table),
            Rules = new() { ["Amount"] = "optional" },
            ValidRows = valid,
            ErrorRows = invalid
        };
        using var model = Assert.IsType<ValidateDataTableViewModel>(CreateDesigner(typeof(ValidateDataTable)));
        await model.InitializeAsync(Values(activity));
        Assert.True(model.DataTable.IsRequired);
        Assert.True(model.DataTable.IsPrincipal);
        Assert.Same(activity.DataTable, model.DataTable.Value);
        AssertRuleTable(model.Rules, activity.Rules, "Column");
        Assert.Same(activity.AllowExtraColumns, model.AllowExtraColumns.Value);
        Assert.Same(activity.Culture, model.Culture.Value);
        Assert.Same(activity.ThrowOnInvalid, model.ThrowOnInvalid.Value);
        Assert.Same(activity.IncludeRejectedValues, model.IncludeRejectedValues.Value);
        Assert.Same(activity.IsValid, model.IsValid.Value);
        Assert.Same(activity.Errors, model.Errors.Value);
        Assert.Same(activity.ValidRows, model.ValidRows.Value);
        Assert.Same(activity.ErrorRows, model.ErrorRows.Value);

        model.Rules.Value = new() { ["Amount"] = "number ..10" };
        Assert.Contains(nameof(activity.Rules), (await model.AcceptChangesAsync()).ChangedPropertyNames);
        activity.Rules = model.Rules.Value;
        var error = Assert.Throws<DataValidationException>(() =>
            WorkflowInvoker.Invoke(new Sequence { Variables = { valid, invalid }, Activities = { activity } }));
        Assert.Equal(new DataValidationError("Amount", 2, "number", "The value must be a number."), Assert.Single(error.Errors));
    }

    [Fact]
    public async Task RenderTemplateBindsTheTemplateAndItsData()
    {
        var data = new Dictionary<string, string> { ["Name"] = "<Ada>" };
        var activity = new RenderTemplate { Template = "{{Name}}", Data = new InArgument<object>(_ => data) };
        using var model = Assert.IsType<RenderTemplateViewModel>(CreateDesigner(typeof(RenderTemplate)));
        await model.InitializeAsync(Values(activity));
        Assert.Same(activity.Template, model.Template.Value);
        AssertPrincipal(model.Template, model.Data);
        AssertRenderer((activity.Data, activity.Culture, activity.EncodeHtml, activity.Strict, activity.Result),
            (model.Data, model.Culture, model.EncodeHtml, model.Strict, model.Result));

        model.Template.Value = "[{{Name}}]";
        Assert.Contains(nameof(activity.Template), (await model.AcceptChangesAsync()).ChangedPropertyNames);
        activity.Template = model.Template.Value;
        Assert.Equal("[&lt;Ada&gt;]", WorkflowInvoker.Invoke(activity)["Result"]);
    }

    [Fact]
    public async Task RenderTemplateFileBindsThePathAndTheData()
    {
        var activity = new RenderTemplateFile { TemplateFile = "Templates/mail.html", Data = new InArgument<object>(_ => new object()) };
        using var model = Assert.IsType<RenderTemplateFileViewModel>(CreateDesigner(typeof(RenderTemplateFile)));
        await model.InitializeAsync(Values(activity));
        Assert.Same(activity.TemplateFile, model.TemplateFile.Value);
        AssertPrincipal(model.TemplateFile, model.Data);
        AssertRenderer((activity.Data, activity.Culture, activity.EncodeHtml, activity.Strict, activity.Result),
            (model.Data, model.Culture, model.EncodeHtml, model.Strict, model.Result));
    }

    [Fact]
    public async Task ValidateTemplateOffersTextAndFile()
    {
        var activity = new ValidateTemplate { Template = "{{Name}}", Errors = new Variable<TemplateError[]>("errors") };
        using var model = Assert.IsType<ValidateTemplateViewModel>(CreateDesigner(typeof(ValidateTemplate)));
        await model.InitializeAsync(Values(activity));
        Assert.All(new DesignProperty[] { model.Template, model.TemplateFile }, property => Assert.Equal((true, false), (property.IsPrincipal, property.IsRequired)));
        Assert.Same(activity.Template, model.Template.Value);
        Assert.Same(activity.TemplateFile, model.TemplateFile.Value);
        Assert.Same(activity.IsValid, model.IsValid.Value);
        Assert.Same(activity.Errors, model.Errors.Value);
    }

    private static void AssertPrincipal(params DesignProperty[] properties) =>
        Assert.All(properties, property => Assert.Equal((true, true), (property.IsPrincipal, property.IsRequired)));

    private static void AssertRenderer(
        (InArgument<object> Data, InArgument<string> Culture, InArgument<bool> EncodeHtml, InArgument<bool> Strict, OutArgument<string> Result) activity,
        (DesignInArgument<object> Data, DesignInArgument<string> Culture, DesignInArgument<bool> EncodeHtml, DesignInArgument<bool> Strict, DesignOutArgument<string> Result) model)
    {
        Assert.Same(activity.Data, model.Data.Value);
        Assert.Same(activity.Culture, model.Culture.Value);
        Assert.Same(activity.EncodeHtml, model.EncodeHtml.Value);
        Assert.Same(activity.Strict, model.Strict.Value);
        Assert.Same(activity.Result, model.Result.Value);
    }

    private static DisplayPropertyValue[] Values(Activity activity) =>
    [
        .. activity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(property => new DisplayPropertyValue { Name = property.Name, Value = property.GetValue(activity), IsVisible = true })
    ];

    private static void AssertRuleTable(DesignProperty<Dictionary<string, InArgument<string>>> table, Dictionary<string, InArgument<string>> rules, string nameTitle)
    {
        Assert.Same(rules, table.Value);
        Assert.True(table.IsRequired);
        Assert.True(table.IsPrincipal);
        Assert.True(table.IsCollection);
        Assert.Equal(ViewModelWidgetType.Dictionary, table.Widget.Type);
        Assert.Equal("Rules", table.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.WindowTitle]);
        Assert.Equal(nameTitle, table.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle]);
        Assert.Equal("Rules", table.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.ColumnValueTitle]);
        Assert.Equal("required; number 0..100", table.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.ColumnValueHint]);
    }

    [Fact]
    public async Task SuperScopeDesignerBindsTheDirectChildrenAsOneOrderedContainer()
    {
        var first = new WriteLine { Text = "First" };
        var nested = new SuperScope { Activities = { new WriteLine { Text = "Nested" } } };
        var scope = new SuperScope { Activities = { first, nested } };
        using var model = Assert.IsType<SuperScopeViewModel>(CreateDesigner(typeof(SuperScope)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(scope.Activities), Value = scope.Activities, IsVisible = true }
        ]);

        var children = model.Activities;
        Assert.Equal(typeof(Collection<Activity>), children.PropertyType);
        Assert.Equal(ViewModelWidgetType.Container, children.Widget.Type);
        Assert.True(children.IsPrincipal);
        Assert.True(children.IsCollection);
        Assert.False(children.IsRequired);
        Assert.Contains("direct child", children.Tooltip);
        Assert.Same(scope.Activities, children.Value);
        Assert.Collection(children.Value, item => Assert.Same(first, item), item => Assert.Same(nested, item));
    }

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
    public async Task GetSuperStatusBindsAnOptionalTypedOutput()
    {
        var activity = new GetSuperStatus { Status = new OutArgument<SuperStatus>(new Variable<SuperStatus>("status")) };
        using var model = Assert.IsType<GetSuperStatusViewModel>(CreateDesigner(typeof(GetSuperStatus)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Status), Value = activity.Status, IsVisible = true }
        ]);

        var output = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(activity.Status));
        Assert.False(output.IsRequired);
        Assert.True(output.IsPrincipal);
        Assert.Equal(typeof(OutArgument<SuperStatus>), model.Status.PropertyType);
        Assert.Equal("Status", output.DisplayName);
        Assert.Contains("SuperStatus", output.Tooltip);
        Assert.Same(activity.Status, output.Value);
    }

    [Fact]
    public async Task InjectTraceContextBindsItsDictionaryAndOptions()
    {
        var activity = new InjectTraceContext
        {
            Target = new InArgument<System.Collections.IDictionary>(_ => new Dictionary<string, object>()),
            Keys = TraceContextKeys.JobArguments, Overwrite = true,
        };
        using var model = Assert.IsType<InjectTraceContextViewModel>(CreateDesigner(typeof(InjectTraceContext)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Target), Value = activity.Target, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Keys), Value = activity.Keys, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Overwrite), Value = activity.Overwrite, IsVisible = true },
        ]);

        var properties = (await model.GetBrowsablePropertiesAsync()).ToDictionary(property => property.Name);
        Assert.True(properties[nameof(activity.Target)].IsRequired);
        Assert.Same(activity.Target, properties[nameof(activity.Target)].Value);
        Assert.Equal((TraceContextKeys.JobArguments, true), (model.Keys.Value, model.Overwrite.Value));
        Assert.Equal(["Message", "Job arguments"], model.Keys.DataSource!.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task CheckSuperConnectionsBindsAnOptionalTypedOutput()
    {
        var activity = new CheckSuperConnections { Status = new OutArgument<SuperStatus>(new Variable<SuperStatus>("status")) };
        using var model = Assert.IsType<CheckSuperConnectionsViewModel>(CreateDesigner(typeof(CheckSuperConnections)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Status), Value = activity.Status, IsVisible = true }
        ]);

        var output = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(activity.Status));
        Assert.False(output.IsRequired);
        Assert.True(output.IsPrincipal);
        Assert.Equal(typeof(OutArgument<SuperStatus>), model.Status.PropertyType);
        Assert.Equal("Status", output.DisplayName);
        Assert.Contains("SuperStatus", output.Tooltip);
        Assert.Same(activity.Status, output.Value);
    }

    [Fact]
    public async Task SuperInitializeExposesItsInformationNote()
    {
        using var model = CreateDesigner(typeof(SuperInitialize));
        await model.InitializeAsync([]);

        var note = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == "Note");
        Assert.True(note.IsVisible);
        Assert.Equal(TextBlockWidgetLevel.Info, Assert.IsType<TextBlockWidget>(note.Widget).Level);
        var text = Assert.IsType<string>(note.Value);
        Assert.Contains("first in each entry point", text);
        Assert.Contains("visible to extensions", text);
        Assert.DoesNotContain(SuperInitialize.MagicLabel, text);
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
    public async Task SuperInitializeAcceptsOptionalConfigurationAndCredentialExpressions()
    {
        var activity = new SuperInitialize
        {
            Configuration = new InArgument<Dictionary<string, string>>(_ => new Dictionary<string, string>()),
            Credentials = new InArgument<Dictionary<string, SecureString>>(_ => new Dictionary<string, SecureString>())
        };
        using var model = Assert.IsType<SuperInitializeViewModel>(CreateDesigner(typeof(SuperInitialize)));
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(activity.Configuration), Value = activity.Configuration, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(activity.Credentials), Value = activity.Credentials, IsVisible = true }
        ]);
        var properties = await model.GetBrowsablePropertiesAsync();
        foreach (var name in new[] { nameof(activity.Configuration), nameof(activity.Credentials) })
        {
            var input = Assert.Single(properties, property => property.Name == name);
            Assert.False(input.IsRequired);
            Assert.True(input.SupportsExpressions);
            Assert.Equal(name, input.DisplayName);
            Assert.Contains("setting or asset name", input.Tooltip);
        }
        Assert.Same(activity.Configuration, model.Configuration.Value);
        Assert.Same(activity.Credentials, model.Credentials.Value);
        Assert.Contains("SecureString", model.Credentials.Tooltip);
    }

    [Fact]
    public async Task SuperInitializeBindsMultipleEventCategoriesAsOneLiteral()
    {
        var activity = new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle | WorkflowEvents.Faults };
        using var model = Assert.IsType<SuperInitializeViewModel>(CreateDesigner(typeof(SuperInitialize)));
        await model.InitializeAsync([
            new DisplayPropertyValue
            {
                Name = nameof(SuperInitialize.AdditionalEvents), Value = activity.AdditionalEvents, IsVisible = true
            }
        ]);
        var events = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(SuperInitialize.AdditionalEvents));
        Assert.Equal("Additional events", events.DisplayName);
        Assert.Contains("before the first activity", events.Tooltip);
        Assert.False(events.SupportsExpressions);
        Assert.False(events.IsRequired);
        Assert.Equal(ViewModelWidgetType.MultiSelect, events.Widget.Type);
        var source = events.DataSource;
        Assert.True(source.IsMultipleChoice);
        Assert.Equal(["Run lifecycle", "Activity faults"], source.CurrentSelection(events.Value).Select(x => x.Label));

        model.AdditionalEvents.Value = Assert.IsType<WorkflowEvents>(source.FindMultipleSelection(["Hierarchy", "Bookmarks"]));
        Assert.Contains(nameof(SuperInitialize.AdditionalEvents), (await model.AcceptChangesAsync()).ChangedPropertyNames);
        activity.AdditionalEvents = Assert.IsType<WorkflowEvents>(events.Value);
        Assert.Equal(WorkflowEvents.Hierarchy | WorkflowEvents.Bookmarks, activity.AdditionalEvents);

        Assert.Equal(5, source.Items.Count);
        Assert.Equal(WorkflowEvents.All, source.FindMultipleSelection(source.Items.Select(item => item.Id).ToArray()));
        ((DesignProperty)model.AdditionalEvents).Value = source.FindMultipleSelection([]);
        Assert.Equal(WorkflowEvents.None, model.AdditionalEvents.Value);
        Assert.Equal(new SuperInitialize().AdditionalEvents, model.AdditionalEvents.Value);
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

    [Fact]
    public async Task TrackEventBindsDictionaryRowsAndSendsTheirEvaluatedValues()
    {
        var activity = new TrackEvent { EventName = "Invoice processed" };
        using var model = Assert.IsType<TrackEventViewModel>(CreateDesigner(typeof(TrackEvent)));
        await model.InitializeAsync([
            new DisplayPropertyValue
            {
                Name = nameof(TrackEvent.EventProperties), Value = activity.EventProperties, IsVisible = true
            }
        ]);

        var grid = Assert.Single(await model.GetBrowsablePropertiesAsync(), p => p.Name == nameof(TrackEvent.EventProperties));
        Assert.Equal("Event Properties", grid.DisplayName);
        Assert.True(grid.IsPrincipal);
        Assert.True(grid.IsCollection);
        Assert.False(grid.IsRequired);
        Assert.Same(activity.EventProperties, grid.Value);
        Assert.Equal(ViewModelWidgetType.Dictionary, grid.Widget.Type);
        Assert.Equal("Key", grid.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle]);
        Assert.Equal("Value", grid.Widget.Metadata[WidgetMetadataConstants.DictionaryCt.ColumnValueTitle]);

        // A dimension can share the name of an activity input without duplicating a WF argument.
        var invoices = new Variable<int>("invoices", 6);
        model.EventProperties.Value = new()
        {
            [nameof(TrackEvent.EventName)] = new InArgument<string>("Batch"),
            ["Quantity"] = new InArgument<int>(context => invoices.Get(context) + 1)
        };
        var changes = await model.AcceptChangesAsync();
        Assert.Contains(nameof(TrackEvent.EventProperties), changes.ChangedPropertyNames);
        activity.EventProperties = Assert.IsType<Dictionary<string, InArgument>>(grid.Value);

        using var host = new TelemetryHost();
        host.Run(new Sequence { Variables = { invoices }, Activities = { activity } });
        var sent = Assert.Single(host.Sink.Sent, e => e.Name == "Invoice processed");
        Assert.Equal("Batch", sent.Properties["EventName"]);
        Assert.Equal("7", sent.Properties["Quantity"]);
    }

    // Follow the designer registration in the embedded metadata, including the constructor Studio calls.
    private static DesignPropertiesViewModel CreateDesigner(Type activity)
    {
        var entry = Assert.Single(ActivityMetadata.Read(activity.Assembly), r => r.FullName == activity.FullName);
        return entry.CreateDesigner(activity.Assembly);
    }
}
