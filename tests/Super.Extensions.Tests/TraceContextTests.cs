using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class TraceContextTests
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c", Span = "b7ad6b7169203331";
    private const string Parent = $"00-{Trace}-{Span}-01";

    [Theory]
    [InlineData("00", "00", "00")]
    [InlineData("00", "01", "01")]
    [InlineData("00", "03", "03")]
    // Only the two flags that this version defines go out again.
    [InlineData("00", "ff", "03")]
    [InlineData("00", "08", "00")]
    // The meaning of the second flag is unknown in later versions.
    [InlineData("01", "03", "01")]
    [InlineData("cc", "02", "00")]
    public void ReadsTheIdsAndTheKnownFlags(string version, string flags, string sent)
    {
        Assert.True(TraceContext.TryParse($" {version}-{Trace}-{Span}-{flags}\t", null, out var context, out _));
        Assert.Equal((Trace, Span, sent[1] is '1' or '3'), (context.TraceId, context.SpanId, context.IsSampled));
        Assert.Equal($"00-{Trace}-{Span}-{sent}", context.TraceParent);
        Assert.Null(context.TraceState);
    }

    [Theory]
    [InlineData($"cc-{Trace}-{Span}-01-what-the-future-will-be-like", true)]
    [InlineData($"cc-{Trace}-{Span}-01-", true)]
    [InlineData($"cc-{Trace}-{Span}-01.more", false)]
    [InlineData($"00-{Trace}-{Span}-01-", false)]
    [InlineData($"00-{Trace}-{Span}-01-more", false)]
    [InlineData($"ff-{Trace}-{Span}-01", false)]
    [InlineData($"FF-{Trace}-{Span}-01", false)]
    [InlineData($"0-{Trace}-{Span}-01", false)]
    [InlineData($".0-{Trace}-{Span}-01", false)]
    [InlineData($"00-{Trace}-{Span}-1", false)]
    [InlineData($"00-{Trace}-{Span}-0A", false)]
    [InlineData($"00_{Trace}-{Span}-01", false)]
    [InlineData($"00-{Trace}-0000000000000000-01", false)]
    [InlineData($"00-00000000000000000000000000000000-{Span}-01", false)]
    [InlineData($"00-0AF7651916CD43DD8448EB211C80319C-{Span}-01", false)]
    [InlineData($"00-{Trace}-B7AD6B7169203331-01", false)]
    [InlineData($"00-0af7651916cd43dd8448eb211c80319g-{Span}-01", false)]
    [InlineData($"00-0af7651916cd43dd8448eb211c80319-{Span}1-01", false)]
    [InlineData("813bc423-dc95-4196-9094-f0dca4d57a4e", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AcceptsLaterVersionsAndNothingMalformed(string? text, bool valid) =>
        Assert.Equal(valid, TraceContext.TryParse(text, "vendor=1", out _, out _));

    [Theory]
    [InlineData("congo=t61rcWkgMzE,rojo=00f067aa0ba902b7", "congo=t61rcWkgMzE,rojo=00f067aa0ba902b7")]
    [InlineData(" a=1 ,\t, b= 2 ,", "a=1,b= 2")]
    [InlineData("tenant@system=x,0_-*/=y", "tenant@system=x,0_-*/=y")]
    // The left entry is the most recent one.
    [InlineData("a=1,b=2,a=3", "a=1,b=2")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void KeepsAValidTraceState(string? text, string? expected)
    {
        Assert.True(TraceContext.TryParse(Parent, text, out var context, out bool rejected));
        Assert.False(rejected);
        Assert.Equal(expected, context.TraceState);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("=1")]
    [InlineData("a=")]
    [InlineData("a=1,B=2")]
    [InlineData("a b=1")]
    [InlineData("_a=1")]
    [InlineData("a=1=2")]
    [InlineData("a=\u00e9")]
    [InlineData("a=1\n")]
    public void AMalformedTraceStateDoesNotRejectTheTrace(string text)
    {
        Assert.True(TraceContext.TryParse(Parent, text, out var context, out bool rejected));
        Assert.True(rejected);
        Assert.Null(context.TraceState);
        Assert.Equal(Parent, context.TraceParent);
    }

    [Fact]
    public void LimitsTheTraceState()
    {
        string? Read(string state, bool expectRejected = false)
        {
            Assert.True(TraceContext.TryParse(Parent, state, out var context, out bool rejected));
            Assert.Equal(expectRejected, rejected);
            return context.TraceState;
        }

        var members = Enumerable.Range(0, 33).Select(i => $"k{i}=v").ToArray();
        var most = string.Join(',', members.Take(32));
        Assert.Equal(most, Read(most));
        Assert.Null(Read(string.Join(',', members), expectRejected: true));
        Assert.Null(Read("a=" + new string('x', 257), expectRejected: true));
        Assert.Null(Read(new string('k', 257) + "=1", expectRejected: true));

        // 512 characters stay. One more removes the long entry first and otherwise the last one.
        string Entry(string key, int length) => key + "=" + new string('x', length - key.Length - 1);
        var exact = string.Join(',', Entry("a", 127), Entry("b", 127), Entry("c", 127), Entry("d", 128));
        Assert.Equal(512, exact.Length);
        Assert.Equal(exact, Read(exact));
        Assert.Equal($"{Entry("a", 100)},{Entry("c", 100)},{Entry("d", 100)}",
            Read($"{Entry("a", 100)},{Entry("b", 250)},{Entry("c", 100)},{Entry("d", 100)}"));
        Assert.Equal(string.Join(',', "abcde".Select(key => Entry(key.ToString(), 100))),
            Read(string.Join(',', "abcdef".Select(key => Entry(key.ToString(), 100)))));
        Assert.Equal(Entry("a", 256), Read(string.Join(',', Entry("a", 256), Entry("b", 256))));
    }

    [Fact]
    public void TheJobSpanOfASpanlessRunIsNamedOnlyWithoutACaller()
    {
        var own = new RunTrace();
        var first = own.Current(recorded: false);
        Assert.Equal((own.TraceId, own.SpanId), (first.TraceId, first.SpanId));
        Assert.True(first.IsSampled);

        // Its ID is now in another system, so a later caller cannot change it.
        Assert.True(TraceContext.TryParse(Parent, "a=1", out var caller, out _));
        own.Bind(caller, Guid.NewGuid());
        Assert.Equal((first.TraceId, (TraceContext?)null, caller), (own.TraceId, own.Parent, own.Late));

        var continued = new RunTrace();
        continued.Bind(caller, Guid.NewGuid());
        Assert.Same(caller, continued.Current(recorded: false));
        var recorded = continued.Current(recorded: true);
        Assert.Equal((Trace, continued.SpanId, "a=1"), (recorded.TraceId, recorded.SpanId, recorded.TraceState));
    }

    [Theory]
    [InlineData(false)]
    // This host attaches its own dispatcher before the workflow starts.
    [InlineData(true)]
    public void ActivitiesDoNothingWithoutSuperInitialize(bool registered)
    {
        var target = new Dictionary<string, object> { ["Id"] = 1 };
        var robot = JobRuntime.Create(UiPath.Robot.Activities.Api.ExecutorFeatureKeys.LogMessage);
        var outputs = Run(new InjectTraceContext { Target = new(_ => target) }, robot, registered);
        Assert.False((bool)outputs["Injected"]);
        Assert.Equal("Id", Assert.Single(target).Key);
        outputs = Run(new GetTraceContext(), robot, registered);
        Assert.Equal(("", ""), (outputs["TraceParent"], outputs["TraceState"]));
        var item = new Dictionary<string, object> { ["traceparent"] = Parent };
        outputs = Run(new LinkTraceFromItem { SpecificContent = new(_ => item) }, robot, registered);
        Assert.False((bool)outputs["Linked"]);
        string[] names = ["Inject Trace Context", "Get Trace Context", "Link Trace From Item"];
        Assert.Equal(names.Length, robot.Entries.Count);
        foreach (var (name, entry) in names.Zip(robot.Entries))
        {
            Assert.Contains("SUPER-D022", entry.Message);
            Assert.Contains(name + " has no effect without a successful Super Initialize", entry.Message);
        }
    }

    [Fact]
    public void ActivitiesAreSilentWithoutSuperInitializeIfTheOperatorTurnedSuperOff()
    {
        var robot = JobRuntime.Create(UiPath.Robot.Activities.Api.ExecutorFeatureKeys.LogMessage);
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try { Assert.Equal("", Run(new GetTraceContext(), robot, registered: false)["TraceParent"]); }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
        Assert.Empty(robot.Entries);
    }

    [Fact]
    public void AnEarlyStepDoesNotKeepTheRunFromItsCaller()
    {
        Dictionary<string, object> early = new(), later = new();
        var robot = JobRuntime.Create(UiPath.Robot.Activities.Api.ExecutorFeatureKeys.LogMessage);
        Run(new Sequence
        {
            Activities =
            {
                new InjectTraceContext { Target = new(_ => early) },
                new SuperInitialize { TraceParent = Parent },
                new InjectTraceContext { Target = new(_ => later) },
            }
        }, robot, registered: true);
        Assert.Empty(early);
        Assert.Equal(Parent, later["traceparent"]);
    }

    private static IDictionary<string, object> Run(Activity activity, JobRuntime robot, bool registered)
    {
        var invoker = new WorkflowInvoker(activity);
        if (registered) invoker.UseSuperExtensions(activity, []);
        invoker.Extensions.Add(robot.Executor);
        return invoker.Invoke(TimeSpan.FromSeconds(20));
    }
}
