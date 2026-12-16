using System.Reflection;
using System.Runtime.CompilerServices;

namespace Super.Extensions;

/// <summary>
/// Finds and registers <see cref="IActivityExtension"/> implementations automatically, so a no-code
/// host (UiPath) only needs the single <see cref="SuperInitialize"/> activity. It scans loaded
/// assemblies and (once) the application base directory for <c>Super.Extensions.*.dll</c> so installed
/// extension packages are picked up even if none of their types were referenced directly.
/// </summary>
internal static class ExtensionDiscovery
{
    private static readonly object _gate = new();
    private static bool _diskScanned;

    // Each assembly is scanned once per registry generation (SuperExtensions.Clear starts a new one), so a
    // repeated call only looks at assemblies loaded since. Weak keys: a collectible assembly can still unload.
    private static readonly ConditionalWeakTable<Assembly, StrongBox<int>> _scannedInGeneration = new();
    private static readonly ConditionalWeakTable<Assembly, Type[]> _extensionTypes = new();

    /// <summary>Loads an assembly's types; tests replace it to simulate a missing dependency.</summary>
    internal static Func<Assembly, Type?[]> GetTypes { get; set; } = assembly => assembly.GetTypes();

    /// <summary>
    /// Registers one instance of every installed extension type that isn't registered yet, from the
    /// assemblies not scanned since the registry was last cleared. A type that is registered already is not
    /// created again, an instance that can't be registered is disposed, and a type whose constructor failed
    /// is not tried again until the registry is cleared. Callers are serialized, so two workflows starting at
    /// once create each type once.
    /// </summary>
    public static void RegisterDiscovered()
    {
        lock (_gate)
        {
            EnsureCandidateAssembliesLoaded();

            int generation = SuperExtensions.Generation;
            var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => MarkScanned(a, generation)).ToList();
            if (assemblies.Count == 0)
            {
                return;
            }

            var registered = SuperExtensions.All;
            var registeredTypes = new HashSet<Type>(registered.Select(e => e.GetType()));
            var names = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var extension in registered)
            {
                try
                {
                    names.TryAdd(extension.Name, extension.GetType());
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    SuperExtensions.LogFailureOnce(extension, nameof(IActivityExtension.Name), ex, "it can't be matched against discovered extensions");
                }
            }

            foreach (var type in assemblies.SelectMany(ExtensionTypes))
            {
                // One instance per type: another would only be thrown away (for App Insights, a telemetry
                // configuration and channel on every Super Initialize).
                if (registeredTypes.Contains(type))
                {
                    continue;
                }

                // One broken extension (constructor or Name) must not keep the others from registering.
                if (TryCreate(type) is IActivityExtension extension && !TryRegister(type, extension, names))
                {
                    DisposeRejected(type, extension);
                }
            }
        }
    }

    /// <summary>True when the assembly still needs scanning in this generation; marks it scanned.</summary>
    private static bool MarkScanned(Assembly assembly, int generation)
    {
        var scanned = _scannedInGeneration.GetValue(assembly, _ => new StrongBox<int>(generation - 1));
        if (scanned.Value == generation)
        {
            return false;
        }
        scanned.Value = generation;
        return true;
    }

    /// <summary>Registers a discovered extension unless its name is taken; false when it isn't registered.</summary>
    private static bool TryRegister(Type type, IActivityExtension extension, Dictionary<string, Type> names)
    {
        try
        {
            // An extension whose constructor registered itself is registered already.
            if (SuperExtensions.IsRegistered(extension))
            {
                return true;
            }

            var name = extension.Name;
            if (names.TryGetValue(name, out var owner))
            {
                SuperRuntime.Log(
                    $"skipped extension {type.FullName} ({type.Assembly.GetName().Name}): its name '{name}' is already used by {owner.FullName} ({owner.Assembly.GetName().Name}), which stays registered.",
                    System.Diagnostics.TraceEventType.Warning);
                return false;
            }

            SuperExtensions.Register(extension);
            names[name] = type;
            return true;
        }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            SuperRuntime.Log($"failed to register extension {type.FullName}: {ex.GetType().FullName}: {ExceptionGuard.SafeMessage(ex)}", System.Diagnostics.TraceEventType.Warning);
            return false;
        }
    }

    /// <summary>Disposes an extension instance that discovery created but that is not registered.</summary>
    private static void DisposeRejected(Type type, IActivityExtension extension)
    {
        if (extension is not IDisposable disposable || SuperExtensions.IsRegistered(extension))
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            SuperRuntime.Log($"failed to dispose extension {type.FullName}, which was not registered: {ex.GetType().FullName}: {ExceptionGuard.SafeMessage(ex)}", System.Diagnostics.TraceEventType.Warning);
        }
    }

    /// <summary>
    /// Creates an instance of the type, or logs why it can't and returns null. Reflection wraps the
    /// exceptions of an instance or static constructor; a fatal one propagates as itself.
    /// </summary>
    internal static object? TryCreate(Type type)
    {
        try
        {
            return Activator.CreateInstance(type);
        }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            var cause = ExceptionGuard.Unwrap(ex);
            SuperRuntime.Log($"failed to create extension {type.FullName}: {cause.GetType().FullName}: {ExceptionGuard.SafeMessage(cause)}", System.Diagnostics.TraceEventType.Warning);
            return null;
        }
    }

    /// <summary>
    /// The creatable extension types of an assembly. A complete list is computed once per assembly. When some
    /// of its types can't be loaded or inspected (a missing dependency), the partial list is not cached, so the
    /// next scan of the assembly, after the registry is cleared, looks at its types again; the gap is logged.
    /// </summary>
    private static Type[] ExtensionTypes(Assembly assembly)
    {
        if (_extensionTypes.TryGetValue(assembly, out var cached))
        {
            return cached;
        }

        Type?[] types;
        Exception? failure = null;
        try
        {
            types = GetTypes(assembly);
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types ?? Array.Empty<Type>();
            failure = ex.LoaderExceptions?.FirstOrDefault(e => e is not null) ?? ex;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            types = Array.Empty<Type>();
            failure = ex;
        }

        var extensionTypes = new List<Type>();
        foreach (var type in types)
        {
            if (type is null)
            {
                continue; // one that couldn't be loaded; the ReflectionTypeLoadException said why
            }

            try
            {
                if (!type.IsAbstract
                    && !type.IsInterface
                    && typeof(IActivityExtension).IsAssignableFrom(type)
                    && HasParameterlessConstructor(type))
                {
                    extensionTypes.Add(type);
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                // A type that can't be inspected must not keep the others from registering.
                failure ??= ex;
            }
        }

        if (failure is null)
        {
            _extensionTypes.AddOrUpdate(assembly, extensionTypes.ToArray());
        }
        else
        {
            // An extension package gets a warning; other assemblies with optional dependencies only a
            // verbose line, so they don't fill the Robot log.
            bool extensionPackage = extensionTypes.Count > 0 || ReferencesSuperExtensions(assembly);
            SuperRuntime.Log(
                $"could not load all types of {assembly.GetName().Name} ({failure.GetType().FullName}: {ExceptionGuard.SafeMessage(failure)}), so extensions among them are not registered.",
                extensionPackage ? System.Diagnostics.TraceEventType.Warning : System.Diagnostics.TraceEventType.Verbose);
        }
        return extensionTypes.ToArray();
    }

    /// <summary>
    /// Whether the type has a public parameterless constructor. Each constructor is checked on its own:
    /// <see cref="Type.GetConstructor(Type[])"/> reads every constructor's signature, so an overload that takes
    /// a type from a missing assembly would hide a parameterless constructor that works.
    /// </summary>
    private static bool HasParameterlessConstructor(Type type)
    {
        foreach (var constructor in type.GetConstructors())
        {
            try
            {
                if (constructor.GetParameters().Length == 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                // This overload takes a type that can't be loaded, so it isn't the parameterless one.
            }
        }
        return false;
    }

    private static bool ReferencesSuperExtensions(Assembly assembly)
    {
        try
        {
            string? self = typeof(IActivityExtension).Assembly.GetName().Name;
            return assembly.GetReferencedAssemblies().Any(r => string.Equals(r.Name, self, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }

    private static void EnsureCandidateAssembliesLoaded()
    {
        if (_diskScanned)
        {
            return;
        }
        _diskScanned = true;

        // Scan both the app base directory and the folder this assembly was loaded from (UiPath places a
        // package's DLLs together), so installed extension packages are found even if unreferenced.
        foreach (var dir in CandidateDirectories())
        {
            try
            {
                foreach (var dll in Directory.EnumerateFiles(dir, "Super.*.dll"))
                {
                    // Skip design-time WPF assemblies: they have no runtime extensions and may not load
                    // outside Studio (e.g. on a Linux robot).
                    if (dll.EndsWith(".Design.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        var name = AssemblyName.GetAssemblyName(dll).Name;
                        if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)))
                        {
                            Assembly.LoadFrom(dll);
                        }
                    }
                    catch
                    {
                        // Ignore individual files that can't be loaded.
                    }
                }
            }
            catch
            {
                // Directory not enumerable; loaded-assembly scan still applies.
            }
        }
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var dirs = new List<string?>
        {
            AppContext.BaseDirectory,
            Path.GetDirectoryName(typeof(ExtensionDiscovery).Assembly.Location),
        };
        return dirs.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase)!;
    }
}
