using Super.Extensions;

namespace Super.Diagnostics.Activities;

internal sealed record FailureSettings(string Directory, int Files, int Days, FaultDetailOptions Details,
    HashSet<string> Variables, bool Screenshot)
{
    internal const string Prefix = "Super.Diagnostics.FailureSnapshot.";

#pragma warning disable SUPEREXP001
    internal static FailureSettings? Read(IConfigurationResolver resolver)
    {
        try
        {
            // The workflow cannot authorize extra exception content, choose
            // where to write files or lower the operator's retention limits.
            string? Operator(string name)
            {
                var value = resolver.Resolve(Prefix + name);
                if (value == null) return null;
                if (value.Source is not (ConfigurationSource.Machine or ConfigurationSource.Environment or ConfigurationSource.Policy))
                    throw new FormatException();
                return value.GetValue();
            }

            if (!RecorderSettings.Flag(Operator("Enabled"))) return null;
            var directory = Operator("Directory");
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
                throw new FormatException();
            var names = (Operator("VariableNames") ?? string.Empty)
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (names.Length > 32 || names.Any(n => n.Length > 128)) throw new FormatException();
            return new(directory,
                RecorderSettings.Limit(Operator("MaxFiles"), 10, 1, 10000),
                RecorderSettings.Limit(Operator("RetentionDays"), 7, 1, 3650),
                new(RecorderSettings.Flag(Operator("IncludeMessages") ?? "true"),
                    RecorderSettings.Flag(Operator("IncludeStack") ?? "true")),
                new(names, StringComparer.Ordinal),
                RecorderSettings.Flag(Operator("IncludeScreenshotReference")));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Failure snapshots are disabled. Check machine or environment settings.");
            return null;
        }
    }
#pragma warning restore SUPEREXP001
}
