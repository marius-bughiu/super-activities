namespace Super.Coordination.Activities;

/// <summary>What to do with one record. The server makes each change in one step.</summary>
internal enum RecordOperation
{
    /// <summary>Creates a live claim for the owner if there is no live record. Replaces an expired one.</summary>
    Claim,

    /// <summary>Extends the claim if the owner still has it.</summary>
    Renew,

    /// <summary>
    /// Stores the result of the owner unless a live record belongs to somebody else. The step has happened,
    /// so this also works when the claim has expired and the server or a cleanup has deleted it.
    /// </summary>
    Complete,

    /// <summary>Removes the claim of the owner.</summary>
    Release,

    /// <summary>Changes nothing.</summary>
    Find,

    /// <summary>Stores a result if there is no live record.</summary>
    Mark,

    /// <summary>Removes a result.</summary>
    Clear,

    /// <summary>
    /// Takes one permit of a rate limit. The record ends when all permits are free again, and each one moves
    /// that end by the given time. Changes nothing when the end would be further away than the limit. The
    /// outputs of the answer are the milliseconds until the end that the permit has or would have.
    /// </summary>
    Take,

    /// <summary>Changes nothing. The outputs are the server's time and a live record, see <see cref="Circuit.Read"/>.</summary>
    Read,

    /// <summary>
    /// Replaces the outputs and the owner unless a live record belongs to somebody else than the previous owner.
    /// </summary>
    Swap
}

/// <summary>One operation. The key comes from <see cref="ResourceKey"/>. The time counts on the server's clock.</summary>
internal sealed record RecordRequest(RecordOperation Operation, string Key, string Owner = "", TimeSpan Time = default,
    string? Outputs = null, TimeSpan Limit = default, string Previous = "");

/// <summary>What the server did, or the live record that kept it from doing it. The stores return these digits.</summary>
internal enum RecordState
{
    /// <summary>Nothing was there to change, or it belongs to somebody else by now.</summary>
    None = 0,
    Changed = 1,
    Claimed = 2,
    Done = 3
}

/// <summary>Every store answers with one text, the digit of the state followed by the stored outputs.</summary>
internal readonly record struct RecordAnswer(RecordState State, string? Outputs = null)
{
    internal static RecordAnswer Parse(string? text) => string.IsNullOrEmpty(text) ? default
        : new((RecordState)(text[0] - '0'), text.Length > 1 ? text[1..] : null);
}
