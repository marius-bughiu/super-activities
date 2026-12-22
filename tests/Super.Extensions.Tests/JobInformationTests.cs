using System.Reflection;
using UiPath.Api.Attributes;
using UiPath.Robot.Activities.Api;
using Xunit;
using static UiPath.Robot.Activities.Api.ExecutorFeatureKeys;

namespace Super.Extensions.Tests;

public sealed class JobInformationTests
{
    [Fact]
    public void MissingBaseFeatureSkipsEvenTheJobGetter()
    {
        Assert.Same(JobInformation.Empty, JobInformation.Read(null));
        var host = JobRuntime.Create(RunningJobInformationV9);
        Assert.Same(JobInformation.Empty, JobInformation.Read(host.Executor));
        Assert.False(host.JobRequested);
        Assert.Empty(host.Reads);
    }

    [Fact]
    public void MissingOrUnavailableJobLeavesAnEmptySnapshot()
    {
        var host = JobRuntime.Create(RunningJobInformation);
        host.ThrowOn = RunningJobInformation;
        Assert.Same(JobInformation.Empty, JobInformation.Read(host.Executor));
        Assert.False(host.JobRequested);
        host.ThrowOn = nameof(IExecutorRuntime.RunningJobInformation);
        Assert.Same(JobInformation.Empty, JobInformation.Read(host.Executor));
        Assert.True(host.JobRequested);
        host.ThrowOn = null;
        host.JobInformation = null;
        Assert.Same(JobInformation.Empty, JobInformation.Read(host.Executor));
    }

    [Fact]
    public void BaseFeatureIncludesOnlyTheOriginalFourFields()
    {
        var host = JobRuntime.Create(RunningJobInformation);
        var snapshot = JobInformation.Read(host.Executor);
        Assert.Equal(host.JobId, snapshot.JobId);
        Assert.Equal(host.ProcessName, snapshot.ProcessName);
        Assert.Equal("1.2.3", snapshot.ProcessVersion);
        Assert.Equal("Main.xaml", snapshot.WorkflowFilePath);
        Assert.Null(snapshot.InitiatedBy);
        Assert.Null(snapshot.ProjectDirectory);
        Assert.Null(snapshot.TargetFramework);
        Assert.Null(snapshot.ProcessKey);
        Assert.Null(snapshot.ProjectId);
        Assert.Null(snapshot.IsChildExecutor);
        Assert.Null(snapshot.ResumeSuspended);
        Assert.Equal(4, host.Reads.Count);
    }

    [Theory]
    [InlineData(RunningJobInformationV2)]
    [InlineData(RunningJobInformationV7)]
    [InlineData(RunningJobInformationV8)]
    [InlineData(RunningJobInformationV9)]
    public void OnlyReadsFieldsForAdvertisedKeys(string feature)
    {
        var host = JobRuntime.Create(RunningJobInformation, feature);
        host.ProjectDirectory = "Project";
        var snapshot = JobInformation.Read(host.Executor);
        Assert.Equal(feature == RunningJobInformationV2 ? "Studio" : null, snapshot.InitiatedBy);
        Assert.Equal(feature == RunningJobInformationV7 ? "Project" : null, snapshot.ProjectDirectory);
        Assert.Equal(feature == RunningJobInformationV8 ? "Portable" : null, snapshot.TargetFramework);
        Assert.Equal(feature == RunningJobInformationV9 ? "Order.Entry" : null, snapshot.ProcessKey);
        Assert.Equal(feature == RunningJobInformationV9 ? "order-project" : null, snapshot.ProjectId);
        Assert.Equal(feature == RunningJobInformationV9 ? true : (bool?)null, snapshot.ResumeSuspended);
        Assert.Equal(feature == RunningJobInformationV9 ? false : (bool?)null, snapshot.IsChildExecutor);

        // Check the actual SDK metadata too. A guard that merely swallows a failing getter
        // must not quietly read unsupported fields or the executor's internal argument bag.
        Assert.Equal(feature == RunningJobInformationV9 ? 8 : 5, host.Reads.Count);
        foreach (var name in host.Reads)
        {
            var member = typeof(IRunningJobInformation).GetProperty(name)!;
            if (member.GetCustomAttribute<FeatureRequirementAttribute>() is { } requirement)
                Assert.Equal(feature, requirement.FeatureKey);
        }
    }

    [Fact]
    public void IdentityLabelsAreExplicitEvenWhenTheSdkAdvertisesTheCorrespondingFields()
    {
        var host = JobRuntime.Create(RunningJobInformation, RunningJobInformationV3, RunningJobInformationV5);
        JobInformation.Read(host.Executor);
        foreach (var (name, feature) in new[]
        {
            (nameof(IRunningJobInformation.FolderId), RunningJobInformationV3),
            (nameof(IRunningJobInformation.FolderName), RunningJobInformationV3),
            (nameof(IRunningJobInformation.RobotName), RunningJobInformationV3),
            (nameof(IRunningJobInformation.TenantName), RunningJobInformationV3),
            (nameof(IRunningJobInformation.OrganizationId), RunningJobInformationV5)
        })
        {
            var member = typeof(IRunningJobInformation).GetProperty(name)!;
            Assert.Equal(feature, member.GetCustomAttribute<FeatureRequirementAttribute>()?.FeatureKey);
            Assert.DoesNotContain(name, host.Reads);
        }
    }

    [Fact]
    public void AFailingProbeOrGetterLeavesOtherFieldsIntact()
    {
        var host = JobRuntime.Create(RunningJobInformation, RunningJobInformationV2, RunningJobInformationV9);
        host.JobId = Guid.Empty;
        host.ThrowOn = RunningJobInformationV2;
        var unavailable = JobInformation.Read(host.Executor);
        Assert.Null(unavailable.JobId);
        Assert.Null(unavailable.InitiatedBy);
        Assert.DoesNotContain(nameof(IRunningJobInformation.InitiatedBy), host.Reads);
        Assert.True(unavailable.ResumeSuspended);

        host.ThrowOn = nameof(IRunningJobInformation.IsChildExecutor);
        var snapshot = JobInformation.Read(host.Executor);
        Assert.Null(snapshot.IsChildExecutor);
        Assert.True(snapshot.ResumeSuspended);
        Assert.Equal("Studio", snapshot.InitiatedBy);
    }
}

public class JobRuntime : RecordingExecutorRuntime
{
    private readonly HashSet<string> _features = new();
    public Guid JobId { get; set; } = Guid.NewGuid();
    public string ProcessName { get; set; } = "Order entry";
    public string? ProjectDirectory { get; set; }
    public string? ThrowOn { get; set; }
    public List<string> Reads { get; } = [];
    public bool JobRequested { get; private set; }
    public IExecutorRuntime Executor => (IExecutorRuntime)(object)this;

    public static JobRuntime Create(params string[] features)
    {
        var host = (JobRuntime)DispatchProxy.Create<IExecutorRuntime, JobRuntime>();
        host._features.UnionWith(features);
        host.JobInformation = DispatchProxy.Create<IRunningJobInformation, Job>();
        ((Job)host.JobInformation).Host = host;
        return host;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
            return key == ThrowOn ? throw new MissingMethodException() : _features.Contains(key);
        if (targetMethod?.Name == "get_" + nameof(IExecutorRuntime.RunningJobInformation))
        {
            JobRequested = true;
            if (ThrowOn == nameof(IExecutorRuntime.RunningJobInformation)) throw new NotSupportedException();
        }
        return base.Invoke(targetMethod, args);
    }

    public class Job : DispatchProxy
    {
        public JobRuntime Host { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var name = targetMethod!.Name["get_".Length..];
            Host.Reads.Add(name);
            if (name == Host.ThrowOn) throw new MissingMethodException();
            return name switch
            {
                nameof(IRunningJobInformation.JobId) => Host.JobId,
                nameof(IRunningJobInformation.ProcessName) => Host.ProcessName,
                nameof(IRunningJobInformation.ProcessVersion) => "1.2.3",
                nameof(IRunningJobInformation.WorkflowFilePath) => "Main.xaml",
                nameof(IRunningJobInformation.InitiatedBy) => "Studio",
                nameof(IRunningJobInformation.ProjectDirectory) => Host.ProjectDirectory,
                nameof(IRunningJobInformation.TargetFramework) => ProjectTargetFramework.Portable,
                nameof(IRunningJobInformation.ProcessKey) => "Order.Entry",
                nameof(IRunningJobInformation.ProjectId) => "order-project",
                nameof(IRunningJobInformation.ResumeSuspended) => true,
                nameof(IRunningJobInformation.IsChildExecutor) => false,
                _ => throw new NotSupportedException(name)
            };
        }
    }
}
