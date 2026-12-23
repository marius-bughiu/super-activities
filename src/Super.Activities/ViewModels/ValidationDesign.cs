using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.Activities.ViewModels;

// Gives both validation activities the same table editor for their rules.
internal static class ValidationDesign
{
    internal static void ConfigureRules(DesignProperty<Dictionary<string, InArgument<string>>> property, int order, string nameTitle, string description)
    {
        ScopeDesign.ConfigureEditor(property, order, "Rules", description, ViewModelWidgetType.Dictionary);
        property.IsRequired = true;
        property.Widget.Metadata = new()
        {
            [WidgetMetadataConstants.DictionaryCt.WindowTitle] = "Rules",
            [WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle] = nameTitle,
            [WidgetMetadataConstants.DictionaryCt.ColumnValueTitle] = "Rules",
            [WidgetMetadataConstants.DictionaryCt.ColumnValueHint] = "required; number 0..100"
        };
    }
}
