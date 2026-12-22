namespace Super.Extensions;

/// <summary>
/// Opts an extension into caching successful <see cref="IActivityExtension.AppliesTo"/> answers
/// for each activity definition in a dispatcher. Implement only if both true and false answers
/// stay valid across callbacks and loop iterations. A new run or a new binding at Super Initialize
/// starts with an empty cache. A check that throws can be retried on the next record.
/// </summary>
public interface IStaticActivityFilter : IActivityExtension
{
}
