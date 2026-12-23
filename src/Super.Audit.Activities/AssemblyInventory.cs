using System.Reflection;
using System.Text.RegularExpressions;

namespace Super.Audit.Activities;

internal sealed class AssemblyInventory : IDisposable
{
    private const int Limit = 512;
    private static readonly StringComparison Paths = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".ssh", ".aws", ".azure", ".gnupg", ".kube", ".docker", ".credentials", "UserSecrets"
    };

    private readonly DirectoryScope? _scope;
    private readonly AssemblyLoadEventHandler? _handler;
    private readonly Queue<WeakReference<Assembly>> _pending = new();
    private readonly HashSet<LoadedAssembly> _seen = [];
    private readonly List<LoadedAssembly> _new = [];
    private volatile bool _truncated;
    private bool _disposed;

    internal bool Truncated => _truncated;

    internal AssemblyInventory(string? projectDirectory, IEnumerable<Assembly> extensions)
    {
        // Direct extensions are known participants even when installed outside the project.
        foreach (var assembly in extensions) Add(assembly, direct: true);
        _scope = Scope(projectDirectory);
        if (_scope == null) return;

        // Subscribe first so a load racing the snapshot is seen at least once.
        _handler = WeakHandler(this);
        AppDomain.CurrentDomain.AssemblyLoad += _handler;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) Add(assembly);
    }

    private static AssemblyLoadEventHandler WeakHandler(AssemblyInventory inventory)
    {
        var weak = new WeakReference<AssemblyInventory>(inventory);
        void Loaded(object? sender, AssemblyLoadEventArgs args)
        {
            if (weak.TryGetTarget(out var target)) target.Enqueue(args.LoadedAssembly);
            else AppDomain.CurrentDomain.AssemblyLoad -= Loaded;
        }
        return Loaded;
    }

    // Runs on the loader thread. Do not query the assembly, call observers or wait
    // on the dispatcher lock. Collectible load contexts must remain collectible.
    internal void Enqueue(Assembly assembly)
    {
        lock (_pending)
        {
            if (_disposed) return;
            if (_pending.Count == Limit) _truncated = true;
            else _pending.Enqueue(new(assembly));
        }
    }

    internal LoadedAssembly[] Drain()
    {
        lock (_seen)
        {
            WeakReference<Assembly>[] batch;
            lock (_pending)
            {
                if (_disposed) return [];
                batch = _pending.ToArray();
                _pending.Clear();
            }
            // Inspection can itself cause loads. They belong to the next batch.
            foreach (var reference in batch)
                if (reference.TryGetTarget(out var assembly)) Add(assembly);

            if (_new.Count == 0) return [];
            var result = _new.OrderBy(a => a.Name, StringComparer.Ordinal)
                .ThenBy(a => a.Version, StringComparer.Ordinal)
                .ThenBy(a => a.PublicKeyToken, StringComparer.Ordinal)
                .ThenBy(a => a.Sha256, StringComparer.Ordinal).ToArray();
            _new.Clear();
            return result;
        }
    }

    private void Add(Assembly assembly, bool direct = false)
    {
        try
        {
            if ((_seen.Count == Limit && _truncated) || assembly.IsDynamic) return;
            string path = assembly.Location;
            if (!direct)
            {
                // Normalize mixed separators before testing the directory boundary.
                if (_scope == null || !Path.IsPathFullyQualified(path)) return;
                path = Path.GetFullPath(path);
                if (!_scope.Includes(path)) return;
            }
            if (Excluded(path)) return;
            if (!direct && (Platform(assembly.GetName().Name) || Linked(path, _scope!.Root))) return;
            var item = LoadedAssembly.Read(assembly);
            if (item == null || _seen.Contains(item)) return;
            if (_seen.Count == Limit) _truncated = true;
            else
            {
                _seen.Add(item);
                _new.Add(item);
            }
        }
        catch (Exception ex) when (!Guard.IsFatal(ex)) { }
    }

    private static bool Platform(string? name) =>
        name is null or "UiPath" or "UiRobot" or "System" or "mscorlib" or "netstandard" ||
        name.StartsWith("UiPath.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("System.", StringComparison.OrdinalIgnoreCase);

    private sealed record DirectoryScope(string Root, bool Package, string? Framework, bool AtPackageRoot)
    {
        internal bool Includes(string path)
        {
            if (!path.StartsWith(Root, Paths)) return false;
            if (!Package) return true;
            var parts = path[Root.Length..].Split(Path.DirectorySeparatorChar, 3);
            if (parts.Length == 1) return AtPackageRoot;
            return parts[0].Equals("content", Paths) && parts.Length >= 2 ||
                parts.Length == 3 && parts[0].Equals("lib", Paths) &&
                (Framework == null ? IsFramework(parts[1]) : parts[1].Equals(Framework, Paths));
        }
    }

    private static bool IsFramework(string name) =>
        Regex.IsMatch(name, @"\Anet(?:standard|coreapp)?[0-9]+(?:\.[0-9]+)?(?:-windows(?:[0-9]+(?:\.[0-9]+){0,3})?)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static DirectoryScope? Scope(string? projectDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectDirectory) || !Path.IsPathFullyQualified(projectDirectory)) return null;
            var project = new DirectoryInfo(projectDirectory);
            if (project.Parent == null || Excluded(project.FullName) || !project.Exists) return null;

            // Studio can also open a project named 1.2.3/Content. Require evidence
            // of a NuGet install before including anything outside the project.
            bool library = project.Parent.Name.Equals("lib", Paths) && IsFramework(project.Name);
            var package = library ? project.Parent.Parent :
                project.Name.Equals("content", Paths) ? project.Parent : project;
            if (package == null || Linked(project.FullName, package.FullName)) return null;
            bool installed = package.Parent?.Parent != null &&
                Version.TryParse(package.Name.Split('-', 2)[0], out var version) && version.Build >= 0 &&
                (Marker(".nupkg.metadata") || Marker($"{package.Parent.Name}.nuspec") ||
                 Marker($"{package.Parent.Name}.{package.Name}.nupkg"));
            string root = Path.TrimEndingDirectorySeparator((installed ? package : project).FullName);
            return new(root + Path.DirectorySeparatorChar, installed, library ? project.Name : null,
                installed && string.Equals(root, Path.TrimEndingDirectorySeparator(project.FullName), Paths));

            bool Marker(string name)
            {
                var file = new FileInfo(Path.Combine(package.FullName, name));
                return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0;
            }
        }
        catch (Exception ex) when (!Guard.IsFatal(ex)) { return null; }
    }

    private static bool Excluded(string path) => path.Split(['/', '\\']).Any(ExcludedDirectories.Contains);

    private static bool Linked(string path, string root)
    {
        // Check each directory before touching anything beyond it.
        path = Path.TrimEndingDirectorySeparator(path);
        string item = Path.TrimEndingDirectorySeparator(root);
        while (true)
        {
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return true;
            if (item.Length == path.Length) return false;
            int end = path.IndexOf(Path.DirectorySeparatorChar, item.Length + 1);
            item = end < 0 ? path : path[..end];
        }
    }

    public void Dispose()
    {
        lock (_seen)
        {
            lock (_pending)
            {
                if (_disposed) return;
                _disposed = true;
                _pending.Clear();
            }
            _seen.Clear();
            _new.Clear();
        }
        if (_handler != null) AppDomain.CurrentDomain.AssemblyLoad -= _handler;
    }
}
