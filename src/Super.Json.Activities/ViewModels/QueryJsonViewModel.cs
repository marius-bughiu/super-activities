using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="QueryJson{T}"/>.</summary>
/// <typeparam name="T">Type of each value that the query returns.</typeparam>
public sealed class QueryJsonViewModel<T> : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public QueryJsonViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="QueryJson{T}.Document"/>
    public DesignInArgument<object> Document { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.Query"/>
    public DesignInArgument<string> Query { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.Language"/>
    public DesignProperty<JsonQueryLanguage> Language { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.ThrowOnMissing"/>
    public DesignInArgument<bool> ThrowOnMissing { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.Value"/>
    public DesignOutArgument<T> Value { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.Values"/>
    public DesignOutArgument<T[]> Values { get; set; } = new();

    /// <inheritdoc cref="QueryJson{T}.Found"/>
    public DesignOutArgument<bool> Found { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this query in the workflow.";
        ConfigureRequired(Document, 0, "Document", QueryJson<T>.DocumentDescription);
        ConfigureRequired(Query, 1, "Query", QueryJson<T>.QueryDescription);
        Configure(Language, 2, "Language", QueryJson<T>.LanguageDescription);
        Language.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Language.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value == JsonQueryLanguage.JsonPath ? "JSONPath" : "JMESPath")
            .WithData(Enum.GetValues<JsonQueryLanguage>()));
        Configure(ThrowOnMissing, 3, "Throw on missing", QueryJson<T>.ThrowOnMissingDescription);
        Configure(Value, 4, "Value", QueryJson<T>.ValueDescription);
        Configure(Values, 5, "Values", QueryJson<T>.ValuesDescription);
        Configure(Found, 6, "Found", QueryJson<T>.FoundDescription);
    }
}
