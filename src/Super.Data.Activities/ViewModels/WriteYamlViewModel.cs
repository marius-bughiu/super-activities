using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WriteYaml"/>.</summary>
public sealed class WriteYamlViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WriteYamlViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WriteYaml.Value"/>
    public DesignInArgument<object> Value { get; set; } = new();

    /// <inheritdoc cref="WriteYaml.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="WriteYaml.Text"/>
    public DesignOutArgument<string> Text { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(Value, 0, "Value", WriteYaml.ValueDescription, required: true);
        Configure(FilePath, 1, "File path", WriteYaml.FilePathDescription, principal: true);
        Configure(Text, 2, "Text", WriteYaml.TextDescription);
    }
}
