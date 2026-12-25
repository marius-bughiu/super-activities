namespace Super.Extensions;

/// <summary>
/// An AI call was refused, because the job or the process has used up a budget. A Try Catch can handle it, for example
/// to continue without AI or to postpone the transaction.
/// </summary>
/// <remarks>
/// This is an application error and not a business rule exception. The data of the transaction is correct, and the same
/// transaction can succeed when the budget is renewed. A business rule exception would fail it for good.
/// </remarks>
public sealed class AiBudgetExceededException : InvalidOperationException
{
    /// <summary>Budget that is reported when Super cannot read the configured budget.</summary>
    internal const string Unreadable = "configuration";

    /// <summary>Describes the budget that refused the call.</summary>
    /// <param name="budget">Name of the budget, for example <c>job.calls</c> or <c>process.units.AIU</c>.</param>
    /// <param name="limit">Configured limit.</param>
    /// <param name="used">What was used when the call was refused.</param>
    public AiBudgetExceededException(string budget, decimal limit, decimal used)
        : base(budget == Unreadable
            ? "Super could not read an AI budget, so it refuses AI calls. Check Super.Governance.AiBudget and Super.Governance.AiBudgetLimit."
            : FormattableString.Invariant($"The AI budget {budget} is used up: {used} of {limit}. Super counts AI use itself. This is not billing data."))
    {
        Budget = budget;
        Limit = limit;
        Used = used;
    }

    /// <summary>
    /// Name of the budget, for example <c>job.calls</c>, <c>process.units.AIU</c> or <c>job.cost.USD</c>. It is
    /// <c>configuration</c> if Super could not read the budget.
    /// </summary>
    public string Budget { get; }

    /// <summary>Configured limit.</summary>
    public decimal Limit { get; }

    /// <summary>What was used when the call was refused.</summary>
    public decimal Used { get; }
}
