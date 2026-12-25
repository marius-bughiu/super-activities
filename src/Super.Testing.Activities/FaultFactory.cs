using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.Testing.Activities;

/// <summary>Creates an exception from the name of its type. Only a public exception type of a loaded assembly qualifies.</summary>
internal static class FaultFactory
{
    // A plain full name. A comma would start an assembly name, and brackets an argument of a generic type.
    private static readonly Regex TypeName = new(@"\A[\p{L}_]\w*(?:[.+][\p{L}_]\w*)*\z", RegexOptions.CultureInvariant);
    // These end or damage the process, or have a meaning only for the runtime.
    private static readonly Type[] Fatal =
        [typeof(OutOfMemoryException), typeof(StackOverflowException), typeof(AccessViolationException), typeof(ThreadAbortException)];

    internal static Exception Create(string? name, string message)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || !TypeName.IsMatch(name))
            throw new ArgumentException("ExceptionType must be a full type name such as System.TimeoutException.");
        // UiPath's package can be installed and not loaded yet.
        if (name == BusinessFailure.TypeName && BusinessFailure.TryCreate(message) is { } business) return business;

        var type = Find(name) ?? throw new ArgumentException($"ExceptionType {name} is not a public type of a loaded assembly.");
        if (type.IsAbstract || type.ContainsGenericParameters || !typeof(Exception).IsAssignableFrom(type) ||
            Fatal.Any(fatal => fatal.IsAssignableFrom(type)))
            throw new ArgumentException($"ExceptionType {name} is not an exception that a test can raise.");
        try
        {
            // The first form always takes a message. ArgumentNullException, for example, expects a parameter name in the second.
            if (Constructor(type, typeof(string), typeof(Exception)) is { } full) return (Exception)full.Invoke([message, null]);
            if (Constructor(type, typeof(string)) is { } text) return (Exception)text.Invoke([message]);
            if (Constructor(type) is { } empty) return (Exception)empty.Invoke([]);
        }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error))
        {
            throw new ArgumentException($"The constructor of {name} failed with {ExceptionGuard.Unwrap(error).GetType().FullName}.");
        }
        throw new ArgumentException($"ExceptionType {name} has no public constructor for a message.");
    }

    private static ConstructorInfo? Constructor(Type type, params Type[] parameters) => type.GetConstructor(
        BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding, binder: null, parameters, modifiers: null);

    // A Catch must see the type that this workflow uses, so the packages of the project come first.
    // A name never loads an assembly.
    private static Type? Find(string name)
    {
        var project = AssemblyLoadContext.GetLoadContext(typeof(FaultFactory).Assembly)!;
        foreach (var context in new[] { project, AssemblyLoadContext.Default })
        {
            var types = new HashSet<Type>();
            foreach (var assembly in context.Assemblies)
            {
                if (assembly.IsDynamic) continue;
                try
                {
                    if (assembly.GetType(name, throwOnError: false) is { IsVisible: true } type) types.Add(type);
                }
                // The type can derive from one of an assembly that is missing.
                catch (Exception error) when (error is IOException or BadImageFormatException) { }
            }
            if (types.Count > 1) throw new ArgumentException($"More than one loaded assembly has the type {name}.");
            if (types.Count == 1) return types.First();
        }
        return null;
    }
}
