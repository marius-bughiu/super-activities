using System.Activities.DesignViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for the time window and the results of the activities that return events.</summary>
public abstract class ReadEventsViewModel : OrchestratorEventViewModel
{
    private protected ReadEventsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadEventsActivity.From"/>
    public DesignInArgument<DateTimeOffset> From { get; set; } = new();
    /// <inheritdoc cref="ReadEventsActivity.To"/>
    public DesignInArgument<DateTimeOffset> To { get; set; } = new();
    /// <inheritdoc cref="ReadEventsActivity.Records"/>
    public DesignOutArgument<string[]> Records { get; set; } = new();
    /// <inheritdoc cref="ReadEventsActivity.ReadUntil"/>
    public DesignOutArgument<DateTimeOffset> ReadUntil { get; set; } = new();

    /// <summary>Configures the window and the results.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.ShowNote(DisplayName, Note, "This step only reads and sends nothing. It needs a **Scope** for the token of the Robot, or an **Orchestrator URL** and an external application.");
        SecurityDesigner.Configure(From, 3, "From", ReadEventsActivity.FromDescription, principal: true);
        From.IsRequired = true;
        SecurityDesigner.Configure(To, 4, "To", ReadEventsActivity.ToDescription, principal: true);
        SecurityDesigner.Configure(Records, 30, "Records", ReadEventsActivity.RecordsDescription);
        SecurityDesigner.Configure(ReadUntil, 31, "Read Until", ReadEventsActivity.ReadUntilDescription);
    }
}
