using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Clears OAuth tokens from executor memory and optionally the current Windows user’s disk cache.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Clears OAuth tokens from executor memory and optionally the current Windows user’s disk cache.")]
public sealed partial class ClearTokenCache : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Clear Token Cache";

    /// <summary>Creates a Clear Token Cache activity.</summary>
    public ClearTokenCache() => DisplayName = DefaultDisplayName;

    internal const string ClearDiskDescription = "Delete the current Windows user’s cache file as well as clearing executor memory. Defaults to false.";

    /// <summary>Delete the current Windows user’s cache file as well as clearing executor memory. Defaults to false.</summary>
    [Description(ClearDiskDescription)]
    public InArgument<bool>? ClearDisk { get; set; } = new();

    internal const string ClearedDescription = "True when clearing completed. Other executor processes can still have tokens in memory.";

    /// <summary>True when clearing completed. Other executor processes can still have tokens in memory.</summary>
    [Description(ClearedDescription)]
    public OutArgument<bool>? Cleared { get; set; } = new();
}
