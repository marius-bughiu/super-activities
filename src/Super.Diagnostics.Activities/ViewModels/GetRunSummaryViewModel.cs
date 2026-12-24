using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.Diagnostics.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetRunSummary"/>.</summary>
public sealed class GetRunSummaryViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetRunSummaryViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for the run summary.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="GetRunSummary.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="GetRunSummary.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc cref="GetRunSummary.Partial"/>
    public DesignOutArgument<bool> Partial { get; set; } = new();

    /// <inheritdoc cref="GetRunSummary.Available"/>
    public DesignOutArgument<bool> Available { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        RecorderDesigner.DescribeName(DisplayName);
        RecorderDesigner.ShowNote(Note, "Place **Super Initialize** first in the workflow. For exception types, select " +
            "**Activity faults** (Faults) there under **Additional events**.");
        RecorderDesigner.Configure(Json, 1, "JSON", GetRunSummary.JsonDescription, principal: true);
        RecorderDesigner.Configure(Table, 2, "Table", GetRunSummary.TableDescription, principal: true);
        RecorderDesigner.Configure(Partial, 3, "Partial", GetRunSummary.PartialDescription);
        RecorderDesigner.Configure(Available, 4, "Available", GetRunSummary.AvailableDescription);
    }
}
