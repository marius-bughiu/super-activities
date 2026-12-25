using System.Reflection;
using Super.Shared;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class DeviceAuthorizationTests
{
    [Theory]
    [InlineData(true, "Attended", "Assistant", true)]
    [InlineData(true, "Attended", "Studio", true)]
    [InlineData(false, "Attended", "Assistant", false)]
    [InlineData(true, "Unattended", "Assistant", false)]
    [InlineData(true, null, "Assistant", false)]
    [InlineData(true, "Attended", "Orchestrator", false)]
    [InlineData(true, "Attended", "CommandLine", false)]
    [InlineData(true, "Attended", "RobotAPI", false)]
    [InlineData(true, "Attended", null, false)]
    public void RequiresALocalInteractiveLaunchAndAnAttendedLicense(bool interactive, string? license,
        string? origin, bool allowed)
    {
        var runtime = Host(license, origin);
        Assert.Equal(allowed, DeviceAuthorization.Allowed(runtime, interactive));
    }

    [Theory]
    [InlineData("RunningJobInformationV1")]
    [InlineData("RunningJobInformationV2")]
    [InlineData("RunningJobInformationV3")]
    public void DoesNotReadUnsupportedJobFields(string missing)
    {
        var runtime = Host("Attended", "Assistant");
        var data = (Runtime)runtime;
        data.Missing = missing;
        Assert.False(DeviceAuthorization.Allowed(runtime, true));
        Assert.False(data.ReadJob);
    }

    [Fact]
    public void MissingHostOrFailingGetterDoesNotAuthorizeAPrompt()
    {
        Assert.False(DeviceAuthorization.Allowed(null, true));
        var host = Host("Attended", "Assistant");
        ((Runtime)host).Job = null;
        Assert.False(DeviceAuthorization.Allowed(host, true));
    }

    [Theory]
    [InlineData(true, 1, null)]
    [InlineData(true, 32000, null)] // The dialog timed out. The user may still be signing in.
    [InlineData(true, 2, "access_denied")]
    [InlineData(false, 0, "attended")]
    public void OnlyCancelDeclinesAndAFailedDialogIsNotBlamedOnTheUser(bool shown, uint response, string? expected)
    {
        var error = Record.Exception(() => DeviceAuthorization.CheckResponse(shown, response));
        if (expected == null) Assert.Null(error);
        else Assert.Contains(expected, Assert.IsType<OAuthFailure>(error).Message);
    }

    private static IExecutorRuntime Host(string? license, string? origin)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, Runtime>();
        var job = DispatchProxy.Create<IRunningJobInformation, Job>();
        ((Job)job).License = license;
        ((Job)job).Origin = origin;
        ((Runtime)runtime).Job = job;
        return runtime;
    }

    public class Runtime : DispatchProxy
    {
        public string? Missing { get; set; }
        public bool ReadJob { get; set; }
        public IRunningJobInformation? Job { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "HasFeature" && args is [string key]) return key != Missing;
            if (method?.Name == "get_RunningJobInformation")
            {
                ReadJob = true;
                return Job ?? throw new InvalidOperationException();
            }
            throw new NotSupportedException();
        }
    }

    public class Job : DispatchProxy
    {
        public string? License { get; set; }
        public string? Origin { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_InitiatedBy" => Origin,
            "get_LicenseType" => License,
            _ => throw new NotSupportedException()
        };
    }
}
