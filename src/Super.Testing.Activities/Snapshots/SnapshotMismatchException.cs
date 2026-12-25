using System.Runtime.Serialization;

namespace Super.Testing.Activities;

/// <summary>
/// The value differs from its golden file. The message names only the snapshot, because UiPath logs messages.
/// <see cref="Diff"/> has the details and can be personal data.
/// </summary>
[Serializable]
public sealed class SnapshotMismatchException : Exception
{
    internal SnapshotMismatchException(string message, string diff) : base(message) => Diff = diff;

    /// <summary>The differences, one line each.</summary>
    public string Diff { get; }

    // The workflow engine can persist an exception that a Catch block holds.
    private SnapshotMismatchException(SerializationInfo info, StreamingContext context) : base(info, context) =>
        Diff = info.GetString(nameof(Diff)) ?? "";

    /// <summary>Keeps the diff when a host persists a Catch block.</summary>
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(Diff), Diff);
    }
}
