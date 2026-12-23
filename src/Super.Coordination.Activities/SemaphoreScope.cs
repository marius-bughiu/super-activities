using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>Runs its body while at most a given number of jobs hold the same semaphore on the same server.</summary>
[DisplayName(Name)]
[Description("Runs its body in a limited number of jobs at a time across robots and machines.")]
public sealed class SemaphoreScope : CoordinationScope
{
    internal const string MaxHoldersDescription = "How many jobs may run the body at the same time, from 1 to 100. Use the same value in every workflow.";
    private const string Name = "Semaphore Scope";

    /// <summary>Creates a Semaphore Scope activity.</summary>
    public SemaphoreScope() => DisplayName = Name;

    /// <summary>Name that all competing jobs share. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(ResourceDescription)]
    public InArgument<string> Resource { get; set; } = new();

    /// <summary>How many jobs may run the body at the same time, from 1 to 100. Defaults to two.</summary>
    [Description(MaxHoldersDescription)]
    public InArgument<int> MaxHolders { get; set; } = 2;

    private protected override (string, string?, int) Identify(NativeActivityContext context)
    {
        var permits = MaxHolders.Get(context);
        return permits is >= 1 and <= 100
            ? ("semaphore", Resource.Get(context), permits)
            : throw new ArgumentOutOfRangeException(nameof(MaxHolders), "Use 1 to 100 holders.");
    }
}
