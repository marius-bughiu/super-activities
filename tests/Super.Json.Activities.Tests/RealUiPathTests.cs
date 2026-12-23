#if SUPER_JSON_UIPATH
using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace Super.Json.Activities.Tests;

public sealed class RealUiPathTests
{
    [Fact]
    public void DispatcherCatchesTheInstalledBusinessExceptionBeforeEnqueue()
    {
        var path = Environment.GetEnvironmentVariable("SUPER_JSON_UIPATH");
        Assert.False(string.IsNullOrWhiteSpace(path), "Set SUPER_JSON_UIPATH to the absolute path of UiPath.System.Activities.dll.");

        // Keep the installed package out of the default context. Other workflows
        // in this test process exercise hosts without UiPath.System.Activities.
        var host = new AssemblyLoadContext("real-uipath", isCollectible: true);
        try
        {
            var system = host.LoadFromAssemblyPath(path!);
            Assert.Equal("UiPath.System.Activities", system.GetName().Name);
            var business = system.GetType("UiPath.Core.BusinessRuleException", throwOnError: true)!;
            host.LoadFromAssemblyPath(typeof(ValidateJsonSchema).Assembly.Location);
            var test = host.LoadFromAssemblyPath(typeof(RealUiPathTests).Assembly.Location);
            var run = test.GetType(typeof(RealUiPathTests).FullName!)!
                .GetMethod(nameof(Dispatch), BindingFlags.Static | BindingFlags.NonPublic)!;
            run.MakeGenericMethod(business).CreateDelegate<Action>()();
        }
        finally { host.Unload(); }
    }

    private static void Dispatch<T>() where T : Exception
    {
        var item = typeof(T).Assembly.CreateInstance("UiPath.Core.QueueItem")!;
        var property = item.GetType().GetProperty("SpecificContent")!;
        property.SetValue(item, new Dictionary<string, object> { ["quantity"] = "private-value", ["approved"] = 1 });
        var content = Assert.IsType<Dictionary<string, object>>(property.GetValue(item));
        var validate = new ValidateJsonSchema
        {
            Data = new InArgument<object>(_ => content),
            Schema = """{"type":"object","properties":{"quantity":{"type":"integer"},"approved":{"type":"boolean"}}}""",
            ThrowOnInvalid = true
        };
        var argument = new DelegateInArgument<T>();
        var handler = new Capture<T> { Error = new(argument) };
        var dispatcher = new TryCatch
        {
            Try = new Sequence { Activities = { validate, new WriteLine { Text = "Enqueued" } } },
            Catches = { new Catch<T> { Action = new ActivityAction<T> { Argument = argument, Handler = handler } } }
        };

        using var output = new StringWriter();
        var invoker = new WorkflowInvoker(dispatcher);
        invoker.Extensions.Add(output);
        invoker.Invoke(TimeSpan.FromSeconds(15));
        Assert.Empty(output.ToString());
        var failure = Assert.IsType<T>(Assert.Single(handler.Caught));
        Assert.Contains("/quantity", failure.Message);
        Assert.Contains("/approved", failure.Message);
        Assert.DoesNotContain("private-value", failure.Message);
    }

    private sealed class Capture<T> : CodeActivity where T : Exception
    {
        public InArgument<T> Error { get; set; } = new();
        internal List<T> Caught { get; } = new();
        protected override void Execute(CodeActivityContext context) => Caught.Add(Error.Get(context));
    }
}
#endif
