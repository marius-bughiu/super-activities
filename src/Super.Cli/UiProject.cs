using System.Text;
using Super.Shared;

namespace Super.Cli;

internal sealed record Finding(string Code, string File, int Line, string? IdRef, string Message);
internal sealed record WorkflowFile(string Path, bool IsInitialized, IReadOnlyList<ActivityLocation> Activities);
internal sealed record ProjectSettings(bool HasSettingsFolder)
{
    internal const string Guidance = "Keep the Studio defaults or review Project Settings > Super Extensions in Studio. " +
        "The CLI leaves .settings untouched.";
}
internal sealed record ProjectReport(string Project, string? Skipped, ProjectSettings Settings,
    string? Dependency, List<WorkflowFile> Files, List<Finding> Findings, List<string> Manual);
internal sealed record UiProject(string Folder, ProjectReport Report, List<Change> Changes)
{
    internal static UiProject Inspect(string path, bool inject, string? version, IReadOnlySet<string>? selected = null)
    {
        const string manifest = "project.json";
        var location = Path.GetFullPath(path);
        string folder;
        if (Directory.Exists(location)) folder = Path.TrimEndingDirectorySeparator(location);
        else if (Path.GetFileName(location).Equals(manifest, StringComparison.OrdinalIgnoreCase))
            folder = Path.GetDirectoryName(location)!;
        else throw new InvalidDataException("Expected a project folder or project.json.");

        SourceFile.RequireOrdinaryPath(folder);
        var source = SourceFile.Read(Path.Combine(folder, manifest));
        var project = ParseManifest(source.Text);
        var report = new ProjectReport(folder, project.Library ? "Library" : null,
            new(Directory.Exists(Path.Combine(folder, ".settings"))), project.Extensions, [], [], []);
        var result = new UiProject(folder, report, []);
        if (project.Library) return result;

        // Only XAML projects get a new direct dependency. An existing range always stays unresolved.
        var runtime = ProjectManifest.ExactVersion(project.Extensions);
        if (project.Extensions == null && version != null &&
            project.Entries.Any(file => file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
            runtime = version;

        // Report both manifest problems before skipping unsupported workflows.
        result.CheckManifest(source.Path, project, runtime, inject);
        if (project.IsWindowsLegacy) return result;

        var nested = new Dictionary<string, LegacyOwner?>(StringComparer.Ordinal);
        foreach (var file in project.Entries)
        {
            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                report.Manual.Add($"SUPER-007 Add the SuperCode adapter for the coded entry point {file}. " +
                    "See https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md");
                continue;
            }

            // Descend only through the normalized entry path. Check each directory before probing inside it.
            var parts = file.Split('/');
            var directory = folder;
            bool unsupported = false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                directory = Path.Combine(directory, parts[i]);
                SourceFile.RequireOrdinaryPath(directory);
                if (selected?.Contains(directory) == true) continue;
                var candidate = Path.Combine(directory, manifest);
                if (!nested.TryGetValue(candidate, out var owner))
                    nested[candidate] = owner = LegacyOwner.Read(candidate);
                if (owner == null || !owner.Owns(directory, string.Join('/', parts[(i + 1)..]))) continue;
                unsupported = true;
                if (owner.Reported) continue;
                result.CheckManifest(candidate, owner.Project, ProjectManifest.ExactVersion(owner.Project.Extensions), inject);
                owner.Reported = true;
            }
            if (unsupported) continue;
            var input = SourceFile.Read(Path.Combine(directory, parts[^1]));
            XamlWorkflow workflow;
            try
            {
                workflow = XamlWorkflow.Parse(file, input.Text);
                if (inject && !workflow.IsInitialized)
                {
                    var updated = workflow.Inject();
                    if (!XamlWorkflow.Parse(file, updated).IsInitialized)
                        throw new InvalidDataException("Could not verify the proposed placement.");
                    result.Changes.Add(new(input, updated));
                }
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"{file}: {ex.Message}");
            }
            report.Files.Add(new(file, workflow.IsInitialized, workflow.Activities));
            if (!workflow.IsInitialized)
                report.Findings.Add(new("SUPER-001", file, workflow.First.Line, workflow.First.IdRef,
                    "Place Super Initialize first or immediately after Load Configuration in the entry sequence."));
        }

        if (report.Files.Count == 0) return result;
        if (project.Extensions == null)
        {
            report.Findings.Insert(0, new("dependency", manifest, 1, null,
                $"Add a direct {ProjectManifest.Package} dependency."));
            if (inject)
            {
                var updated = project.WithDependency(source.Text, version);
                if (ParseManifest(updated).Extensions != $"[{version}]")
                    throw new InvalidDataException("Could not verify the proposed dependency.");
                result.Changes.Insert(0, new(source, updated));
            }
        }
        else if (version != null && runtime != version)
        {
            throw new InvalidDataException("The existing M.Super.Extensions dependency differs. " +
                "Review it in Studio or omit --version to keep it.");
        }

        report.Manual.Add(ProjectSettings.Guidance);
        return result;
    }

    private static ProjectManifest ParseManifest(string text)
    {
        try { return ProjectManifest.Parse(text); }
        // GetString rejects unpaired surrogates in JSON escapes.
        catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid Unicode in project.json.", ex); }
    }

    private sealed class LegacyOwner(ProjectManifest project)
    {
        // APFS can resolve composed and decomposed spellings to the same entry.
        // Normalize only the lookup keys, never a path used for file access.
        private readonly ILookup<string, string> _entries = project.Entries.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
        private static string Key(string path)
        {
            if (Ascii.IsValid(path)) return path;
            var key = new StringBuilder(path.Length);
            foreach (char c in path.Normalize(NormalizationForm.FormD))
            {
                // OrdinalIgnoreCase does not expand sharp S or ligatures. Limit compatibility
                // decomposition to case folds so unrelated names like ① and 1 stay distinct.
                if (c is 'ß' or 'ẞ') key.Append("ss");
                else if (c is '\u0149' or '\u017f' or '\u0587' or '\u1e9a' or
                         >= '\ufb00' and <= '\ufb06' or >= '\ufb13' and <= '\ufb17')
                    key.Append(c.ToString().Normalize(NormalizationForm.FormKD));
                else key.Append(c);
            }
            return key.ToString();
        }

        internal ProjectManifest Project { get; } = project;
        internal bool Reported { get; set; }

        internal bool Owns(string directory, string relative) =>
            _entries[Key(relative)].Any(entry => entry == relative || !DistinctPaths(directory, relative, entry));

        // Only a directory that lists both exact names proves they are separate.
        // Stay on the selected path even if the other spelling names a different directory.
        private static bool DistinctPaths(string directory, string relative, string entry)
        {
            var selected = relative.Split('/');
            var declared = entry.Split('/');
            for (int i = 0; i < selected.Length; i++)
            {
                if (i > 0)
                {
                    directory = Path.Combine(directory, selected[i - 1]);
                    SourceFile.RequireOrdinaryPath(directory);
                }
                if (selected[i] == declared[i]) continue;
                bool foundSelected = false, foundDeclared = false;
                foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    var name = Path.GetFileName(path);
                    foundSelected |= name == selected[i];
                    foundDeclared |= name == declared[i];
                    if (foundSelected && foundDeclared) return true;
                }
            }
            return false;
        }

        internal static LegacyOwner? Read(string path)
        {
            SourceFile source;
            try { source = SourceFile.Read(path); }
            catch (FileNotFoundException) { return null; }
            var project = ParseManifest(source.Text);
            return project.IsWindowsLegacy ? new(project) : null;
        }
    }

    private void CheckManifest(string path, ProjectManifest project, string? runtime, bool inject)
    {
        if (project.IsWindowsLegacy)
            Problem("unsupported-target", "Super does not support Windows-Legacy. Convert the project to Windows in Studio " +
                "or use a cross-platform project before adding Super.");
        if (ProjectManifest.ExactVersion(project.AppInsights) == "1.0.1" &&
            runtime?.StartsWith("2.", StringComparison.Ordinal) == true)
            Problem("incompatible-dependency", $"{ProjectManifest.AppInsightsPackage} 1.0.1 is incompatible with {ProjectManifest.Package} 2.x. " +
                $"Upgrade both packages together in Studio or keep {ProjectManifest.Package} 1.0.1.");

        void Problem(string code, string message)
        {
            if (inject) throw new InvalidDataException($"{path}: {message}");
            Report.Findings.Add(new(code, DiskPaths.Relative(Folder, path), 1, null, message));
        }
    }

    // unreadable: Gets each folder that cannot be read. Without it, such a folder or an empty result is an error.
    internal static IReadOnlyList<string> Find(string directory, bool singleRepository = false, Action<string>? unreadable = null)
    {
        var found = new List<string>();
        var folders = new Stack<string>();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        folders.Push(root);
        while (folders.TryPop(out string? folder))
        {
            try
            {
                if (folder == root) SourceFile.RequireOrdinaryPath(folder);
                else if (DiskPaths.IsLink(folder)) continue;
                // File.Exists is also false if the user may list the folder and not open its files.
                if (File.Exists(Path.Combine(folder, "project.json")) || unreadable != null && Directory.GetFiles(folder, "project.json").Length > 0) found.Add(folder);
                foreach (var child in Directory.GetDirectories(folder))
                {
                    if (Path.GetFileName(child) is ".git" or ".local" or ".settings" or ".nuget" or "node_modules" or "bin" or "obj") continue;
                    if (singleRepository && Path.Exists(Path.Combine(child, ".git"))) continue;
                    folders.Push(child);
                }
            }
            catch (Exception ex) when (unreadable != null && ex is IOException or UnauthorizedAccessException) { unreadable!(folder); }
        }
        if (found.Count == 0 && unreadable == null) throw new InvalidDataException("No project.json found under the selected folder.");
        return found.Order(StringComparer.Ordinal).ToArray();
    }
}
