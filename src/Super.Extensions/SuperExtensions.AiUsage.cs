using System.Activities;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>Call it in an activity right before each AI call. Without Super Initialize it does nothing.</summary>
    /// <exception cref="AiBudgetExceededException">A budget of the job or the process is used up.</exception>
    internal static void EnsureAiBudget(ActivityContext context) => TryDispatcherFor(context)?.EnsureAiBudget(context.ActivityInstanceId);

    /// <summary>The AI usage of this run, or null if nothing counts it.</summary>
    internal static AiUsage? ReadAiUsage(ActivityContext context) => TryDispatcherFor(context)?.ReadAiUsage();
}
