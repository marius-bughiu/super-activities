using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace Super.Extensions;

/// <summary>Resolves direct package dependencies using the host's normal assembly resolver.</summary>
internal static class ExtensionDiscovery
{
    // Do not share settings, instances or an allow-list between jobs. Only assembly metadata is
    // stable across runs. Lazy prevents competing jobs from doing the same reflection or file IO.
    private static readonly ConditionalWeakTable<Assembly, Lazy<Type[]>> Declarations = new();
    private static readonly ConditionalWeakTable<Assembly, Lazy<string>> Identities = new();

    internal static IEnumerable<Assembly> Dependencies(string? projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory) || !Path.IsPathFullyQualified(projectDirectory))
        {
            RunHealth.Warn("SUPER-D014", "No Robot project directory. Extension discovery skipped.", TraceEventType.Verbose);
            return Array.Empty<Assembly>();
        }

        string[] packages;
        try
        {
            using var stream = File.OpenRead(Path.Combine(projectDirectory, "project.json"));
            using var project = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var dependencies = project.RootElement.GetProperty("dependencies");
            packages = dependencies.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                .Select(p => p.Name)
                .ToArray();
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", $"Could not read dependencies in project.json ({ex.GetType().Name}). Extension discovery skipped.",
                TraceEventType.Warning);
            return Array.Empty<Assembly>();
        }

        return Resolve(packages);
    }

    private static IEnumerable<Assembly> Resolve(IEnumerable<string> packages)
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(ExtensionDiscovery).Assembly)!;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            // Super's NuGet IDs have an M. prefix that its runtime assemblies omit.
            string name = package.StartsWith("M.Super.", StringComparison.OrdinalIgnoreCase) ? package[2..] : package;
            // Accept simple names only. A dependency is never a path or an assembly display name.
            if (name.Length is 0 or > 100 || name[0] == '.' || name.EndsWith('.') ||
                name.Any(c => !IsPackageCharacter(c)) ||
                name.EndsWith(".Design", StringComparison.OrdinalIgnoreCase) || !seen.Add(name))
            {
                continue;
            }

            Assembly assembly;
            try
            {
                assembly = context.LoadFromAssemblyName(new AssemblyName { Name = name });
                if (!string.Equals(assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                // A package can be a metapackage or supply only design-time assets.
                RunHealth.Warn("SUPER-D014", $"Could not resolve dependency assembly {name} ({ex.GetType().Name}).",
                    package.StartsWith("M.Super.", StringComparison.OrdinalIgnoreCase) ? TraceEventType.Warning : TraceEventType.Verbose);
                continue;
            }
            yield return assembly;
        }
    }

    private static bool IsPackageCharacter(char c) => c is
        >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_';

    internal static ExtensionRegistry Discover(IEnumerable<Assembly> assemblies, IReadOnlySet<string>? allowed = null,
        IReadOnlyList<IActivityExtension>? supplied = null, RunConfiguration? configuration = null)
    {
        var existing = supplied ?? SuperExtensions.Defaults;
        var registry = new ExtensionRegistry.Builder(configuration?.HasExclusions == true
            ? existing.Where(e => !configuration.IsDisabled(ImplementationType(e))) : existing);
        if (allowed is { Count: 0 }) return registry.Seal();
        var seen = new HashSet<Type>();
        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = Declarations.GetValue(assembly, a => new Lazy<Type[]>(() =>
                    a.GetCustomAttributes<SuperExtensionAttribute>().Select(d => d.ExtensionType).ToArray())).Value;
            }
            catch (Exception ex)
            {
                // A missing dependency can become available on a later job.
                Declarations.Remove(assembly);
                ExceptionGuard.ThrowIfFatal(ex);
                RunHealth.Warn("SUPER-D014", $"Could not read extension declarations in {assembly.GetName().Name} ({ex.GetType().Name}).",
                    TraceEventType.Warning);
                continue;
            }

            foreach (var type in types)
            {
                if (type.Assembly != assembly || !seen.Add(type) || configuration?.IsDisabled(type) == true ||
                    (allowed != null && !allowed.Contains(type.FullName!)) || registry.Contains(type)) continue;
                try
                {
                    if (!type.IsVisible || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters ||
                        !IsExtension(type) ||
                        !type.GetConstructors().Any(IsParameterless))
                    {
                        RunHealth.Warn("SUPER-D014", $"Invalid extension declaration for {type.FullName} in {assembly.GetName().Name}.",
                            TraceEventType.Warning);
                        continue;
                    }
                    if (TryCreate(type) is { } instance) registry.AddOwned(instance);
                }
                catch (Exception ex)
                {
                    ExceptionGuard.ThrowIfFatal(ex);
                    RunHealth.Warn("SUPER-D014", $"Could not inspect extension {type.FullName} ({ex.GetType().Name}).", TraceEventType.Warning);
                }
            }
        }
        return registry.Seal();
    }

#pragma warning disable SUPEREXP001
    private static bool IsExtension(Type type) =>
        typeof(IActivityExtension).IsAssignableFrom(type) || typeof(IActivityObserver).IsAssignableFrom(type);

    internal static object Unwrap(IActivityExtension instance) =>
        instance is ObserverAdapter adapter ? adapter.Observer : instance;

    internal static Type ImplementationType(IActivityExtension instance) => Unwrap(instance).GetType();

#pragma warning restore SUPEREXP001

    private static bool IsParameterless(ConstructorInfo constructor)
    {
        try { return constructor.GetParameters().Length == 0; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    internal static object? TryCreate(Type type)
    {
        try { return Activator.CreateInstance(type); }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            var cause = ExceptionGuard.Unwrap(ex);
            RunHealth.Warn("SUPER-D014", $"failed to create extension {type.FullName}: {cause.GetType().FullName}: {ExceptionGuard.SafeMessage(cause)}",
                TraceEventType.Warning);
            return null;
        }
    }

    internal static string Describe(IActivityExtension instance)
    {
        var type = ImplementationType(instance);
        var identity = Identities.GetValue(type.Assembly, a => new Lazy<string>(() =>
        {
            var name = a.GetName();
            string sha = "unavailable";
            try
            {
                if (!a.IsDynamic && a.Location.Length > 0)
                {
                    using var stream = File.OpenRead(a.Location);
                    using var algorithm = SHA256.Create();
                    sha = Convert.ToHexString(algorithm.ComputeHash(stream));
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { /* in-memory or inaccessible assembly */ }
            return $"{name.Name}, Version={name.Version}, SHA-256={sha}";
        })).Value;
        return $"{type.FullName} ({identity})";
    }
}
