namespace Super.Cli.Review;

internal enum ChangeKind { Added, Removed, Renamed, Moved, Changed }
internal enum ItemKind { Workflow, Argument, Variable, Import, Reference, Activity, Dependency, Setting, Object }
internal enum FileKind { Workflow, Project, ObjectRepository }
internal enum FileStatus { Added, Removed, Renamed, Changed }

/// <summary>One item that differs. An item that moved and changed is one entry with its properties.</summary>
internal sealed record ItemChange(ChangeKind Kind, ItemKind Item, string? Name)
{
    internal string? OldName { get; init; }
    /// <summary>The activity type, the argument type or the kind of object.</summary>
    internal string? Type { get; init; }
    internal string? IdRef { get; init; }
    internal string? OldIdRef { get; init; }
    internal int? Line { get; init; }
    internal int? OldLine { get; init; }
    /// <summary>The names of the activities around this one, from the outside to the inside.</summary>
    internal IReadOnlyList<string> Container { get; init; } = [];
    internal IReadOnlyList<string> OldContainer { get; init; } = [];
    internal IReadOnlyList<PropertyChange> Properties { get; init; } = [];
}

// Count: The activities or objects in an added or removed file.
internal sealed record FileDiff(FileKind Kind, FileStatus Status, string Path, string? OldPath, int? Count, IReadOnlyList<ItemChange> Changes);

// Before: Whether the first version could not be read.
internal sealed record Unreadable(string Path, bool Before, string Reason);

// Unchanged: Files with other bytes and the same content, for example after a layout change.
internal sealed record DiffReport(string Base, string Head, IReadOnlyList<FileDiff> Files, IReadOnlyList<string> Unchanged, IReadOnlyList<Unreadable> Skipped)
{
    internal int Changes => Files.Sum(file => Math.Max(file.Changes.Count, 1));
    // The order of super deps audit. A change stays a change if another file could not be read.
    internal int ExitCode => Files.Count > 0 ? 1 : Skipped.Count > 0 ? 3 : 0;
}
