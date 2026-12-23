using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="GetTraceContext"/>.</summary>
public sealed class GetTraceContextViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetTraceContextViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetTraceContext.TraceParent"/>
    public DesignOutArgument<string> TraceParent { get; set; } = new();
    /// <inheritdoc cref="GetTraceContext.TraceState"/>
    public DesignOutArgument<string> TraceState { get; set; } = new();

    /// <summary>Shows the main properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        TraceParent.DisplayName = "Trace parent";
        TraceParent.Tooltip = GetTraceContext.TraceParentDescription;
        TraceParent.IsPrincipal = true;
        TraceState.DisplayName = "Trace state";
        TraceState.Tooltip = GetTraceContext.TraceStateDescription;
    }
}
