using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ConvertYamlToJson"/>.</summary>
public sealed class ConvertYamlToJsonViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ConvertYamlToJsonViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ConvertYamlToJson.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ConvertYamlToJson.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="ConvertYamlToJson.AllDocuments"/>
    public DesignInArgument<bool> AllDocuments { get; set; } = new();

    /// <inheritdoc cref="ConvertYamlToJson.Indented"/>
    public DesignInArgument<bool> Indented { get; set; } = new();

    /// <inheritdoc cref="ConvertYamlToJson.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ConvertYamlToJson.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", ConvertYamlToJson.TextDescription);
        Configure(AllDocuments, 2, "All documents", ConvertYamlToJson.AllDocumentsDescription);
        Configure(Indented, 3, "Indented", ConvertYamlToJson.IndentedDescription);
        Configure(Json, 4, "JSON", ConvertYamlToJson.JsonDescription, principal: true);
    }
}
