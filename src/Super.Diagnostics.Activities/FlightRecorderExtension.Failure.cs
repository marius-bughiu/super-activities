using System.Activities;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

public sealed partial class FlightRecorderExtension
{
    private static readonly JsonSerializerOptions FailureJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly (string FilePath, string Json, bool Saved) NotSaved = (string.Empty, string.Empty, false);

    private void PublishFault(ExtensionDispatchTrackingParticipant owner, RunContext run, FlightSnapshot snapshot,
        DateTime time, string reason)
    {
        if (_settings.Failures is { } settings && owner.CurrentFault?.Key.Saved != true)
            WriteFailure(owner, run, snapshot, settings, owner.CurrentFault, reason, time, null, null);
        Publish(owner, run, snapshot, time);
    }

    internal static (string FilePath, string Json, bool Saved) SaveFailure(ActivityContext context, Exception? failure,
        Dictionary<string, object>? variables, string? screenshot)
    {
        var owner = SuperExtensions.TryDispatcherFor(context);
        if (owner == null || Active(owner) is not { } recorder || recorder._settings.Failures is not { } settings)
            return NotSaved;
        using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        var run = owner.ContextFor(context.WorkflowInstanceId);
        var evidence = owner.PendingEvidence(failure);
        // Never read a manually supplied exception's Message, StackTrace or Data.
        // Only a tracked fault carries the original source's privacy decision.
        if (evidence?.Key.Saved == true) return NotSaved;
        return WriteFailure(owner, run, recorder.For(run).Snapshot(run, "manual"), settings, evidence,
            "manual", DateTime.UtcNow, variables, screenshot);
    }

    private static (string FilePath, string Json, bool Saved) WriteFailure(ExtensionDispatchTrackingParticipant owner,
        RunContext run, FlightSnapshot snapshot, FailureSettings settings, FaultEvidence? evidence, string reason,
        DateTime time, Dictionary<string, object>? variables, string? screenshot)
    {
        try
        {
            var bytes = BuildSnapshot(owner, run, snapshot, settings, evidence, reason, time, variables, screenshot);
            string path = FlightFiles.WriteFailure(settings.Directory, bytes, settings.Files, settings.Days, DateTime.UtcNow);
            if (evidence != null) evidence.Key.Saved = true;
            DiagnosticLog.TrySummary(owner.Configuration?.Runtime,
                $"Failure snapshot {Path.GetFileName(path)} workflow={run.WorkflowInstanceId:D}");
            return (path, reason == "manual" ? Encoding.UTF8.GetString(bytes) : string.Empty, true);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not save the failure snapshot. Check storage and permissions.");
            return NotSaved;
        }
    }

    private static byte[] BuildSnapshot(ExtensionDispatchTrackingParticipant owner,
        RunContext run, FlightSnapshot snapshot, FailureSettings settings, FaultEvidence? evidence,
        string reason, DateTime time, Dictionary<string, object>? variables, string? screenshot)
    {
        var policy = owner.Policy.Redaction;
        if (evidence is { Truncated: true } && evidence.Key.SensitiveValueCount != (owner.Configuration?.SensitiveValueCount ?? 0))
        {
            // A Catch can read another secret. Keep the occurrence key for deduplication
            // but withhold all text. A part that was cut under the old set shows nothing below.
            evidence = new(evidence.Key, evidence.Time, "unavailable", [], [], true);
        }
        // The policy has filtered every text before, but a handler can have read a secret since then.
        string? Safe(string? value) => value == null ? null : policy.Redact(owner.Scrub(value));
        string Label(string value) => Safe(value) ?? ValueRedaction.RedactedValue;
        bool truncated = evidence?.Truncated ?? false;
        string? Clip(string? value)
        {
            if (value == null || value.Length <= 512) return value;
            truncated = true;
            return value[..(char.IsHighSurrogate(value[511]) ? 511 : 512)];
        }

        // Include only a base file name supplied by the executor. A definition
        // path within this workflow cannot describe separate invoked instances.
        string? SourceLocation(string? value) => Safe(value) == value ? value : null;
        string? file = run.WorkflowFileUnchanged
            ? SourceLocation(run.WorkflowFilePath)?.Replace('\\', '/').Split('/').Last() : null;
        if (string.IsNullOrWhiteSpace(file) || file.Length > 512 || !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            file = null;
        var frames = (evidence?.Path ?? []).Select(frame => new
        {
            frame.DefinitionId, frame.InstanceId,
            DisplayName = Label(frame.DisplayName), ActivityType = Label(frame.ActivityType),
            WorkflowFile = file,
            WorkflowFileUnavailable = file == null ? "Workflow file missing or filtered" : null,
            IdRef = SourceLocation(frame.IdRef),
            IdRefUnavailable = SourceLocation(frame.IdRef) == null ? "Designer metadata missing or filtered" : null
        }).ToArray();
        var exceptions = (evidence?.Causes ?? []).Select(cause => new
        {
            Type = Label(cause.Type), Message = Safe(cause.Message), Stack = cause.Stack.Select(Label).ToArray(), cause.Parent
        }).ToArray();

        using var history = JsonDocument.Parse(snapshot.Json);
        // Reuse only already filtered captured arguments retained for the
        // faulting instance. Never query the host for variables or raw values.
        var arguments = new Dictionary<string, string>();
        if (frames.LastOrDefault()?.InstanceId is { } id)
        {
            foreach (var step in history.RootElement.GetProperty("transitions").EnumerateArray())
            {
                if (step.GetProperty("instanceId").GetString() != id) continue;
                foreach (var property in step.GetProperty("arguments").EnumerateObject())
                    if (arguments.Count < 32 || arguments.ContainsKey(property.Name))
                        arguments[property.Name] = property.Value.GetString()!;
            }
        }

        var values = new Dictionary<string, string>();
        if (variables != null && settings.Variables.Count > 0)
        {
            // Withhold the entire input on overflow. A later Key or Name
            // entry could otherwise change the sensitivity of an earlier Value.
            if (variables.Count > 256) truncated = true;
            else
            {
                var input = variables.Select(item => new KeyValuePair<string, object?>(item.Key, item.Value)).ToArray();
                bool withhold = policy.PairWithholdsValue(input);
                var allowed = input.Where(item => settings.Variables.Contains(item.Key) &&
                    (!withhold || !item.Key.Equals("Value", StringComparison.OrdinalIgnoreCase)) &&
                    item.Value is null or string or bool or char or byte or sbyte or short or ushort or int or uint
                        or long or ulong or float or double or decimal or DateTime or DateTimeOffset or Guid or TimeSpan);
                foreach (var (key, value) in policy.WriteProperties(allowed, policy.Format))
                    values[key] = Clip(Label(value))!;
            }
        }

        string? reference = null;
        if (settings.Screenshot && screenshot is { Length: > 4 and <= 128 } &&
            (screenshot.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
             screenshot.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) &&
            screenshot[..^4].All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_') &&
            !policy.IsSensitiveName("ScreenshotReference") && policy.Redact(screenshot) == screenshot && Safe(screenshot) == screenshot)
            reference = screenshot;

        string? EnvironmentField(string name, string? value) =>
            value == null || policy.IsSensitiveName(name) ? null : Clip(Safe(policy.Redact(value)));

        var entry = Assembly.GetEntryAssembly();
        string? robotVersion = entry?.GetName().Name is "UiPath.Executor" or "UiRobot" or "UiPath.Robot"
            ? SuperAttacher.InformationalVersion(entry) : null;
        string session = OperatingSystem.IsWindows()
            ? (Environment.UserInteractive ? "interactive" : "noninteractive") : "unknown";
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Type = TelemetrySchema.Prefix + "diagnostics.failure", SchemaVersion = "1.0.0",
            Reason = reason, EventTime = evidence?.Time ?? time,
            run.WorkflowInstanceId, run.JobId, run.TraceId, ProcessName = Clip(Safe(run.ProcessName)),
            ProcessVersion = Clip(Safe(run.ProcessVersion)),
            Environment = new
            {
                RobotVersion = EnvironmentField("robotVersion", robotVersion),
                Os = EnvironmentField("os", RuntimeInformation.OSDescription) ?? ValueRedaction.RedactedValue,
                SessionType = EnvironmentField("sessionType", session) == session ? session : "unknown",
                DotNetVersion = EnvironmentField("dotNetVersion", run.DotNetVersion) ?? ValueRedaction.RedactedValue
            },
            SourceStatus = evidence?.Status ?? "unavailable",
            ActivityPath = frames, Exceptions = exceptions, Arguments = arguments, Variables = values,
            ScreenshotReference = reference, Truncated = truncated, FlightRecorder = history.RootElement
        }, FailureJson);
    }
}
