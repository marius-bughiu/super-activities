using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Testing.Activities.ViewModels;

/// <summary>Studio designer for <see cref="InjectFault"/>.</summary>
public sealed class InjectFaultViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public InjectFaultViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions.</summary>
    public DesignProperty<string> Note { get; set; } = new();
    /// <inheritdoc cref="InjectFault.ExceptionType"/>
    public DesignInArgument<string> ExceptionType { get; set; } = new();
    /// <inheritdoc cref="InjectFault.Message"/>
    public DesignInArgument<string> Message { get; set; } = new();
    /// <inheritdoc cref="InjectFault.Times"/>
    public DesignInArgument<int> Times { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        TestingDesigner.Name(DisplayName);
        TestingDesigner.Configure(ExceptionType, 1, "Exception type", InjectFault.ExceptionTypeDescription, principal: true);
        TestingDesigner.Configure(Message, 2, "Message", InjectFault.MessageDescription);
        TestingDesigner.Configure(Times, 3, "Times", InjectFault.TimesDescription, principal: true);
        Note.OrderIndex = 0;
        Note.IsVisible = true;
        Note.Widget = new TextBlockWidget { Level = TextBlockWidgetLevel.Warning, Multiline = true };
        Note.Value = "Does nothing unless **Project Settings > Super Extensions > Test profile** is on. " +
            "Put it into a **Super Scope**, before the step that should fail.";
    }
}
