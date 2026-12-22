using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Security;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ConfigurationInputTests
{
    [Fact]
    public void WorkflowCanConstructBothOptionalDictionariesInXaml()
    {
        const string xaml = """
            <super:SuperInitialize DisplayName="Bind settings"
                xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib"
                xmlns:sec="clr-namespace:System.Security;assembly=mscorlib"
                xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
              <super:SuperInitialize.Configuration>
                <InArgument x:TypeArguments="scg:Dictionary(x:String, x:String)">
                  <New x:TypeArguments="scg:Dictionary(x:String, x:String)" />
                </InArgument>
              </super:SuperInitialize.Configuration>
              <super:SuperInitialize.Credentials>
                <InArgument x:TypeArguments="scg:Dictionary(x:String, sec:SecureString)">
                  <New x:TypeArguments="scg:Dictionary(x:String, sec:SecureString)" />
                </InArgument>
              </super:SuperInitialize.Credentials>
            </super:SuperInitialize>
            """;
        var activity = Assert.IsType<SuperInitialize>(ActivityXamlServices.Load(new StringReader(xaml)));
        Assert.NotNull(activity.Configuration?.Expression);
        Assert.NotNull(activity.Credentials?.Expression);
        new WorkflowInvoker(activity).Invoke(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ExplicitCaptureRulesCannotOptIntoConfigurationOrCredentials()
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        var settings = new Dictionary<string, string> { ["Fixture.Text"] = "synthetic setting" };
        var credentials = new Dictionary<string, SecureString> { ["Fixture.Secret"] = secret };
        var init = new SuperInitialize
        {
            Configuration = new InArgument<Dictionary<string, string>>(new Produce<string>(settings)
                { Text = "synthetic input", DisplayName = "Build settings" }),
            Credentials = new InArgument<Dictionary<string, SecureString>>(new Produce<SecureString>(credentials)
                { Text = "synthetic input", DisplayName = "Build credentials" })
        };
        var root = new Sequence { Activities = { init, new WriteLine { Text = "ordinary input" } } };
        var observer = new Recorder();
        var reader = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.CaptureOutputArguments] = true,
            [SuperExtensionsSettingKeys.ActivityRules] =
                """[{"displayName":"*","arguments":["Configuration","Credentials","Text","Result"]}]"""
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: reader)
            .Invoke(TimeSpan.FromSeconds(10));
        Assert.Contains(observer.Records, record => record.Arguments.TryGetValue("Text", out var value) && value is "ordinary input");
        foreach (var id in new[] { init.Id, init.Configuration.Expression.Id, init.Credentials.Expression.Id })
        {
            var records = observer.Records.Where(record => record.Activity.Id == id).ToArray();
            Assert.NotEmpty(records);
            Assert.All(records, record => Assert.Empty(record.Arguments));
        }
    }

    [Fact]
    public void ConfigurationExpressionFaultOmitsTheMessage()
    {
        var source = new Produce<string>(null) { Text = "synthetic payload" };
        var root = new Sequence
        {
            Activities = { new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(source) } }
        };
        var observer = new Recorder();
        var host = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        Assert.Throws<InvalidOperationException>(() => host.Invoke(TimeSpan.FromSeconds(10)));
        var fault = Assert.Single(observer.Faults);
        Assert.Equal(source.Id, fault.FaultSource.Id);
        Assert.Null(fault.Exception.Message);
    }

    private sealed class Produce<T>(Dictionary<string, T>? values) : CodeActivity<Dictionary<string, T>>
    {
        public InArgument<string> Text { get; set; } = new();
        protected override Dictionary<string, T> Execute(CodeActivityContext context) =>
            values ?? throw new InvalidOperationException(Text.Get(context));
    }

    private sealed class Recorder : IWorkflowEventExtension
    {
        public string Name => "Configuration capture probe";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        public List<ActivityFaultEvent> Faults { get; } = new();
        public void OnActivityFaulted(ActivityFaultEvent context) => Faults.Add(context);
        public List<ExtensionExecutionContext> Records { get; } = new();
        public void OnActivityStarted(ExtensionExecutionContext context) => Records.Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Records.Add(context);
    }
}
