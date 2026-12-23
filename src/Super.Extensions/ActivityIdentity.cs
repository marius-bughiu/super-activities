using System.Activities;
using System.Xaml;

namespace Super.Extensions;

internal static class ActivityIdentity
{
    /// <summary>Innermost CLR name without namespace, generic arguments or arity.</summary>
    internal static string ShortName(string clrType)
    {
        // Ignore generic argument assembly names before looking for the innermost type.
        var type = clrType.AsSpan();
        int arguments = type.IndexOf('[');
        if (arguments >= 0) type = type[..arguments];
        type = type[(type.LastIndexOfAny('.', '+') + 1)..];
        int arity = type.IndexOf('`');
        return (arity >= 0 ? type[..arity] : type).ToString();
    }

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
