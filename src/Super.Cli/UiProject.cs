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
    internal static UiProject Inspect(string path, bool inject, string? version)
    {
        const string manifest = "project.json";
        var location = Path.GetFullPath(path);
        string folder;
        if (Directory.Exists(location)) folder = location;
        else if (Path.GetFileName(location).Equals(manifest, StringComparison.OrdinalIgnoreCase))
            folder = Path.GetDirectoryName(location)!;
        else throw new InvalidDataException("Expected a project folder or project.json.");

        SourceFile.RequireOrdinaryPath(folder);
        var source = SourceFile.Read(Path.Combine(folder, manifest));
        var project = ProjectManifest.Parse(source.Text);
        var report = new ProjectReport(folder, project.Library ? "Library" : null,
            new(Directory.Exists(Path.Combine(folder, ".settings"))), project.Extensions, [], [], []);
        var result = new UiProject(folder, report, []);
        if (project.Library) return result;

        if (project.IsWindowsLegacy)
        {
            const string message = "Super does not support Windows-Legacy. Convert the project to Windows in Studio " +
                "or use a cross-platform project before adding Super.";
            if (inject) throw new InvalidDataException($"{source.Path}: {message}");
            report.Findings.Add(new("unsupported-target", manifest, 1, null, message));
        }

        // Only XAML projects get a new direct dependency. An existing range always stays unresolved.
        var runtime = ProjectManifest.ExactVersion(project.Extensions);
        if (project.Extensions == null && version != null &&
            project.Entries.Any(file => file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
            runtime = version;

        if (ProjectManifest.ExactVersion(project.AppInsights) == "1.0.1" &&
            runtime?.StartsWith("2.", StringComparison.Ordinal) == true)
        {
            const string message = $"{ProjectManifest.AppInsightsPackage} 1.0.1 is incompatible with {ProjectManifest.Package} 2.x. " +
                $"Upgrade both packages together in Studio or keep {ProjectManifest.Package} 1.0.1.";
            if (inject) throw new InvalidDataException($"{source.Path}: {message}");
            report.Findings.Add(new("incompatible-dependency", manifest, 1, null, message));
        }

        // Report both manifest problems before skipping unsupported workflows.
        if (project.IsWindowsLegacy) return result;

        foreach (var file in project.Entries)
        {
            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                report.Manual.Add($"SUPER-007 Add the SuperCode adapter for the coded entry point {file}. " +
                    "See https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md");
                continue;
            }

            var target = folder;
            foreach (var component in file.Split('/'))
            {
                target = Path.Combine(target, component);
                SourceFile.RequireOrdinaryPath(target);
            }
            var input = SourceFile.Read(target);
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
                if (ProjectManifest.Parse(updated).Extensions != $"[{version}]")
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

    // unreadable: Gets each folder that cannot be read. Without it, such a folder or an empty result is an error.
    internal static IReadOnlyList<string> Find(string directory, bool singleRepository = false, Action<string>? unreadable = null)
    {
        var found = new List<string>();
        var folders = new Stack<string>();
        string root = Path.GetFullPath(directory);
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
