namespace Super.Testing.Activities;

/// <summary>Project setting keys shared by Studio and the running workflow.</summary>
public static class TestingSettingKeys
{
    /// <summary>Studio category for snapshots.</summary>
    public const string Category = "Super.Testing";

    /// <summary>Folder of the golden files, relative to the project. Defaults to Snapshots.</summary>
    public const string SnapshotFolder = "Super.Testing.SnapshotFolder";

    /// <summary>
    /// When true, Verify Snapshot writes golden files instead of failing. Only Project Settings can turn it on, and
    /// only for a run that Studio started. False by default.
    /// </summary>
    public const string UpdateSnapshots = "Super.Testing.UpdateSnapshots";
}
