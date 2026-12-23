using System.Reflection;
using System.Runtime.Loader;

namespace Super.Shared;

// REFramework retries a transaction unless it catches UiPath's own exception type.
// Find that type by name to avoid a package reference and a version pin.
internal static class BusinessFailure
{
    internal const string TypeName = "UiPath.Core.BusinessRuleException";

    // Null if the project has no compatible type. Each caller explains its own alternative.
    internal static Exception? TryCreate(string message)
    {
        try
        {
            // A catch in the workflow must see the exact type supplied by this host.
            // Do not search other workflows' load contexts or pin a Robot version.
            var host = AssemblyLoadContext.GetLoadContext(typeof(BusinessFailure).Assembly)!;
            var assembly = host.LoadFromAssemblyName(new AssemblyName("UiPath.System.Activities"));
            var type = assembly.GetType(TypeName);
            if (type is { IsPublic: true, IsAbstract: false } && type.IsSubclassOf(typeof(Exception)) &&
                type.GetConstructor(BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
                    binder: null, types: [typeof(string)], modifiers: null) is { } constructor)
                return (Exception)constructor.Invoke([message]);
        }
        catch (Exception error) when (error.GetBaseException() is not
            (OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException))
        {
            // Loader and constructor messages can contain paths or validation details.
        }
        return null;
    }
}
