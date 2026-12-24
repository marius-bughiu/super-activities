using UiPath.Activities.Api.Base;

namespace Super.Extensions;

internal static class OutboundSettings
{
    internal static HttpProfileSettings Read(IActivitiesSettingsReader? settings, bool optional = false)
    {
        var run = settings as RunConfiguration ?? new RunConfiguration(project: settings);
        if (run.Disabled || run.Failed && !run.AwaitsLevel) throw HttpProfileSettings.Invalid();
#pragma warning disable SUPEREXP001
        return HttpProfileSettings.Read(optional ? run.Optional : run, environmentPassword: false);
#pragma warning restore SUPEREXP001
    }

    internal static string Validate(string? json) =>
        (json != null && RedactionSettings.IsAsset(json)) || HttpProfileSettings.IsValid(json)
            ? string.Empty
            : "Enter a valid outbound HTTP settings object or asset:Name.";
}
