using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    private static bool _designTimeEnabled;
    private static readonly object _designTimeGate = new();

    /// <summary>Sets the legacy descriptor and XAML extensions once for a custom host.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public static void EnableDesignTime(IEnumerable<IActivityExtension> extensions)
    {
        var registered = ExtensionRegistry.ForHost(extensions);
        if (Interlocked.CompareExchange(ref _designExtensions, registered, null) != null)
            throw new InvalidOperationException("The design-time extension list is already set.");
        EnableDesignTime();
    }

    /// <summary>
    /// Registers a legacy <see cref="TypeDescriptionProvider"/> once for a custom host.
    /// This does not register a Studio activity view model.
    /// </summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public static void EnableDesignTime()
    {
        lock (_designTimeGate)
        {
            if (_designTimeEnabled)
            {
                return;
            }

            var parent = TypeDescriptor.GetProvider(typeof(Activity));
            TypeDescriptor.AddProvider(new ExtensionTypeDescriptionProvider(parent), typeof(Activity));
            _designTimeEnabled = true;
        }
    }
}
