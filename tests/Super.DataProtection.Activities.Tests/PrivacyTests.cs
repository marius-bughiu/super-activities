using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Diagnostics;
using System.Reflection;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;
using Activity = System.Activities.Activity;

namespace Super.DataProtection.Activities.Tests;

public sealed class PrivacyTests
{
    private const string Marker = "ana.private@example.org";

    private static Activity[] Steps() =>
    [
        new RedactText { Text = Marker }, new MaskValue { Value = Marker, Format = MaskFormat.Email },
        new TokenizeValue { Value = Marker, Context = Marker, Key = Make.KeyInput() },
        new DetokenizeValue { Token = Make.Tokenize(Marker), Key = Make.KeyInput() },
        new HashForJoin { Value = Marker, Key = Make.KeyInput() }
    ];

    [Fact]
    public void WorksWithoutTheExtensionsPackageOrAnyNetworkLibrary()
    {
        var references = typeof(RedactText).Assembly.GetReferencedAssemblies().Select(one => one.Name!).ToArray();
        Assert.Equal(["Super.Extensions.Abstractions"], references.Where(name => name.StartsWith("Super.")));
        Assert.DoesNotContain(references, name => name.StartsWith("System.Net"));
        Assert.All(typeof(RedactText).Assembly.GetExportedTypes().Where(type => type.IsAssignableTo(typeof(Activity))),
            type => Assert.True(type.IsAssignableTo(typeof(ISuppressArgumentCapture))));
        Assert.Equal(5, Steps().Length);
    }

    [Fact]
    public void NoStepWritesToTheJobLogOrEmitsItsInputs()
    {
        var robot = DispatchProxy.Create<IExecutorRuntime, Log>();
        var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(trace);
        Trace.Listeners.Add(listener);
        try
        {
            foreach (var step in Steps())
            {
                var records = new Records();
                var invoker = new WorkflowInvoker(step);
                invoker.Extensions.Add(() => robot);
                invoker.Extensions.Add(records);
                invoker.Invoke(TimeSpan.FromSeconds(15));
                Assert.Equal(0, records.Custom);
            }
        }
        finally { Trace.Listeners.Remove(listener); }
        Assert.Equal(0, ((Log)(object)robot).Messages);
        Assert.DoesNotContain(Marker, trace.ToString());
    }

    [Fact]
    public void SuperExtensionsReceiveNoArgumentsEvenWithCaptureOn()
    {
        var root = new Sequence { Activities = { new WriteLine { Text = "visible" } } };
        foreach (var step in Steps()) root.Activities.Add(step);
        var observer = new Observer();
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(TextWriter.Null);
        invoker.UseSuperExtensions(root, [observer], captureArguments: true).Invoke(TimeSpan.FromSeconds(15));
        Assert.Equal("visible", observer.Seen["WriteLine"]["Text"]);
        foreach (var step in Steps()) Assert.Empty(observer.Seen[step.GetType().Name]);
        Assert.DoesNotContain(Marker, observer.All);
    }

    private sealed class Records : TrackingParticipant
    {
        internal int Custom;
        protected override void Track(TrackingRecord record, TimeSpan timeout) { if (record is CustomTrackingRecord) Custom++; }
    }

    private sealed class Observer : IActivityExtension
    {
        internal Dictionary<string, Dictionary<string, object?>> Seen { get; } = [];
        internal string All = "";
        public string Name => "observer";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Seen[context.Activity.TypeName.Split('.')[^1]] = new(context.Arguments);
            All += string.Join("|", context.Arguments.Values);
        }
    }

    public class Log : DispatchProxy
    {
        internal int Messages;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IExecutorRuntime.LogMessage)) Messages++;
            return method?.ReturnType == typeof(bool) ? true : null;
        }
    }
}
