using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.Config.Activities.Flags;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class FeatureFlagTests : IDisposable
{
    private const string Variable = "SUPER_CONFIG_FEATURE_FLAGS";
    private const string Private = "private-flag-canary";
    private const string On = """{"flags":{"dark-launch":{"state":"ENABLED","variants":{"on":true,"off":false},"defaultVariant":"on"}}}""";
    private static readonly string Off = On.Replace("\"defaultVariant\":\"on\"", "\"defaultVariant\":\"off\"");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly string? _before = Environment.GetEnvironmentVariable(Variable);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private readonly RecordingExecutorRuntime _robot = (RecordingExecutorRuntime)(object)DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();

    public FeatureFlagTests() => Environment.SetEnvironmentVariable(Variable, null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, _before);
        _folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData(FlagValueType.String, "\"fast\"", "slow", "StringValue", "fast")]
    [InlineData(FlagValueType.Json, """{"limit":3}""", "null", "JsonValue", """{"limit":3}""")]
    [InlineData(FlagValueType.Boolean, "true", null, "BooleanValue", true)]
    public void EachTypeHasItsOwnOutput(FlagValueType type, string value, string? fallback, string output, object expected)
    {
        var result = Invoke(new GetFeatureFlag { Key = "flag", ValueType = type, DefaultValue = Text(fallback), Flags = Text(Value(value)) });
        Assert.Equal(expected, result[output]);
        Assert.Equal(("one", "STATIC", "Input"), (result["Variant"], result["Reason"], result["Source"]));
    }

    [Fact]
    public void ANumberKeepsItsDecimals()
    {
        var result = Invoke(new GetFeatureFlag { Key = "flag", ValueType = FlagValueType.Number, DefaultValue = "1", Flags = Text(Value("0.10")) });
        Assert.Equal(0.10m, result["NumberValue"]);
        result = Invoke(new GetFeatureFlag { Key = "other", ValueType = FlagValueType.Number, DefaultValue = "1.5", Flags = Text(Value("2")) });
        Assert.Equal(1.5m, result["NumberValue"]);
    }

    [Theory]
    [InlineData(FlagValueType.Boolean, "yes")]
    [InlineData(FlagValueType.Number, "1,5x")]
    [InlineData(FlagValueType.Number, null)]
    [InlineData(FlagValueType.String, null)]
    [InlineData(FlagValueType.Json, "{")]
    public void AWrongDefaultValueFailsEvenIfTheFlagWorks(FlagValueType type, string? text) =>
        Assert.Contains("default value", Assert.Throws<InvalidOperationException>(() =>
            Invoke(new GetFeatureFlag { Key = "dark-launch", ValueType = type, DefaultValue = Text(text), Flags = Text(On) })).Message);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ABlankBooleanDefaultValueMeansFalse(string text)
    {
        Assert.Equal("on", Invoke(new GetFeatureFlag { Key = "dark-launch", DefaultValue = Text(text), Flags = Text(On) })["Variant"]);
        var result = Invoke(new GetFeatureFlag { Key = "missing", DefaultValue = Text(text), Flags = Text(On) });
        Assert.Equal((false, "ERROR"), (result["BooleanValue"], result["Reason"]));
    }

    [Fact]
    public void ABlankKeyFails() =>
        Assert.Throws<InvalidOperationException>(() => Invoke(new GetFeatureFlag { Key = " ", Flags = Text(On) }));

    [Theory]
    [InlineData("")]
    [InlineData("{ " + Private)]
    [InlineData("C:/missing/" + Private + ".json")]
    [InlineData("https://flags.example/" + Private)]
    [InlineData("asset:" + Private)]
    [InlineData("asset:")]
    public void ABrokenSourceGivesTheDefaultValueAndOneWarning(string source)
    {
        Environment.SetEnvironmentVariable(Variable, source);
        var result = Invoke(new GetFeatureFlag { Key = "flag", DefaultValue = "true" },
            new GetFeatureFlag { Key = "flag", DefaultValue = "true" }, new GetFeatureFlag { Key = "other" });
        Assert.Equal((false, null, "ERROR", "Default"), (result["BooleanValue"], result["Variant"], result["Reason"], result["Source"]));
        Assert.Single(Log("SUPER-D060"));
        Assert.Empty(Log("SUPER-D061"));
        Assert.Equal(2, Log("SUPER-D062").Length);
        Assert.DoesNotContain(_robot.Messages, message => message.Contains(Private, StringComparison.Ordinal));
        Assert.True((bool)Invoke(new GetFeatureFlag { Key = "flag", DefaultValue = "true" })["BooleanValue"]);
        Assert.True((bool)Invoke(new IfFeatureEnabled { Key = "flag", DefaultValue = true })["Enabled"]);
    }

    [Theory]
    [InlineData("missing", "no flag")]
    [InlineData("text", "type Boolean")]
    [InlineData("broken", "operator")]
    [InlineData("unknown", "does not exist")]
    public void ABrokenFlagGivesTheDefaultValueAndAWarning(string key, string reason)
    {
        const string flags = """
            {"flags":{"text":{"state":"ENABLED","variants":{"a":"private-flag-canary"},"defaultVariant":"a"},
            "broken":{"state":"ENABLED","variants":{"a":true},"targeting":{"private-flag-canary":[]}},
            "unknown":{"state":"ENABLED","variants":{"a":true},"targeting":{"cat":["private-flag-canary"]}}}}
            """;
        var step = new GetFeatureFlag { Key = key, DefaultValue = "true", Flags = Text(flags) };
        var result = Invoke(step);
        Assert.Equal((true, null, "ERROR", "Default"), (result["BooleanValue"], result["Variant"], result["Reason"], result["Source"]));
        Assert.Contains(reason, Assert.Single(Log("SUPER-D061")));
        Assert.Empty(Log("SUPER-D062"));
        Assert.DoesNotContain(_robot.Messages, message => message.Contains(Private, StringComparison.Ordinal));
    }

    // Half of an emoji is valid JSON, but .NET cannot read it as text. The error comes when the flag is used.
    [Theory]
    [InlineData("""{"a":"Hi \ud83d"},"defaultVariant":"a"}""", FlagValueType.String)]
    [InlineData("""{"a":true,"\ud83d":false},"defaultVariant":"a"}""", FlagValueType.Boolean)]
    [InlineData("""{"a":true},"defaultVariant":"\ud83d"}""", FlagValueType.Boolean)]
    [InlineData("""{"a":true},"targeting":{"\ud83d":[]}}""", FlagValueType.Boolean)]
    [InlineData("""{"a":true},"targeting":{"if":[{"==":["\ud83d",{"var":"jobId"}]},"a"]}}""", FlagValueType.Boolean)]
    public void HalfAnEmojiInAFlagDoesNotStopTheJob(string rest, FlagValueType type)
    {
        string flags = """{"flags":{"flag":{"state":"ENABLED","variants":""" + rest + "}}";
        var result = Invoke(new GetFeatureFlag { Key = "flag", ValueType = type, DefaultValue = "true", Flags = Text(flags) });
        Assert.Equal((null, "ERROR", "Default"), (result["Variant"], result["Reason"], result["Source"]));
        Assert.Equal(type == FlagValueType.String ? "true" : true, result[type + "Value"]);
        Assert.Contains("could not be read", Assert.Single(Log("SUPER-D061")));
        Assert.DoesNotContain(_robot.Messages, message => message.Contains("UTF-16", StringComparison.Ordinal));
        result = Invoke(new IfFeatureEnabled { Key = "flag", DefaultValue = true, Flags = Text(flags) });
        Assert.Equal((true, "ERROR"), (result["Enabled"], result["Reason"]));
    }

    [Fact]
    public void HalfAnEmojiInTheNameOfAFlagIsAProblemOfTheDefinitions()
    {
        const string escaped = """{"flags":{"\ud83d":{}}}""";
        foreach (string flags in new[] { escaped, escaped.Replace("\\ud83d", ((char)0xD83D).ToString()) })
            Assert.Equal("ERROR", Invoke(new GetFeatureFlag { Key = "flag", Flags = Text(flags) })["Reason"]);
        Assert.Equal(2, Log("SUPER-D060").Count(message => message.Contains("not valid JSON", StringComparison.Ordinal)));
    }

    [Fact]
    public void ADisabledFlagAndAFlagWithoutDefaultVariantUseTheDefaultValueWithoutAWarning()
    {
        var result = Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(On.Replace("ENABLED", "DISABLED")) });
        Assert.Equal((false, null, "DISABLED", "Default"), (result["BooleanValue"], result["Variant"], result["Reason"], result["Source"]));
        result = Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(On.Replace(",\"defaultVariant\":\"on\"", "")) });
        Assert.Equal((false, null, "DEFAULT", "Default"), (result["BooleanValue"], result["Variant"], result["Reason"], result["Source"]));
        Assert.All(_robot.Entries, entry => Assert.Equal(System.Diagnostics.TraceEventType.Information, entry.Level));
    }

    [Fact]
    public void TheEnvironmentWinsOverTheProjectAndTheLogNamesTheVariantAndTheSource()
    {
        _robot.Settings = new Settings(Off);
        var result = Invoke(new GetFeatureFlag { Key = "dark-launch" });
        Assert.Equal((false, "off", "Project"), (result["BooleanValue"], result["Variant"], result["Source"]));

        Environment.SetEnvironmentVariable(Variable, On);
        result = Invoke(new GetFeatureFlag { Key = "dark-launch" }, new GetFeatureFlag { Key = "dark-launch" });
        Assert.Equal((true, "on", "Environment"), (result["BooleanValue"], result["Variant"], result["Source"]));
        Assert.Equal(2, Log("SUPER-D062").Length);
        Assert.Contains("dark-launch has the variant on. reason=STATIC source=Environment", Log("SUPER-D062")[1]);

        // The input of a step stands above the setting.
        Assert.False((bool)Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(Off) })["BooleanValue"]);
    }

    [Fact]
    public void AnAssetFromLoadConfigurationSuppliesTheFlagsAndTheEnvironmentName()
    {
        const string flags = """
            {"flags":{"dark-launch":{"state":"ENABLED","variants":{"on":true,"off":false},"defaultVariant":"off",
            "targeting":{"if":[{"==":[{"var":"environment"},"Test"]},"on"]}}}}
            """;
        File.WriteAllText(Path.Combine(_folder.FullName, "config.json"), """{"Super.Config.FeatureFlags":"asset:Flags"}""");
        File.WriteAllText(Path.Combine(_folder.FullName, "config.Test.json"), "{}");
        var assets = new Dictionary<string, string> { ["Flags"] = flags };
        LoadConfiguration Load(string environment) => new()
        {
            File = Path.Combine(_folder.FullName, "config.json"), EnvironmentName = environment,
            Assets = new InArgument<Dictionary<string, string>>(_ => assets)
        };
        var result = Invoke(Load("Test"), new GetFeatureFlag { Key = "dark-launch" });
        Assert.Equal((true, "TARGETING_MATCH", "Asset"), (result["BooleanValue"], result["Reason"], result["Source"]));
        File.WriteAllText(Path.Combine(_folder.FullName, "config.Prod.json"), "{}");
        result = Invoke(Load("Prod"), new GetFeatureFlag { Key = "dark-launch" });
        Assert.Equal((false, "DEFAULT", "Asset"), (result["BooleanValue"], result["Reason"], result["Source"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFileCountsForTheWholeWorkflowUntilAStepRefreshesIt(bool setting)
    {
        string path = Path.Combine(_folder.FullName, "flags.json");
        File.WriteAllText(path, On);
        if (setting) Environment.SetEnvironmentVariable(Variable, path);
        GetFeatureFlag Read(bool refresh) => new() { Key = "dark-launch", Flags = Text(setting ? null : path), Refresh = refresh };
        void Change() => File.WriteAllText(path, Off);
        Assert.Equal("on", Invoke(Read(false), new Do(Change), Read(false))["Variant"]);
        Assert.Equal("off", Invoke(Read(false))["Variant"]);
        File.WriteAllText(path, On);
        Assert.Equal("off", Invoke(Read(false), new Do(Change), Read(true), Read(false))["Variant"]);
        // A refresh that fails does not keep an old version, and a later one recovers.
        Assert.Equal("ERROR", Invoke(Read(false), new Do(() => File.Delete(path)), Read(true))["Reason"]);
        Assert.Equal("off", Invoke(Read(false), new Do(Change), Read(true))["Variant"]);
    }

    [Fact]
    public void AFileAboveTheLimitIsNotReadBecauseItsFlagsCouldChange()
    {
        string[] paths = [.. Enumerable.Range(0, 17).Select(i => Path.Combine(_folder.FullName, $"flags-{i}.json"))];
        foreach (string path in paths) File.WriteAllText(path, On);
        GetFeatureFlag Read(int index, bool refresh = false) => new() { Key = "dark-launch", Flags = Text(paths[index]), Refresh = refresh };
        Activity[] First() => [.. Enumerable.Range(0, 16).Select(i => Read(i))];
        Assert.Equal("on", Invoke(First())["Variant"]);
        var result = Invoke([.. First(), Read(16)]);
        Assert.Equal((null, "ERROR", "Default"), (result["Variant"], result["Reason"], result["Source"]));
        Assert.Contains("16 files", Assert.Single(Log("SUPER-D060")));
        Assert.Equal("ERROR", Invoke([.. First(), Read(16, refresh: true)])["Reason"]);
        // The known files still work, also with another name.
        var other = new GetFeatureFlag { Key = "dark-launch", Flags = Text(Path.Combine(_folder.FullName, "other", "..", "flags-0.json")) };
        Assert.Equal("on", Invoke([.. First(), other])["Variant"]);
        Assert.Equal("off", Invoke([.. First(), Read(16), new Do(() => File.WriteAllText(paths[0], Off)), Read(0, refresh: true)])["Variant"]);
    }

    [Theory]
    [InlineData("./flags.json")]
    [InlineData(" other/../flags.json ")]
    [InlineData("{folder}/flags.json")]
    [InlineData(null)]
    public void EachNameOfAFileGivesTheSameFlags(string? name)
    {
        // Without a name the setting counts.
        Environment.SetEnvironmentVariable(Variable, "flags.json");
        _robot.JobInformation = Job.Create(_folder.FullName);
        GetFeatureFlag Read(string? flags, bool refresh = false) =>
            new() { Key = "dark-launch", Flags = Text(flags?.Replace("{folder}", _folder.FullName)), Refresh = refresh };
        Do Write(string flags) => new(() => File.WriteAllText(Path.Combine(_folder.FullName, "flags.json"), flags));
        var result = Invoke(Write(On), Read("flags.json"), Write(Off), Read(name));
        Assert.Equal(("on", name is null ? "Environment" : "Input"), (result["Variant"], result["Source"]));
        Assert.Equal("on", Invoke(Write(On), Read(name), Write(Off), Read("flags.json"))["Variant"]);
        Assert.Equal("off", Invoke(Write(On), Read(name), Write(Off), Read("flags.json", refresh: true), Read(name))["Variant"]);
    }

    [Fact]
    public void UpperAndLowerCaseNameAnotherFileOnlyOnLinux()
    {
        _robot.JobInformation = Job.Create(_folder.FullName);
        GetFeatureFlag Read(string flags) => new() { Key = "dark-launch", Flags = Text(flags) };
        Do Write(string name, string flags) => new(() => File.WriteAllText(Path.Combine(_folder.FullName, name), flags));
        // On Windows and macOS the second name changes the first file.
        var result = Invoke(Write("flags.json", On), Read("flags.json"), Write("FLAGS.json", Off), Read("FLAGS.json"));
        Assert.Equal(OperatingSystem.IsLinux() ? "off" : "on", result["Variant"]);
    }

    [Theory]
    [InlineData("flags\0.json", "could not be read")]
    [InlineData("https://flags.example/flags.json", "web address")]
    public void AnInputThatIsNoPathGivesTheDefaultValue(string flags, string reason)
    {
        Assert.Equal("ERROR", Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(flags) })["Reason"]);
        Assert.Contains(reason, Assert.Single(Log("SUPER-D060")));
    }

    [Fact]
    public void ARelativePathKeepsItsFolderIfAStepChangesTheCurrentDirectory()
    {
        // This Robot does not report the project directory.
        File.WriteAllText(Path.Combine(_folder.FullName, "flags.json"), On);
        GetFeatureFlag Read(bool refresh) => new() { Key = "dark-launch", Flags = "flags.json", Refresh = refresh };
        string before = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = _folder.FullName;
            Assert.Equal("on", Invoke(Read(false), new Do(() => Environment.CurrentDirectory = before), Read(false), Read(true))["Variant"]);
            Assert.Empty(Log("SUPER-D060"));
        }
        finally { Environment.CurrentDirectory = before; }
    }

    [Fact]
    public void ARelativePathStartsInTheProjectDirectory()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "flags.json"), On);
        _robot.JobInformation = Job.Create(_folder.FullName);
        Environment.SetEnvironmentVariable(Variable, "flags.json");
        Assert.Equal("on", Invoke(new GetFeatureFlag { Key = "dark-launch" })["Variant"]);
    }

    [Fact]
    public void TheRulesKnowTheProcessAndDivideByTheJob()
    {
        _robot.JobInformation = Job.Create(_folder.FullName);
        string flags = On.Replace("\"defaultVariant\":\"on\"", """
            "defaultVariant":"off","targeting":{"if":[{"and":[{"==":[{"var":"processName"},"Invoices"]},{"sem_ver":[{"var":"processVersion"},"^","1.2.0"]},
            {"==":[{"var":"targetingKey"},"0f8fad5b-d9cb-469f-a165-70867728950e"]},{"==":[{"var":"jobId"},{"var":"targetingKey"}]},{"var":"machineName"}]},"on"]}
            """);
        Assert.Equal("on", Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(flags) })["Variant"]);
        Assert.DoesNotContain(_robot.Messages, message => message.Contains(Environment.MachineName, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Robot-7", "on")]
    [InlineData("Robot-8", "off")]
    public void SuperInitializeSuppliesTheRobotAndTheFolder(string robot, string expected)
    {
        string flags = On.Replace("\"defaultVariant\":\"on\"", """
            "defaultVariant":"off","targeting":{"if":[{"and":[{"==":[{"var":"robotName"},"Robot-7"]},{"==":[{"var":"folderName"},"Finance"]}]},"on"]}
            """);
        var result = Invoke(new SuperInitialize { RobotName = robot, FolderName = "Finance" },
            new GetFeatureFlag { Key = "dark-launch", Flags = Text(flags) });
        Assert.Equal(expected, result["Variant"]);
    }

    [Fact]
    public void AttributesAndTheTargetingKeyReachTheRules()
    {
        string rule = On.Replace("\"defaultVariant\":\"on\"", """
            "defaultVariant":"off","targeting":{"if":[{"and":[{">":[{"var":"amount"},10]},{"==":[{"var":"targetingKey"},"customer-1"]},
            {"==":[{"var":"kind"},"Sunday"]},{"!":{"var":"userName"}}]},"on"]}
            """);
        var values = new Dictionary<string, object> { ["amount"] = 11, ["kind"] = DayOfWeek.Sunday };
        GetFeatureFlag Read() => new()
        {
            Key = "dark-launch", Flags = Text(rule), TargetingKey = "customer-1",
            Attributes = new InArgument<Dictionary<string, object>>(_ => values)
        };
        Assert.Equal("on", Invoke(Read())["Variant"]);
        values["amount"] = 9m;
        Assert.Equal("off", Invoke(Read())["Variant"]);
        values["amount"] = new object();
        Assert.Equal("ERROR", Invoke(Read())["Reason"]);
        Assert.Contains("attribute", Assert.Single(Log("SUPER-D061")));
    }

    [Fact]
    public void SuperDisabledTurnsOffTheSettingButNotTheFlagsOfAStep()
    {
        var before = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
            Environment.SetEnvironmentVariable(Variable, On);
            Assert.Equal("ERROR", Invoke(new GetFeatureFlag { Key = "dark-launch" })["Reason"]);
            Assert.Contains("SUPER_DISABLED", Assert.Single(Log("SUPER-D060")));
            Assert.Equal("on", Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(On) })["Variant"]);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", before); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IfFeatureEnabledRunsOneOfItsGroups(bool enabled)
    {
        var steps = new List<string>();
        var result = Invoke(new IfFeatureEnabled
        {
            Key = "dark-launch", Flags = Text(enabled ? On : Off),
            Then = new ActivityAction { Handler = new Do(() => steps.Add("then")) },
            Else = new ActivityAction { Handler = new Do(() => steps.Add("else")) }
        });
        Assert.Equal(enabled ? "then" : "else", Assert.Single(steps));
        Assert.Equal(enabled, result["Enabled"]);
        Assert.Equal(enabled, Invoke(new IfFeatureEnabled { Key = "dark-launch", Flags = Text(enabled ? On : Off) })["Enabled"]);
    }

    [Fact]
    public void AFailureInAGroupReachesTheWorkflow() =>
        Assert.Equal("step", Assert.Throws<IOException>(() => Invoke(new IfFeatureEnabled
        {
            Key = "dark-launch", Flags = Text(On), Then = new ActivityAction { Handler = new Do(() => throw new IOException("step")) }
        })).Message);

    [Theory]
    [InlineData(true, "Use the flag", true)]
    [InlineData(false, "Use the flag", true)]
    [InlineData(true, "Private: use the flag", false)]
    [InlineData(false, "Private: use the flag", false)]
    public void TheStepsOfAGroupFollowTheRulesOfTheProjectAndTheInputsStayPrivate(bool enabled, string name, bool visible)
    {
        var observer = new Observer();
        var steps = new ActivityAction { Handler = new Order { OrderId = "4711" } };
        var root = new IfFeatureEnabled
        {
            DisplayName = name, Key = "dark-launch", Flags = enabled ? On : Off, TargetingKey = Private,
            Then = enabled ? steps : null, Else = enabled ? null : steps
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true).Invoke(Limit);
        Assert.Equal(visible ? ["4711"] : [], observer.Values.Distinct());
    }

    [Fact]
    public async Task ParallelWorkflowsKeepTheirOwnFlags()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() =>
            WorkflowInvoker.Invoke(new GetFeatureFlag { Key = "dark-launch", Flags = Text(i % 2 == 0 ? On : Off) }, Limit)["Variant"])));
        Assert.Equal(Enumerable.Range(0, 16).Select(i => i % 2 == 0 ? "on" : "off"), results);
    }

    [Fact]
    public void TheLogOfOneWorkflowIsLimited()
    {
        var run = RunFlags.For(new RunConfiguration(), _folder.FullName);
        Assert.Equal(200, Enumerable.Range(0, 300).Count(i => run.IsNew($"flag-{i}", null, "STATIC", "Input")));
        Assert.False(run.IsNew("flag-1", null, "STATIC", "Input"));
    }

    [Fact]
    public void TheExamplesOfTheGuideWork()
    {
        string guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sample", "feature-flags.md")).ReplaceLineEndings("\n");
        string[] examples = [.. guide.Split("```json\n").Skip(1).Select(part => part[..part.IndexOf("\n```", StringComparison.Ordinal)])];
        Assert.Equal(3, examples.Length);
        string? Variant(int example, string key, FlagValueType type = FlagValueType.Boolean, params (string Name, object? Value)[] attributes) =>
            FlagEvaluation.Evaluate(FlagSet.Parse(examples[example]), key, type, attributes.ToDictionary(item => item.Name, item => item.Value), "Input").Variant;
        Assert.Equal("on", Variant(0, "new-tax-check", attributes: ("environment", "Test")));
        Assert.Equal("off", Variant(0, "new-tax-check"));
        Assert.Equal("small", Variant(0, "batch-size", FlagValueType.Number));
        Assert.Equal("run", Variant(1, "process-invoices"));
        Assert.InRange(Enumerable.Range(0, 1000).Count(i => Variant(2, "new-parser", attributes: ("robotName", $"Robot-{i}")) == "on"), 200, 300);
    }

    [Fact]
    public void ProjectSettingsCheckTheJsonText()
    {
        var service = (Recorder)(object)DispatchProxy.Create<IActivitiesSettingsService, Recorder>();
        ConfigDesignRegistration.Register((IActivitiesSettingsService)(object)service);
        var setting = Assert.Single(service.Settings);
        Assert.Equal((ConfigSettingKeys.FeatureFlags, ""), (setting.Key, setting.DefaultValue));
        Assert.Equal(Variable, RunConfiguration.Variable(setting.Key));
        Assert.All(new[] { null, "", "asset:Flags", "flags.json", On }, text => Assert.Equal("", setting.Validate(text)));
        Assert.Contains("JSON", setting.Validate("{" + Private));
        Assert.DoesNotContain(Private, setting.Validate("{" + Private));
    }

    private string[] Log(string code) => [.. _robot.Messages.Where(message => message.Contains(code, StringComparison.Ordinal))];

    private static InArgument<string> Text(string? value) => new(_ => value!);

    private static string Value(string json) =>
        "{\"flags\":{\"flag\":{\"state\":\"ENABLED\",\"variants\":{\"one\":" + json + "},\"defaultVariant\":\"one\"}}}";

    /// <summary>Runs the steps in one workflow and returns the outputs of the last one.</summary>
    private IDictionary<string, object> Invoke(params Activity[] steps)
    {
        var outputs = new Dictionary<string, object>();
        var root = new Sequence();
        foreach (var step in steps) root.Activities.Add(step);
        foreach (var property in steps[^1].GetType().GetProperties().Where(item => typeof(OutArgument).IsAssignableFrom(item.PropertyType)))
            typeof(FeatureFlagTests).GetMethod(nameof(Bind), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(property.PropertyType.GetGenericArguments()[0]).Invoke(null, [root, steps[^1], property, outputs]);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add((IExecutorRuntime)(object)_robot);
        invoker.Invoke(Limit);
        return outputs;
    }

    private static void Bind<T>(Sequence root, Activity step, PropertyInfo property, Dictionary<string, object> outputs)
    {
        var variable = new Variable<T>("out" + property.Name);
        root.Variables.Add(variable);
        property.SetValue(step, new OutArgument<T>(variable));
        root.Activities.Add(new Copy<T> { Value = variable, To = value => outputs[property.Name] = value! });
    }

    private sealed class Copy<T> : CodeActivity
    {
        public InArgument<T> Value { get; set; } = null!;
        internal Action<T> To { get; init; } = null!;
        protected override void Execute(CodeActivityContext context) => To(Value.Get(context));
    }

    private sealed class Order : CodeActivity
    {
        public InArgument<string> OrderId { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Observer : IActivityExtension
    {
        internal List<string> Values { get; } = [];
        public string Name => nameof(Observer);
        public bool CapturesArguments => true;
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);
        private void Add(ExtensionExecutionContext context) => Values.AddRange(context.Arguments.Values.Select(value => (string)value!));
    }

    private sealed class Do(Action step) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => step();
    }

    private sealed class Settings(string flags) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            bool known = key == ConfigSettingKeys.FeatureFlags && typeof(T) == typeof(string);
            value = known ? (T)(object)flags : default!;
            return known;
        }
    }

    public class Job : DispatchProxy
    {
        private string _directory = "";

        internal static IRunningJobInformation Create(string directory)
        {
            var job = Create<IRunningJobInformation, Job>();
            ((Job)(object)job)._directory = directory;
            return job;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method!.Name switch
        {
            "get_ProjectDirectory" => _directory,
            "get_ProcessName" => "Invoices",
            "get_ProcessVersion" => "1.4.0",
            "get_JobId" => new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"),
            _ => method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null
        };
    }

    public class Recorder : DispatchProxy
    {
        internal List<SingleValueEditorDescription<string>> Settings { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            Settings.AddRange(arguments!.OfType<SingleValueEditorDescription<string>>());
            return null;
        }
    }
}
