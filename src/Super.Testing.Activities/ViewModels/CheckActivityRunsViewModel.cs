using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Testing.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CheckActivityRuns"/>.</summary>
public sealed class CheckActivityRunsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CheckActivityRunsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CheckActivityRuns.Recording"/>
    public DesignInArgument<string> Recording { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.Activity"/>
    public DesignInArgument<string> Activity { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.MatchBy"/>
    public DesignProperty<ActivityMatch> MatchBy { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.Check"/>
    public DesignProperty<ActivityRunCheck> Check { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.Times"/>
    public DesignInArgument<int> Times { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.OtherActivity"/>
    public DesignInArgument<string> OtherActivity { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.Passed"/>
    public DesignOutArgument<bool> Passed { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.RunCount"/>
    public DesignOutArgument<int> RunCount { get; set; } = new();
    /// <inheritdoc cref="CheckActivityRuns.Message"/>
    public DesignOutArgument<string> Message { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        TestingDesigner.Name(DisplayName);
        TestingDesigner.Configure(Recording, 0, "Recording", CheckActivityRuns.RecordingDescription, required: true);
        TestingDesigner.Configure(Activity, 1, "Activity", CheckActivityRuns.ActivityDescription, required: true);
        TestingDesigner.Configure(MatchBy, 2, "Match by", CheckActivityRuns.MatchByDescription);
        TestingDesigner.Configure(Check, 3, "Check", CheckActivityRuns.CheckDescription, principal: true);
        TestingDesigner.Configure(Times, 4, "Times", CheckActivityRuns.TimesDescription, principal: true);
        TestingDesigner.Configure(OtherActivity, 5, "Other activity", CheckActivityRuns.OtherActivityDescription);
        TestingDesigner.Configure(Passed, 6, "Passed", CheckActivityRuns.PassedDescription, principal: true);
        TestingDesigner.Configure(RunCount, 7, "Run count", CheckActivityRuns.RunCountDescription);
        TestingDesigner.Configure(Message, 8, "Message", CheckActivityRuns.MessageDescription);
        MatchBy.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        MatchBy.ConfigureDataSource(static source => source
            .WithId(static match => match.ToString())
            .WithLabel(static match => match == ActivityMatch.IdRef ? "Designer ID (IdRef)" : "Display name")
            .WithData(Enum.GetValues<ActivityMatch>()));
        Check.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Check.ConfigureDataSource(static source => source
            .WithId(static check => check.ToString())
            .WithLabel(static check => check switch
            {
                ActivityRunCheck.RanTimes => "Ran N times",
                ActivityRunCheck.NeverRan => "Never ran",
                _ => "Ran before"
            })
            .WithData(Enum.GetValues<ActivityRunCheck>()));
    }
}
