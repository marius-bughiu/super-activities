using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>Runs its body while no other job holds the same lock on the same server.</summary>
[DisplayName(Name)]
[Description("Runs its body in one job at a time across robots and machines.")]
public sealed class LockScope : CoordinationScope
{
    private const string Name = "Lock Scope";

    /// <summary>Creates a Lock Scope activity.</summary>
    public LockScope() => DisplayName = Name;

    /// <summary>Name that all competing jobs share. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(ResourceDescription)]
    public InArgument<string> Resource { get; set; } = new();

    private protected override (string, string?, int) Identify(NativeActivityContext context) =>
        ("lock", Resource.Get(context), 1);
}
