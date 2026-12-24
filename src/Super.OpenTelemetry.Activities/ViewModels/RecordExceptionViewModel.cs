using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RecordException"/>.</summary>
public sealed class RecordExceptionViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RecordExceptionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RecordException.Exception"/>
    public DesignInArgument<Exception> Exception { get; set; } = new();
    /// <inheritdoc cref="RecordException.SetErrorStatus"/>
    public DesignInArgument<bool> SetErrorStatus { get; set; } = new();

    /// <summary>Shows both properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName);
        SpanDesigner.Configure(Exception, 0, "Exception", RecordException.ExceptionDescription, required: true);
        SpanDesigner.Configure(SetErrorStatus, 1, "Set error status", RecordException.SetErrorStatusDescription);
    }
}
