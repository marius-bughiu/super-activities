using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Collections;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="InjectTraceContext"/>.</summary>
public sealed class InjectTraceContextViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public InjectTraceContextViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="InjectTraceContext.Target"/>
    public DesignInArgument<IDictionary> Target { get; set; } = new();
    /// <inheritdoc cref="InjectTraceContext.Keys"/>
    public DesignProperty<TraceContextKeys> Keys { get; set; } = new();
    /// <inheritdoc cref="InjectTraceContext.Overwrite"/>
    public DesignProperty<bool> Overwrite { get; set; } = new();
    /// <inheritdoc cref="InjectTraceContext.Injected"/>
    public DesignOutArgument<bool> Injected { get; set; } = new();

    /// <summary>Shows the main properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Target.DisplayName = "Target";
        Target.Tooltip = InjectTraceContext.TargetDescription;
        Target.IsPrincipal = true;
        Target.IsRequired = true;
        Keys.DisplayName = "Keys";
        Keys.Tooltip = InjectTraceContext.KeysDescription;
        Keys.IsPrincipal = true;
        Keys.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Keys.ConfigureDataSource(static source => source
            .WithId(static value => value.ToString())
            .WithLabel(static value => value == TraceContextKeys.JobArguments ? "Job arguments" : value.ToString())
            .WithData(Enum.GetValues<TraceContextKeys>()));
        Overwrite.DisplayName = "Overwrite";
        Overwrite.Tooltip = InjectTraceContext.OverwriteDescription;
        Injected.DisplayName = "Injected";
        Injected.Tooltip = InjectTraceContext.InjectedDescription;
    }
}
