using System.Activities;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>The code that received an exception did not pass it on. <paramref name="Handler"/> is the key it was raised with.</summary>
internal sealed record CodeFaultHandled(string Handler, long Number);

// Coded runs have no workflow instance. CodedRun supplies the same records that CoreWF would and calls
// every member here under its own lock, so delivery stays serial as in a workflow.
internal sealed partial class ExtensionDispatchTrackingParticipant
{
    internal const string CodeRootId = "1";
    internal bool IsCode { get; private init; }
    internal SuperAttachPath AttachPath =>
        IsProvider ? SuperAttachPath.Provider : IsCode ? SuperAttachPath.Code : SuperAttachPath.Host;

    // Code passes no arguments. Capture counts as available so that no extension is reported as missing it.
    internal static ExtensionDispatchTrackingParticipant ForCode(Definition root, ExtensionRegistry? supplied,
        IActivitiesSettingsReader? projectSettings) =>
        new(root.Activity, captureArguments: true, supplied, projectSettings)
        {
            IsCode = true,
            _byId = new(StringComparer.Ordinal) { [root.Id] = root }
        };

    internal void Observe(object record, DateTime time) => TrackSafely(record, time);

    internal void Define(Definition item, Definition parent)
    {
        _byId![item.Id] = item;
        (_captureParents ??= new(ReferenceEqualityComparer.Instance))[item.Activity] = parent.Activity;
        if (parent.Activity is CodeScope) (_scopeChildren ??= new(StringComparer.Ordinal)).Add(item.Id);
    }

    internal void Forget(Definition item)
    {
        _byId!.Remove(item.Id);
        _captureParents?.Remove(item.Activity);
        _scopeChildren?.Remove(item.Id);
        _matches?.Remove(item.Activity);
        _policy?.Forget(item.Activity);
    }
}
