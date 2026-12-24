namespace Super.Extensions;

/// <summary>
/// A sink whose destination first accepts a batch and confirms it later. The pipeline goes on with the next
/// batch in the meantime and counts each one when its result is known. It calls this method instead of ExportAsync.
/// </summary>
internal interface IConfirmingSink : ISink
{
    /// <summary>
    /// Send one batch. Calls never overlap. The outer task ends as soon as the next batch can follow, or fails like
    /// ExportAsync. The inner one ends with the positions of the events that are not delivered. It must end soon after a
    /// cancellation, and the sink has to limit how much it keeps until then.
    /// </summary>
    ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken);

    /// <summary>
    /// A caller now waits for the events that are not delivered yet, for example the end of a run. A wait for a better moment
    /// that is longer than the rest of this time would lose them. This must return at once, can come several times and
    /// overlaps <see cref="SendAsync"/>.
    /// </summary>
    /// <param name="until">Tick count of the end.</param>
    void Hurry(long until);
}
