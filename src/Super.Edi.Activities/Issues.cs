using System.Data;

namespace Super.Edi.Activities;

/// <summary>Collects problems that do not stop the reader, such as a wrong count.</summary>
internal sealed class Issues
{
    private readonly HashSet<string> _references = new(StringComparer.Ordinal);
    private readonly List<(int Segment, string Id, int Element, string? Reference, string Message)> _found = [];

    /// <summary>Number of all problems. The table keeps the first ones, and at least one for every transaction.</summary>
    internal int Count { get; private set; }

    internal void Add(int segment, string id, int element, string? reference, string message)
    {
        Count++;
        // The workflow rejects the transactions of this table, so none of them may be missing.
        if (reference is not null && _references.Add(reference) || _found.Count < Limits.Issues) _found.Add((segment, id, element, reference, message));
    }

    internal void ThrowIfAny()
    {
        if (Count == 0) return;
        var (segment, id, element, _, message) = _found[0];
        throw EdiError.At(segment, id, element, message
            + (Count > 1 ? $" The input has {Count - 1} more problems." : "") + " Turn off FailOnIssues to get all problems in Issues.");
    }

    internal DataTable ToTable()
    {
        var table = new DataTable("Issues")
        {
            Columns = { { "Segment", typeof(int) }, { "SegmentId", typeof(string) }, { "Element", typeof(int) }, { "Reference", typeof(string) }, { "Message", typeof(string) } }
        };
        foreach (var (segment, id, element, reference, message) in _found)
            table.Rows.Add(segment, id, element > 0 ? element : DBNull.Value, (object?)reference ?? DBNull.Value, message);
        return table;
    }
}
