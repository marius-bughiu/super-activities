using System.Reflection;
using System.Runtime.Loader;

namespace Super.Json.Activities;

internal static class BusinessFailure
{
    internal static Exception Create(string message)
    {
        try
        {
            // A catch in the workflow must see the exact type supplied by this host.
            // Do not search other workflows' load contexts or pin a Robot version.
            var host = AssemblyLoadContext.GetLoadContext(typeof(BusinessFailure).Assembly)!;
            var assembly = host.LoadFromAssemblyName(new AssemblyName("UiPath.System.Activities"));
            var type = assembly.GetType("UiPath.Core.BusinessRuleException");
            if (type is { IsPublic: true, IsAbstract: false } && type.IsSubclassOf(typeof(Exception)) &&
                type.GetConstructor(BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
                    binder: null, types: [typeof(string)], modifiers: null) is { } constructor)
                return (Exception)constructor.Invoke([message]);
        }
        catch (Exception error) when (error.GetBaseException() is not
            (OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException))
        {
            // Loader and constructor failures can include paths or validation details.
        }

        return new InvalidOperationException("Throw on invalid requires UiPath.Core.BusinessRuleException. " +
            "Install a compatible UiPath.System.Activities package or turn off Throw on invalid and inspect Errors.");
    }
}
