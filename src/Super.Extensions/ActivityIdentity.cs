using System.Activities;
using System.Xaml;

namespace Super.Extensions;

internal static class ActivityIdentity
{
    // WorkflowViewState lives in the optional designer assembly. Read retained metadata
    // without loading it. An ignorable IdRef can disappear during XAML loading or compilation.
    internal static string? IdRef(Activity activity)
    {
        int count = AttachablePropertyServices.GetAttachedPropertyCount(activity);
        if (count == 0) return null;

        var properties = new KeyValuePair<AttachableMemberIdentifier, object>[count];
        AttachablePropertyServices.CopyPropertiesTo(activity, properties, 0);
        foreach (var (key, value) in properties)
        {
            if (key?.MemberName == "IdRef" &&
                key.DeclaringType?.FullName == "System.Activities.Presentation.ViewState.WorkflowViewState" &&
                key.DeclaringType.Assembly.GetName().Name == "System.Activities.Metadata" &&
                value is string id && !string.IsNullOrWhiteSpace(id))
                return id;
        }
        return null;
    }
}
