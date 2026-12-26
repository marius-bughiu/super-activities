using System.Text.Json;

namespace Super.Governance.Activities;

/// <summary>
/// What the budgets of a job see: the totals of all its workflow instances and coded runs in this process, with those
/// from before a suspension, and the budgets that were already reported. A run without a job key has one of its own.
/// </summary>
internal sealed class JobUsage
{
    // An executor runs one job. A service that hosts workflows can run more, and a job can start runs one after the
    // other, so nothing says when its last run has ended.
    private const int MaxJobs = 256;
    private static readonly List<(Guid Job, JobUsage Usage)> Recent = new();

    private readonly object _gate = new();
    private readonly AiTotals _total = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    internal static JobUsage For(Guid job)
    {
        lock (Recent)
        {
            int found = Recent.FindIndex(item => item.Job == job);
            var entry = found >= 0 ? Recent[found] : (job, new());
            if (found >= 0) Recent.RemoveAt(found);
            else if (Recent.Count == MaxJobs) Recent.RemoveAt(0);
            Recent.Add(entry);
            return entry.Item2;
        }
    }

    internal void Add(AiTotals used)
    {
        lock (_gate) _total.Add(used);
    }

    internal decimal Used(string measure)
    {
        lock (_gate) return _total.Used(measure);
    }

    /// <summary>True for the first report of a budget.</summary>
    /// <param name="budget">Name of the budget. One that is renewed adds its period after a space.</param>
    internal bool Report(string budget)
    {
        lock (_gate)
        {
            if (!_reported.Add(budget)) return false;
            // Only the current period can be reported again.
            if (budget.IndexOf(' ') is > 0 and var end)
                _reported.RemoveWhere(name => name != budget && name.StartsWith(budget[..(end + 1)], StringComparison.Ordinal));
            return true;
        }
    }

    /// <summary>Text for the part after a suspension. Null if there is nothing to keep.</summary>
    internal string? Save()
    {
        lock (_gate) return _total.IsEmpty && _reported.Count == 0 ? null
            : JsonSerializer.Serialize(new Saved(_total.Write(), _reported.OrderBy(static name => name, StringComparer.Ordinal).ToArray()));
    }

    /// <summary>Go on from the saved text of any workflow of the job. Damaged text counts as nothing.</summary>
    internal void Continue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            if (JsonSerializer.Deserialize<Saved>(text) is not { } saved) return;
            lock (_gate)
            {
                // The text has the totals of the whole job. If this process still knows them, they must not count twice.
                if (AiTotals.Read(saved.Total) is { } total) _total.Raise(total);
                _reported.UnionWith(saved.Reported?.OfType<string>() ?? []);
            }
        }
        catch (JsonException) { }
    }

    private sealed record Saved(string? Total, string[]? Reported);
}
