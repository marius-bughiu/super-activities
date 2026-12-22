using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    private static bool _designTimeEnabled;
    private static readonly object _designTimeGate = new();

    /// <summary>Sets the design and XAML extensions once. These are never added to Robot runs.</summary>
    public static void EnableDesignTime(IEnumerable<IActivityExtension> extensions)
    {
        var registered = ExtensionRegistry.ForHost(extensions);
        if (Interlocked.CompareExchange(ref _designExtensions, registered, null) != null)
            throw new InvalidOperationException("The design-time extension list is already set.");
        EnableDesignTime();
    }

    /// <summary>
    /// Registers the extension <see cref="TypeDescriptionProvider"/> so extension properties appear in
    /// any <see cref="TypeDescriptor"/>-driven property grid. Idempotent.
    /// </summary>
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
