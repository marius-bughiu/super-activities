using System.Activities;
using System.Xaml;

namespace Super.Extensions;

/// <summary>
/// Reads and writes legacy attached values on an activity definition in memory.
/// These values require custom host support to persist in XAML.
/// </summary>
[Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
public static class ActivityExtensionData
{
    internal static AttachableMemberIdentifier Identifier(IActivityExtension ext, string property)
        => new(ext.DeclaringType, property);

    /// <summary>Stores a legacy attached value on the activity definition.</summary>
    public static void Set(Activity activity, IActivityExtension ext, string property, object? value)
        => AttachablePropertyServices.SetProperty(activity, Identifier(ext, property), value);

    /// <summary>Returns true and the value when this extension has set the named property.</summary>
    public static bool TryGet(Activity activity, IActivityExtension ext, string property, out object? value)
        => AttachablePropertyServices.TryGetProperty(activity, Identifier(ext, property), out value);

    /// <summary>Removes the attached value and reports whether it existed.</summary>
    public static bool Remove(Activity activity, IActivityExtension ext, string property)
        => AttachablePropertyServices.RemoveProperty(activity, Identifier(ext, property));

    /// <summary>Lists every attached property currently set on the activity (across all extensions).</summary>
    public static IReadOnlyList<AttachedProperty> List(object activity)
    {
        int count = AttachablePropertyServices.GetAttachedPropertyCount(activity);
        if (count == 0)
        {
            return Array.Empty<AttachedProperty>();
        }

        var buffer = new KeyValuePair<AttachableMemberIdentifier, object>[count];
        AttachablePropertyServices.CopyPropertiesTo(activity, buffer, 0);

        var result = new AttachedProperty[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = new AttachedProperty(buffer[i].Key.DeclaringType, buffer[i].Key.MemberName, buffer[i].Value);
        }
        return result;
    }

    /// <summary>The declaring type, name and current value of one attached property.</summary>
    public readonly record struct AttachedProperty(Type? DeclaringType, string MemberName, object? Value);
}
