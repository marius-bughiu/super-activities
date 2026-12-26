using System.Activities;
using System.ComponentModel;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>Time window and results shared by the activities that return events from Orchestrator.</summary>
public abstract class ReadEventsActivity : OrchestratorEventActivity
{
    internal const string FromDescription = "Start of the window, included. Fractions of a second are cut.";
    internal const string ToDescription = "End of the window, not included. Empty reads up to one minute before the time of the server, which is also the latest end.";
    internal const string RecordsDescription = "One JSON text for each event, in the Super security event format and in the order of time.";
    internal const string ReadUntilDescription = "Where the result ends. A large window ends earlier. Continue from this time.";

    private protected ReadEventsActivity() { }

    /// <summary>Start of the window, included.</summary>
    [RequiredArgument]
    [Description(FromDescription)]
    public InArgument<DateTimeOffset> From { get; set; } = new();

    /// <summary>End of the window, not included. Empty reads up to one minute before the time of the server.</summary>
    [Description(ToDescription)]
    public InArgument<DateTimeOffset>? To { get; set; } = new();

    /// <summary>One JSON text for each event, in the Super security event format.</summary>
    [Description(RecordsDescription)]
    public OutArgument<string[]>? Records { get; set; } = new();

    /// <summary>Where the result ends. Continue from this time.</summary>
    [Description(ReadUntilDescription)]
    public OutArgument<DateTimeOffset>? ReadUntil { get; set; } = new();

    private protected abstract (OrchestratorEventSource Source, OrchestratorFolder? Folder, string? Organization) Describe(ActivityContext context);

    private protected sealed override Func<CancellationToken, Task<Action<AsyncCodeActivityContext>>> Prepare(AsyncCodeActivityContext context, CancellationToken cancellation)
    {
        var (source, folder, organization) = Describe(context);
        var from = Time(From, context) ?? throw new ArgumentException($"'{DisplayName}' needs the start of the window.");
        var (to, map) = (Time(To, context), Mapper(context, source));
        var connection = Connect(context, source, cancellation);
        return async token =>
        {
            using var client = await connection.ConfigureAwait(false);
            var list = Open(client, source, folder, organization);
            var end = await list.Now(token).ConfigureAwait(false) - OrchestratorForwarder.Lag;
            if (to < end) end = to.Value;
            string[] records = [];
            if (from < end)
            {
                var window = await list.Read(from, end, from.AddSeconds(1), token).ConfigureAwait(false);
                records = [.. map(list).Map(window, from).Select(record => record.Record.Build()!.Properties["Record"])];
                end = window.To;
            }
            else end = from;
            return result =>
            {
                Records?.Set(result, records);
                ReadUntil?.Set(result, end);
            };
        };
    }
}
