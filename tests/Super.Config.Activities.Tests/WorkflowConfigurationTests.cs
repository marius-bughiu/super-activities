using System.Activities;
using System.Activities.Statements;
using System.Linq.Expressions;
using System.Net;
using System.Security;
using Super.Extensions;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class WorkflowConfigurationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const string PrivateValue = "private-setting-canary";
    private const string PrivateAsset = "private-asset-canary";
    private const string PrivateQueue = "private-queue-canary";
    private const string TimeoutRule = """{"Probe.Timeout":{"type":"Integer","required":true,"min":1,"max":10}}""";

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    public void FilesOverlayOverridesAndPrefixedAssetsFeedTypedReadsAndSourceNames(string extension)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, $"settings.{extension}");
            File.WriteAllText(path, extension == "json"
                ? """{"Probe":{"Name":"sample","Timeout":1,"Rate":1.25,"Enabled":false}}"""
                : "Probe:\n  Name: sample\n  Timeout: 1\n  Rate: 1.25\n  Enabled: false");
            File.WriteAllText(Path.Combine(folder.FullName, $"settings.Test.{extension}"), extension == "json"
                ? """{"Probe":{"Timeout":10,"Enabled":false}}"""
                : "Probe:\n  Timeout: 10\n  Enabled: false");
            var handle = new Variable<LoadedConfiguration>();
            var sources = new Variable<Dictionary<string, string>>();
            var name = new Variable<string>();
            var timeout = new Variable<int>();
            var rate = new Variable<decimal>();
            var enabled = new Variable<bool>();
            var route = new Variable<string>();
            var found = new Variable<bool>();
            var valid = new Variable<bool>();

            var result = Run([handle, sources, name, timeout, rate, enabled, route, found, valid],
            [
                new LoadConfiguration
                {
                    File = path, EnvironmentName = "Test", Rules = TimeoutRule,
                    Overrides = Values(("Probe.Enabled", "true")),
                    Assets = Values(("Orders_Probe.Route", "west"), ("Other_Route", "unused")),
                    AssetPrefix = "Orders_", Configuration = handle, Provenance = sources
                },
                new GetConfigValue { Configuration = handle, Key = "Probe.Name", StringValue = name },
                new GetConfigValue { Key = "Probe.Timeout", IntegerValue = timeout, Found = found, DefaultValue = "2" },
                new GetConfigValue { Key = "Probe.Rate", ValueType = "Decimal", DecimalValue = rate },
                new GetConfigValue { Key = "Probe.Enabled", ValueType = "Boolean", BooleanValue = enabled },
                new GetConfigValue { Key = "Probe.Route", StringValue = route, Required = true },
                new ValidateConfiguration { Configuration = handle, IsValid = valid }
            ], c => new
            {
                Sources = sources.Get(c), Name = name.Get(c), Timeout = timeout.Get(c), Rate = rate.Get(c),
                Enabled = enabled.Get(c), Route = route.Get(c), Found = found.Get(c), Valid = valid.Get(c)
            });

            Assert.True(result.Valid);
            Assert.True(result.Found);
            Assert.Equal("sample", result.Name);
            Assert.Equal(10, result.Timeout);
            Assert.Equal(1.25m, result.Rate);
            Assert.True(result.Enabled);
            Assert.Equal("west", result.Route);
            Assert.Equal(5, result.Sources.Count);
            Assert.Equal("BaseFile", result.Sources["Probe.Name"]);
            Assert.Equal("BaseFile", result.Sources["Probe.Rate"]);
            Assert.Equal("Overlay", result.Sources["Probe.Timeout"]);
            Assert.Equal("Override", result.Sources["Probe.Enabled"]);
            Assert.Equal("Asset", result.Sources["Probe.Route"]);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void EnvironmentBeatsAnExplicitOverrideAndOnlyItsOriginAppearsInProvenance()
    {
        const string variable = "SUPER_CONFIG_TEST_RETRIES";
        const string key = "ConfigTest.Retries";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "6");
            var retries = new Variable<int>();
            var sources = new Variable<Dictionary<string, string>>();
            var result = Run([retries, sources],
            [
                new LoadConfiguration { Overrides = Values((key, "2")), Provenance = sources },
                new GetConfigValue { Key = key, ValueType = "Integer", IntegerValue = retries }
            ], c => new { Value = retries.Get(c), Sources = sources.Get(c) });
            Assert.Equal(6, result.Value);
            Assert.Equal("Environment", result.Sources[key]);
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    [Fact]
    public void DefaultIsTypedButDoesNotMakeAMissingSettingPresentOrSatisfyRequired()
    {
        var found = new Variable<bool>("found", true);
        var count = new Variable<int>();
        var result = Run([found, count],
        [
            new LoadConfiguration(),
            new GetConfigValue
            {
                Key = "Probe.Count", ValueType = "Integer", DefaultValue = "3", Found = found, IntegerValue = count
            }
        ], c => new { Found = found.Get(c), Count = count.Get(c) });
        Assert.False(result.Found);
        Assert.Equal(3, result.Count);
        var error = Fails(new LoadConfiguration(),
            new GetConfigValue { Key = "Probe.Count", Required = true, DefaultValue = PrivateValue });
        Assert.Contains("Probe.Count", error);
    }

    [Fact]
    public void ConvertingADefaultStillEnforcesTheLoadedDeclaration()
    {
        static LoadConfiguration Load() => new()
        {
            Rules = """{"Probe.Count":{"type":"Integer","min":1,"max":5}}"""
        };
        var count = new Variable<decimal>();
        Assert.Equal(5m, Run([count],
        [
            Load(),
            new GetConfigValue { Key = "Probe.Count", ValueType = "Decimal", DefaultValue = "5", DecimalValue = count }
        ], c => count.Get(c)));
        Assert.Contains("Probe.Count", Fails(Load(),
            new GetConfigValue { Key = "Probe.Count", ValueType = "String", DefaultValue = "6" }));
        Assert.Contains("Probe.Count", Fails(Load(),
            new GetConfigValue { Key = "Probe.Count", ValueType = "Decimal", DefaultValue = "1.5" }));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("1.5")]
    [InlineData(PrivateValue)]
    public void LoadingRejectsInvalidAndOutOfRangeIntegers(string value)
    {
        Assert.Contains("Probe.Timeout", Fails(new LoadConfiguration
        {
            Rules = TimeoutRule, Overrides = Values(("Probe.Timeout", value))
        }));
    }

    [Fact]
    public void OneLoadFailureReportsMissingSettingsAssetsAndQueuesWithoutTheirNamesOrValues()
    {
        var error = Fails(new LoadConfiguration
        {
            Rules = TimeoutRule,
            Overrides = Values(("Probe.Route", "asset:" + PrivateAsset), ("Probe.Note", PrivateValue)),
            RequiredQueues = Input(new[] { "available", PrivateQueue }),
            AvailableQueues = Input(new[] { "available" })
        });
        Assert.Contains("Probe.Timeout", error);
        Assert.Contains("Probe.Route", error);
        Assert.Contains("queue", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AdditionalRulesAndSchemaReturnOneReportOrThrowOnRequest()
    {
        static LoadConfiguration Load() => new() { Rules = TimeoutRule, Overrides = Values(("Probe.Timeout", "7")) };
        static ValidateConfiguration Check() => new()
        {
            Rules = """{"Probe.Timeout":{"max":6},"Probe.Region":{"required":true}}""",
            Schema = """{"type":"object","required":["Probe.Name"]}"""
        };
        var valid = new Variable<bool>("valid", true);
        var errors = new Variable<string[]>();
        var check = Check();
        check.Errors = errors;
        check.IsValid = valid;
        var result = Run([valid, errors], [Load(), check], c => new { Valid = valid.Get(c), Errors = errors.Get(c) });
        Assert.False(result.Valid);
        Assert.Equal(3, result.Errors.Length);
        Assert.Contains(result.Errors, e => e.Contains("Probe.Timeout"));
        Assert.Contains(result.Errors, e => e.Contains("Probe.Region"));
        Assert.Contains(result.Errors, e => e.Contains("JSON Schema"));
        var strict = Check();
        strict.ThrowOnInvalid = true;
        var message = Fails(Load(), strict);
        Assert.All(result.Errors, e => Assert.Contains(e, message));
    }

    [Fact]
    public void SecretValuesStayProtectedAndTheSchemaSeesOnlyTypedPublicSettings()
    {
        using var supplied = new NetworkCredential("", PrivateValue).SecurePassword;
        var secret = new Variable<SecureString>();
        var sources = new Variable<Dictionary<string, string>>();
        var valid = new Variable<bool>();
        var result = Run([secret, sources, valid],
        [
            new LoadConfiguration
            {
                Overrides = Values(("Probe.Login", "asset:" + PrivateAsset), ("Probe.Timeout", "9")),
                Rules = """{"Probe.Login":{"type":"Secret","required":true},"Probe.Timeout":{"type":"Integer"}}""",
                Credentials = Credentials(supplied), Provenance = sources
            },
            new GetConfigValue { Key = "Probe.Login", SecretValue = secret },
            new ValidateConfiguration
            {
                IsValid = valid,
                Rules = """{"Probe.Timeout":{"required":true},"Probe.Login":{"required":true}}""",
                Schema = """
                    {"type":"object","properties":{"Probe.Timeout":{"type":"integer","const":9}},
                     "required":["Probe.Timeout"],"additionalProperties":false}
                    """
            }
        ], c => new { Secret = secret.Get(c), Sources = sources.Get(c), Valid = valid.Get(c) });
        using var actual = result.Secret;
        Assert.True(result.Valid);
        Assert.True(actual.IsReadOnly());
        Assert.Equal(PrivateValue, new NetworkCredential("", actual).Password);
        Assert.Equal("Asset", result.Sources["Probe.Login"]);
        AssertPrivate(string.Join(" ", result.Sources));
        // Super masks this output in the telemetry of later steps.
        Assert.Equal(SecurityActivityMap.Asset, SecurityActivityMap.Default.SecretKind(typeof(GetConfigValue).FullName!, null));
    }

    [Fact]
    public void EmptyProtectedValuesCannotSatisfyRequiredReadsOrAdditionalChecks()
    {
        using var empty = new SecureString();
        LoadConfiguration Load() => new()
        {
            Rules = """{"Probe.Login":{"type":"Secret"}}""",
            Overrides = Values(("Probe.Login", "asset:" + PrivateAsset)),
            Credentials = Credentials(empty)
        };
        var found = new Variable<bool>();
        Assert.True(Run([found], [Load(), new GetConfigValue { Key = "Probe.Login", Found = found }],
            c => found.Get(c)));
        Assert.Contains("Probe.Login is required.", Fails(Load(), new GetConfigValue { Key = "Probe.Login", Required = true }));
        Assert.Contains("Probe.Login is required.", Fails(Load(), new ValidateConfiguration
        {
            Rules = """{"Probe.Login":{"required":true}}""", ThrowOnInvalid = true
        }));
    }

    [Theory]
    [InlineData("Probe.Login", true)]
    [InlineData("Probe.AccessToken", false)]
    [InlineData("Probe.Password", false)]
    [InlineData("Probe.ApiKey", false)]
    public void CannotReadExplicitOrImplicitSecretsAsStrings(string key, bool declared)
    {
        using var supplied = new NetworkCredential("", PrivateValue).SecurePassword;
        Assert.Equal(!declared, ValueRedaction.Default.IsSensitiveName(key));
        var load = new LoadConfiguration
        {
            Overrides = Values((key, "asset:" + PrivateAsset)), Credentials = Credentials(supplied)
        };
        if (declared) load.Rules = """{"Probe.Login":{"type":"Secret"}}""";
        var message = Fails(load, new GetConfigValue { Key = key, ValueType = "String" });
        Assert.Contains(key, message);
        Assert.Contains("secret", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CredentialNamesRejectLiteralsAndSecretDefaultsEvenWithoutExplicitRules()
    {
        const string key = "Probe.AccessToken";
        Assert.Contains(key, Fails(new LoadConfiguration { Overrides = Values((key, PrivateValue)) }));
        Assert.Contains(key, Fails(new LoadConfiguration(), new GetConfigValue
        {
            Key = key, DefaultValue = PrivateValue
        }));
    }

    [Fact]
    public void MalformedFileDoesNotEscapeThroughExceptionDetails()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(folder.FullName, PrivateAsset + ".json");
            File.WriteAllText(file, "{\"Probe.Name\":\"" + PrivateValue);
            Fails(new LoadConfiguration { File = file });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void AWorkflowCannotReplaceItsConfigurationOrReuseAnotherRunsHandle()
    {
        Fails(new LoadConfiguration(), new LoadConfiguration());
        var outputs = WorkflowInvoker.Invoke(new LoadConfiguration(), Limit);
        var stale = Assert.IsType<LoadedConfiguration>(outputs["Configuration"]);
        Fails(new LoadConfiguration(), new GetConfigValue { Configuration = Input(stale), Key = "Probe.Name" });
        Fails(new LoadConfiguration(), new ValidateConfiguration { Configuration = Input(stale) });
    }

    private static InArgument<T> Input<T>(T value) => new(_ => value);

    private static InArgument<Dictionary<string, string>> Values(params (string Key, string Value)[] entries) =>
        Input(entries.ToDictionary(p => p.Key, p => p.Value));

    private static InArgument<Dictionary<string, SecureString>> Credentials(SecureString secret) =>
        Input(new Dictionary<string, SecureString> { [PrivateAsset] = secret });

    private static string Fails(params Activity[] steps)
    {
        var root = new Sequence();
        foreach (var step in steps) root.Activities.Add(step);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => WorkflowInvoker.Invoke(root, Limit));
        AssertPrivate(error.ToString());
        return error.Message;
    }

    private static void AssertPrivate(string text)
    {
        Assert.DoesNotContain(PrivateValue, text);
        Assert.DoesNotContain(PrivateAsset, text);
        Assert.DoesNotContain(PrivateQueue, text);
    }

    private static T Run<T>(Variable[] variables, Activity[] steps, Expression<Func<ActivityContext, T>> read)
    {
        var results = new List<T>();
        var root = new Sequence();
        foreach (var variable in variables) root.Variables.Add(variable);
        foreach (var step in steps) root.Activities.Add(step);
        root.Activities.Add(new AddToCollection<T>
        {
            Collection = new InArgument<ICollection<T>>(_ => results),
            Item = new InArgument<T>(read)
        });
        WorkflowInvoker.Invoke(root, Limit);
        return Assert.Single(results);
    }
}
