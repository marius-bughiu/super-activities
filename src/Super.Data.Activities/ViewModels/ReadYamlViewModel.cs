using Newtonsoft.Json.Linq;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadYaml"/>.</summary>
public sealed class ReadYamlViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadYamlViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadYaml.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadYaml.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="ReadYaml.AllDocuments"/>
    public DesignInArgument<bool> AllDocuments { get; set; } = new();

    /// <inheritdoc cref="ReadYaml.Result"/>
    public DesignOutArgument<JToken> Result { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ReadYaml.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", ReadYaml.TextDescription);
        Configure(AllDocuments, 2, "All documents", ReadYaml.AllDocumentsDescription);
        Configure(Result, 3, "Result", ReadYaml.ResultDescription, principal: true);
    }
}
