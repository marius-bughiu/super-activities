using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>Moves the events of one list to the destinations of this run.</summary>
/// <param name="Events">The list.</param>
/// <param name="Records">Maps its records.</param>
/// <param name="Delivery">Returns true when every destination has confirmed the records.</param>
/// <param name="Checkpoint">Client for the folder with the checkpoint.</param>
/// <param name="Folder">Folder of the checkpoint.</param>
/// <param name="Asset">Name of the checkpoint.</param>
/// <param name="Stream">Identifies the list in the checkpoint.</param>
/// <param name="Start">Where the first run begins, or null for one day ago.</param>
/// <param name="Overlap">How much of the last window is read again.</param>
internal sealed record OrchestratorForwarder(OrchestratorEventList Events, OrchestratorRecords Records,
    Func<IReadOnlyList<Super.Extensions.SecurityRecord>, CancellationToken, Task<bool>> Delivery, OrchestratorClient Checkpoint,
    OrchestratorFolder Folder, string Asset, string Stream, DateTimeOffset? Start, TimeSpan Overlap)
{
    // A queue holds 4,096 records, and other steps of the run use the same ones.
    private const int Batch = 256;
    /// <summary>Records become visible a moment after their time. The overlap covers those that need longer.</summary>
    internal static readonly TimeSpan Lag = TimeSpan.FromMinutes(1);

    /// <param name="Count">New events that every destination has confirmed.</param>
    /// <param name="Completed">Whether the checkpoint reached the end of the run.</param>
    /// <param name="Warnings">Diagnostic codes with their text.</param>
    internal sealed record Result(int Count, bool Completed, IReadOnlyList<(string Code, string Message)> Warnings);

    internal async Task<Result> RunAsync(CancellationToken cancellation)
    {
        var warnings = new List<(string, string)>();
        int count = 0;
        // One end for the whole run. New records cannot keep it alive.
        var now = await Events.Now(cancellation).ConfigureAwait(false);
        var end = now - Lag;
        string stored = (await Checkpoint.GetTextAssetAsync(Folder, Asset, cancellation).ConfigureAwait(false)).Value;
        var checkpoint = OrchestratorCheckpoint.Parse(stored, Stream);
        // A run ends before the time of the server. A checkpoint after this time means that the clock went back or that
        // somebody edited the asset. The events in between are unknown, so silence would hide a gap.
        if (checkpoint?.To > now)
        {
            warnings.Add(("SUPER-D041", "The checkpoint is later than the time of Orchestrator, so nothing was read. Events can be missing. " +
                "Check the clock of the server and who changed the asset. Then set it to {} and set Start to a time before the gap."));
            return new(count, false, warnings);
        }
        bool first = checkpoint == null;
        var position = checkpoint?.To ?? OrchestratorClient.Seconds(Start ?? end.AddDays(-1));
        // Only the first window of a run reads the overlap. It ends at the last checkpoint, and so the events of the last
        // run get their times here as well.
        var from = first ? position : position - Overlap;
        var recent = new List<(DateTimeOffset Time, string Key)>();
        var span = end - position;
        while (true)
        {
            // The next checkpoint has to be later than the last one.
            if (position.AddSeconds(1) > end) return new(count, true, warnings);
            // Finding out that a window is too large costs requests. Try only twice the length that fitted before.
            var to = span < (end - position) / 2 ? position + span * 2 : end;
            var window = await Events.Read(from, to, position.AddSeconds(1), cancellation).ConfigureAwait(false);
            var records = Records.Map(window, from);
            var fresh = checkpoint == null ? records : [.. records.Where(record => !checkpoint.Sent.Contains(record.Key))];
            foreach (var batch in fresh.Chunk(Batch))
            {
                if (!await Delivery([.. batch.Select(record => record.Record)], cancellation).ConfigureAwait(false))
                {
                    warnings.Add(("SUPER-D040", "A destination did not confirm the Orchestrator events. The checkpoint stays, and the next run sends them again."));
                    return new(count, false, warnings);
                }
                count += batch.Length;
            }
            span = window.To - position;
            from = position = window.To;
            recent.AddRange(records.Select(record => (record.Time, record.Key)));
            recent.RemoveAll(record => record.Time < position - Overlap);
            // Each change of an asset is an entry in the audit. Without new events the old checkpoint is as good.
            if (!first && fresh.Length == 0) continue;
            first = false;
            if (recent.Count > OrchestratorCheckpoint.MaxSent && !warnings.Exists(warning => warning.Item1 == "SUPER-D042"))
                warnings.Add(("SUPER-D042", $"The overlap holds more than {OrchestratorCheckpoint.MaxSent} events. The next run sends the oldest of them again. Use a shorter overlap."));
            string text = new OrchestratorCheckpoint(position, recent.TakeLast(OrchestratorCheckpoint.MaxSent).Select(record => record.Key)
                .ToHashSet(StringComparer.Ordinal)).Write(Stream);
            if (!await Checkpoint.ReplaceTextAssetAsync(Folder, Asset, stored, text, cancellation).ConfigureAwait(false))
            {
                // The other writer has sent everything up to its own checkpoint, so its text can stay.
                warnings.Add(("SUPER-D041", "Another job changed the checkpoint. Events can arrive twice. Use one trigger and one job at a time for each checkpoint."));
                return new(count, false, warnings);
            }
            stored = text;
        }
    }
}
