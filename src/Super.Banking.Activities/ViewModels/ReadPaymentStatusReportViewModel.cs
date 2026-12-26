using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Banking.Activities.ViewModels.PropertyDesign;

namespace Super.Banking.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadPaymentStatusReport"/>.</summary>
public sealed class ReadPaymentStatusReportViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadPaymentStatusReportViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadPaymentStatusReport.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadPaymentStatusReport.OriginalMessageId"/>
    public DesignOutArgument<string> OriginalMessageId { get; set; } = new();

    /// <inheritdoc cref="ReadPaymentStatusReport.GroupStatus"/>
    public DesignOutArgument<string> GroupStatus { get; set; } = new();

    /// <inheritdoc cref="ReadPaymentStatusReport.HasRejections"/>
    public DesignOutArgument<bool> HasRejections { get; set; } = new();

    /// <inheritdoc cref="ReadPaymentStatusReport.Statuses"/>
    public DesignOutArgument<DataTable> Statuses { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ReadPaymentStatusReport.FilePathDescription, required: true);
        Configure(OriginalMessageId, 1, "Original message ID", ReadPaymentStatusReport.OriginalMessageIdDescription);
        Configure(GroupStatus, 2, "Group status", ReadPaymentStatusReport.GroupStatusDescription);
        Configure(HasRejections, 3, "Has rejections", ReadPaymentStatusReport.HasRejectionsDescription, principal: true);
        Configure(Statuses, 4, "Statuses", ReadPaymentStatusReport.StatusesDescription, principal: true);
    }
}
