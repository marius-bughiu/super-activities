namespace Super.Extensions;

/// <summary>
/// Attach outcome per workflow run, so one workflow can't overwrite another's status in a shared
/// process. Bounded: only the most recent runs are kept.
/// </summary>
internal static class AttachStatusStore
{
    internal const int Capacity = 256;

    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, SuperAttachStatus> ByRun = new();
    private static readonly Queue<Guid> Order = new();

    // Kept only for callers of the legacy last-result API.
    internal static SuperAttachStatus? Last { get; set; }

    public static void Set(Guid workflowInstanceId, SuperAttachStatus status)
    {
        lock (Gate)
        {
            if (!ByRun.ContainsKey(workflowInstanceId))
            {
                Order.Enqueue(workflowInstanceId);
                while (Order.Count > Capacity)
                {
                    ByRun.Remove(Order.Dequeue());
                }
            }
            ByRun[workflowInstanceId] = status;
            Last = status;
        }
    }

    public static SuperAttachStatus? Get(Guid workflowInstanceId)
    {
        lock (Gate)
        {
            return ByRun.TryGetValue(workflowInstanceId, out var status) ? status : null;
        }
    }
}
