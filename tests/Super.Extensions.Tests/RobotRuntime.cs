using System.Reflection;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions.Tests;

/// <summary>
/// Robot host stand-in that records what Super logs. Create it with
/// <c>DispatchProxy.Create&lt;IExecutorRuntime, RecordingExecutorRuntime&gt;()</c>.
/// </summary>
public class RecordingExecutorRuntime : DispatchProxy
{
    public List<string> Messages { get; } = new();

    /// <summary>Every logged line with its level.</summary>
    public List<(System.Diagnostics.TraceEventType Level, string Message)> Entries { get; } = new();

    /// <summary>Called with each message before it counts. It can block like a Robot log that hangs.</summary>
    public Action<string>? Logging { get; set; }

    /// <summary>What the runtime returns as the run's project settings, as the Robot does.</summary>
    public IActivitiesSettingsReader? Settings { get; set; }

    /// <summary>What the runtime returns as the running job's information.</summary>
    public IRunningJobInformation? JobInformation { get; set; }

    /// <summary>The Robot also has the fields that version 24.2 added.</summary>
    public bool NewestJobInformation { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
            return key == ExecutorFeatureKeys.Settings || key == ExecutorFeatureKeys.LogMessage ||
                (JobInformation != null && (key == ExecutorFeatureKeys.RunningJobInformation || key == ExecutorFeatureKeys.RunningJobInformationV7 ||
                    NewestJobInformation && key == ExecutorFeatureKeys.RunningJobInformationV9));

        if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage) && args?.Length > 0 && args[0] is LogMessage message)
        {
            Logging?.Invoke(message.Message);
            // Sinks write their warnings on threads of their own.
            lock (Messages)
            {
                Messages.Add(message.Message);
                Entries.Add((message.EventType, message.Message));
            }
        }

        if (targetMethod?.Name == "get_" + nameof(IExecutorRuntime.Settings))
        {
            return Settings;
        }

        if (targetMethod?.Name == "get_" + nameof(IExecutorRuntime.RunningJobInformation))
        {
            return JobInformation;
        }

        var returnType = targetMethod?.ReturnType;
        return returnType is not null && returnType.IsValueType && returnType != typeof(void)
            ? Activator.CreateInstance(returnType)
            : null;
    }
}

/// <summary>Robot access provider with configurable feature flags, endpoint and token failures.</summary>
public class OrchestratorRobot : RecordingExecutorRuntime
{
    internal const string Private = "private-fixture-value";
    internal Access Provider { get; } = new();
    internal bool GetterRead { get; private set; }
    internal string? ThrowOn { get; set; }
    private readonly HashSet<string> _features = [];

    internal static OrchestratorRobot Create(params string[] features)
    {
        var robot = (OrchestratorRobot)DispatchProxy.Create<IExecutorRuntime, OrchestratorRobot>();
        robot._features.UnionWith(features);
        return robot;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
        {
            if (ThrowOn == key) throw new InvalidOperationException(Private);
            if (_features.Contains(key)) return true;
        }
        if (method?.Name == "get_" + nameof(IExecutorRuntime.AccessProvider))
        {
            GetterRead = true;
            if (ThrowOn == nameof(IExecutorRuntime.AccessProvider)) throw new InvalidOperationException(Private);
            return Provider;
        }
        return base.Invoke(method, args);
    }

    internal sealed class Access : IAccessProvider
    {
        internal string? ResourceScope { get; private set; }
        internal CancellationToken? ResourceToken { get; private set; }
        internal Func<Task<string>> Resource { get; set; } = () => throw new InvalidOperationException(Private);
        internal Exception? TokenError { get; set; }
        internal List<(string Scope, bool Force, CancellationToken? Cancellation)> Tokens { get; } = [];

        public Task<string> GetResourceUrl(string scope, CancellationToken cancellationToken)
        {
            ResourceToken = cancellationToken;
            return GetResourceUrl(scope);
        }

        public Task<string> GetResourceUrl(string scope)
        {
            ResourceScope = scope;
            return Resource();
        }

        public Task<string> GetAccessToken(string scope, bool force, CancellationToken cancellationToken) =>
            Token(scope, force, cancellationToken);

        public Task<string> GetAccessToken(string scope, bool force) => Token(scope, force, null);

        private Task<string> Token(string scope, bool force, CancellationToken? token)
        {
            Tokens.Add((scope, force, token));
            if (TokenError != null) throw TokenError;
            return Task.FromResult(force ? "fresh" : "first");
        }
    }
}
