using System.Globalization;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.Diagnostics.Activities;

[Flags]
internal enum FlightTarget { None = 0, RobotLog = 1, File = 2, Sinks = 4 }

internal sealed class RecorderSettings
{
    internal const string Prefix = "Super.Diagnostics.FlightRecorder.";
    internal const int MaximumCount = 100_000;
    internal const int MaximumBytes = 8 * 1024 * 1024;
    internal const int TestCount = 10_000;
    internal const int TestBytes = 4 * 1024 * 1024;
    internal static readonly RecorderSettings Off = new();
    internal bool Enabled { get; init; }
    internal bool Arguments { get; init; }
    internal int Count { get; init; } = 100;
    internal int Bytes { get; init; } = 256 * 1024;
    internal FlightTarget Targets { get; init; } = FlightTarget.RobotLog;
    internal string? Directory { get; init; }
    internal int Files { get; init; } = 10;
    internal int Days { get; init; } = 7;
    internal FailureSettings? Failures { get; init; }
    /// <summary>A test asks for every activity, so an activity hidden by its capture level counts as dropped.</summary>
    internal bool WholeRun { get; init; }

    internal static RecorderSettings Test(Action<string> completed, int count, int bytes, bool arguments)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (count is < 1 or > MaximumCount) throw new ArgumentOutOfRangeException(nameof(count));
        if (bytes is < 4096 or > MaximumBytes) throw new ArgumentOutOfRangeException(nameof(bytes));
        return new() { Enabled = true, Count = count, Bytes = bytes, Arguments = arguments, Targets = FlightTarget.None,
            WholeRun = true };
    }

#pragma warning disable SUPEREXP001
    internal static RecorderSettings Read(IActivitiesSettingsReader? settings)
    {
        try
        {
            // A self-hosted caller may create the extension outside activation.
            var resolver = settings as IConfigurationResolver ?? new RunConfiguration(settings);
            if (resolver is RunConfiguration { Disabled: true } or RunConfiguration { Failed: true }) return Off;
            string? Value(string key, string? alias = null) =>
                resolver.Resolve(Prefix + key, environmentVariable: alias)?.GetValue();

            var failure = FailureSettings.Read(resolver);
            bool flight = Flag(Value("Enabled", "SUPER_FLIGHT_RECORDER"));
            // The project's test profile needs no second switch and no target. Workflows read the recording.
            bool test = resolver is RunConfiguration { TestProfile: true };
            if (!flight && failure == null && !test) return Off;
            var targets = FlightTarget.None;
            foreach (var target in flight ? (Value("Targets") ?? "RobotLog").Split(',') : Array.Empty<string>())
            {
                targets |= target.Trim().ToLowerInvariant() switch
                {
                    "robotlog" => FlightTarget.RobotLog,
                    "file" => FlightTarget.File,
                    "sinks" => FlightTarget.Sinks,
                    _ => throw new FormatException()
                };
            }

            string? directory = null;
            if (targets.HasFlag(FlightTarget.File))
            {
                // A workflow file or input cannot choose where to write and prune.
                var location = resolver.Resolve(Prefix + "Directory");
                directory = location?.GetValue();
                if (location?.Source is not (ConfigurationSource.Machine or ConfigurationSource.Environment) ||
                    string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
                    throw new FormatException();
            }
            return new()
            {
                Enabled = true,
                Failures = failure,
                WholeRun = test,
                Arguments = Flag(Value("CaptureArguments")),
                Count = Limit(Value("MaxTransitions"), test ? TestCount : 100, 1, MaximumCount),
                Bytes = Limit(Value("MaxBytes"), test ? TestBytes : 256 * 1024, 4096, MaximumBytes),
                Targets = targets,
                Directory = directory,
                Files = Limit(Value("MaxFiles"), 10, 1, 10000),
                Days = Limit(Value("RetentionDays"), 7, 1, 3650)
            };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Flight recording is disabled. Check the recorder settings and target directory.");
            return Off;
        }
    }
#pragma warning restore SUPEREXP001

    internal static bool Flag(string? text) =>
        text == null ? false : bool.TryParse(text, out bool result) ? result : throw new FormatException();

    internal static int Limit(string? text, int fallback, int min, int max)
    {
        if (text == null) return fallback;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) && limit >= min && limit <= max
            ? limit : throw new FormatException();
    }
}
