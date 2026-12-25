using System.Activities;
using System.Activities.Statements;
using System.Data;
using Super.Activities;
using Super.Extensions;
using Super.TestFixtures;
using UiPath.Core;
using Xunit;

namespace Super.Testing.Activities.Tests;

/// <summary>Counts its uses, so a test can prove that no constructor ran.</summary>
public sealed class WatchedException : Exception
{
    internal static int Created;
    public WatchedException(string message) : base(message) => Created++;
}

public sealed class BrokenException : Exception
{
    public BrokenException(string message) : base(message) => throw new InvalidOperationException("private " + message);
}

public sealed class TextlessException : Exception;

public sealed class ParameterException(int code) : Exception("Code " + code);

public abstract class AbstractException(string message) : Exception(message);

public sealed class GenericException<T>(string message) : Exception(message);

public sealed class NoException
{
    internal static int Created;
    public NoException(string _) => Created++;
}

internal sealed class HiddenException(string message) : Exception(message);

public sealed class InjectFaultTests
{
    private static SuperScope Scope(params Activity[] steps)
    {
        var scope = new SuperScope();
        foreach (var step in steps) scope.Activities.Add(step);
        return scope;
    }

    private static Exception? Run(TestJob job, Activity root) => Record.Exception(() => job.Run(root));

    [Fact]
    public void ItDoesNothingByDefault()
    {
        using var job = new TestJob();
        int before = WatchedException.Created;
        // Not even its inputs or its place matter then. The step can stay in a published process.
        Assert.Null(Run(job, new InjectFault { ExceptionType = typeof(WatchedException).FullName!, Times = -1 }));
        Assert.Null(Run(job, Scope(new InjectFault { ExceptionType = "no such type" })));
        Assert.Null(Record.Exception(() => WorkflowInvoker.Invoke(new InjectFault())));
        job.Settings[SuperExtensionsSettingKeys.TestProfile] = false;
        Assert.Null(Run(job, Scope(new InjectFault())));
        Assert.Equal(before, WatchedException.Created);
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("SUPER_EXTENSIONS_TEST_PROFILE", "true")]
    [InlineData("SUPER_EXTENSIONS_TEST_PROFILE", "false")]
    [InlineData("SUPER_DISABLED", "true")]
    public void AnEnvironmentCanOnlyTurnItOff(string variable, string value)
    {
        using var job = new TestJob(testProfile: value == "false" || variable == "SUPER_DISABLED");
        try
        {
            Environment.SetEnvironmentVariable(variable, value);
            Assert.Null(Run(job, Scope(new InjectFault())));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void TheTestProfileThrowsAndLogsTheTypeButNotTheMessage()
    {
        using var job = new TestJob("Orchestrator", testProfile: true);
        var error = Assert.IsType<InvalidOperationException>(Run(job, Scope(new InjectFault
        {
            ExceptionType = " System.InvalidOperationException ", Message = "synthetic-message"
        })));
        Assert.Equal("synthetic-message", error.Message);
        Assert.Contains(job.Warnings, warning => warning.Contains("SUPER-D023") && warning.Contains("not started by Studio"));
        Assert.Contains(job.Warnings, warning => warning.Contains("SUPER-D025") && warning.Contains("System.InvalidOperationException, 1 of 1"));
        Assert.DoesNotContain(job.Messages, message => message.Contains("synthetic-message"));

        error = null;
        Assert.Equal("Raised by Inject Fault.", Assert.IsType<TimeoutException>(Run(job, Scope(new InjectFault()))).Message);
    }

    [Fact]
    public void ItNeedsASuperScope()
    {
        using var job = new TestJob(testProfile: true);
        Assert.Contains("Super Scope", Assert.IsType<InvalidOperationException>(Run(job, new Sequence { Activities = { new InjectFault() } })).Message);
        Assert.IsType<TimeoutException>(Run(job, Scope(new Sequence { Activities = { new InjectFault() } })));
        Assert.Equal("Times", Assert.IsType<ArgumentOutOfRangeException>(Run(job, Scope(new InjectFault { Times = -1 }))).ParamName);
    }

    [Fact]
    public void ARetryReachesTheStepAfterTheLastFault()
    {
        using var job = new TestJob(testProfile: true);
        var done = new List<string>();
        var retry = new RetryWithBackoff
        {
            MaxAttempts = 4, InitialDelay = TimeSpan.FromMilliseconds(1),
            Body = new() { Handler = Scope(new InjectFault { Times = 2 }, new InjectFault { Times = 0 }, Note(done, "work")) }
        };

        Assert.Null(Run(job, new Sequence { Activities = { retry, Note(done, "end") } }));
        Assert.Equal(["work", "end"], done);
        Assert.Equal(2, job.Warnings.Count(warning => warning.Contains("SUPER-D025")));
        // The next run starts again.
        Assert.IsType<TimeoutException>(Run(job, Scope(new InjectFault())));
    }

    [Fact]
    public void EveryFaultIsInTheLog()
    {
        using var job = new TestJob(testProfile: true);
        var retry = new RetryWithBackoff
        {
            MaxAttempts = 6, InitialDelay = TimeSpan.FromMilliseconds(1), Body = new() { Handler = Scope(new InjectFault { Times = 5 }) }
        };
        Assert.Null(Run(job, retry));
        // Most Super diagnostics stop after three. A fault that nobody sees looks like a real failure.
        Assert.Equal(Enumerable.Range(1, 5).Select(i => $"{i} of 5"), job.Warnings.Where(warning => warning.Contains("SUPER-D025"))
            .Select(warning => warning.Split(", ")[1]));
    }

    [Fact]
    public async Task ParallelRunsCountOnTheirOwn()
    {
        var root = Scope(new InjectFault());
        var errors = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            using var job = new TestJob(testProfile: true);
            return Run(job, root);
        })));
        Assert.All(errors, error => Assert.IsType<TimeoutException>(error));
    }

    [Fact]
    public async Task AResumedJobCountsAgain()
    {
        using var job = new TestJob(testProfile: true);
        var caught = new List<Exception>();
        var turn = new Variable<int>("turn");
        var root = new Sequence
        {
            Variables = { turn },
            Activities =
            {
                new While(context => turn.Get(context) < 3)
                {
                    Body = new Sequence
                    {
                        Activities =
                        {
                            TestJob.Catch(Scope(new InjectFault()), caught),
                            new If(context => turn.Get(context) == 1) { Then = new WaitForSignal() },
                            new Assign<int> { To = turn, Value = new InArgument<int>(context => turn.Get(context) + 1) }
                        }
                    }
                }
            }
        };
        var store = new MemoryInstanceStore();
        var limit = TimeSpan.FromSeconds(30);
        WorkflowApplication Host(TaskCompletionSource reached)
        {
            var app = new WorkflowApplication(root) { InstanceStore = store };
            app.Extensions.Add(job.Runtime);
            app.Idle = _ => reached.TrySetResult();
            app.Completed = _ => reached.TrySetResult();
            app.Aborted = e => reached.TrySetException(e.Reason);
            return app;
        }
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Host(idle);
        first.Run(limit);
        await idle.Task.WaitAsync(limit);
        first.Unload(limit);
        Assert.Single(caught);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = Host(done);
        second.Load(first.Id, limit);
        second.ResumeBookmark(WaitForSignal.BookmarkName, null, limit);
        await done.Task.WaitAsync(limit);
        Assert.Equal(2, caught.Count);
    }

    private static AddToCollection<string> Note(List<string> target, string text) =>
        new() { Collection = new InArgument<ICollection<string>>(_ => target), Item = text };

    [Theory]
    [InlineData(typeof(TimeoutException), "text")]
    [InlineData(typeof(IOException), "text")]
    [InlineData(typeof(HttpRequestException), "text")]
    [InlineData(typeof(DataException), "text")]
    [InlineData(typeof(WatchedException), "text")]
    [InlineData(typeof(TaskCanceledException), "text")]
    public void ARealExceptionTypeGetsTheMessage(Type type, string message)
    {
        var fault = FaultFactory.Create(type.FullName, message);
        Assert.IsType(type, fault);
        Assert.Equal(message, fault.Message);
        Assert.Null(fault.InnerException);
    }

    [Fact]
    public void SpecialConstructorsWork()
    {
        Assert.Equal("text", Assert.IsType<BusinessRuleException>(FaultFactory.Create("UiPath.Core.BusinessRuleException", "text")).Message);
        // The constructor with one text takes a parameter name.
        Assert.Equal((null, "text"), Assert.IsType<ArgumentNullException>(FaultFactory.Create("System.ArgumentNullException", "text")) is var error
            ? (error.ParamName, error.Message) : default);
        Assert.IsType<TextlessException>(FaultFactory.Create(typeof(TextlessException).FullName, "text"));
        var broken = Assert.Throws<ArgumentException>(() => FaultFactory.Create(typeof(BrokenException).FullName, "text"));
        Assert.Contains("System.InvalidOperationException", broken.Message);
        Assert.DoesNotContain("private", broken.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("TimeoutException")]
    [InlineData("System.TimeoutException, System.Private.CoreLib")]
    [InlineData("System.Collections.Generic.List`1[[System.String]]")]
    [InlineData("System.TimeoutException[]")]
    [InlineData("System.TimeoutException&")]
    [InlineData("System..TimeoutException")]
    [InlineData("system.timeoutexception")]
    [InlineData("System.String")]
    [InlineData("System.Exception.")]
    [InlineData("System.StackOverflowException")]
    [InlineData("System.OutOfMemoryException")]
    [InlineData("System.InsufficientMemoryException")]
    [InlineData("System.AccessViolationException")]
    [InlineData("System.Threading.ThreadAbortException")]
    [InlineData("Super.Testing.Activities.Tests.NoException")]
    [InlineData("Super.Testing.Activities.Tests.HiddenException")]
    [InlineData("Super.Testing.Activities.Tests.AbstractException")]
    [InlineData("Super.Testing.Activities.Tests.ParameterException")]
    [InlineData("Super.Testing.Activities.Tests.GenericException`1")]
    public void OtherNamesAreErrors(string? name)
    {
        Assert.Contains("ExceptionType", Assert.Throws<ArgumentException>(() => FaultFactory.Create(name, "text")).Message);
        Assert.Equal(0, NoException.Created);
    }
}
