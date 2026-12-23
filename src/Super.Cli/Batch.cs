using System.Diagnostics;

namespace Super.Cli;

internal sealed record Batch(string Root, string? Branch, UiProject[] Projects)
{
    internal Change[] Changes { get; } = Merge(Projects.SelectMany(p => p.Changes));

    // Two manifests can identify the same workflow. Preview and apply an
    // identical edit once, retaining both reports. Refuse ambiguous writes.
    private static Change[] Merge(IEnumerable<Change> changes)
    {
        var files = new Dictionary<string, Change>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            string path = change.Source.Path;
            if (files.TryAdd(path, change)) continue;
            var previous = files[path];
            if (previous.Source.Path != path || previous.Updated != change.Updated ||
                previous.Source.Text != change.Source.Text || !previous.Source.SameEncoding(change.Source))
                throw new InvalidDataException($"Conflicting edits to {path}. Review the overlapping project paths.");
        }
        return files.Values.ToArray();
    }

    internal static Batch[] Plan(Options options)
    {
        if (options.Target != "--repos")
        {
            string path = Path.GetFullPath(options.Path);
            var projects = options.Target == "--tree" ? UiProject.Find(path) : [path];
            var plans = projects.Select(Inspect).ToArray();
            return [new(options.Target == "--tree" ? path : plans.Single().Folder, null, plans)];
        }

        string list = Path.GetFullPath(options.Path);
        var roots = File.ReadLines(list).Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => Path.TrimEndingDirectorySeparator(Path.GetFullPath(line, Path.GetDirectoryName(list)!)))
            .ToArray();
        if (roots.Length == 0 || roots.Distinct(StringComparer.OrdinalIgnoreCase).Count() != roots.Length)
            throw new InvalidDataException("List each local Git root exactly once.");
        var batches = new List<Batch>();
        var repositories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            SourceFile.RequireOrdinaryPath(root);
            if (!Path.Exists(Path.Combine(root, ".git")) || Git(root, "rev-parse", "--show-prefix").Length != 0)
                throw new InvalidDataException("Each repository path must be the root of a local Git worktree.");
            var batch = new Batch(root, options.Inject ? options.Branch : null,
                UiProject.Find(root, singleRepository: true).Select(Inspect).ToArray());
            if (batch.Branch != null && batch.Changes.Length != 0)
            {
                // Linked worktrees share refs. Detect a collision before switching
                // branches or committing any changes in the first worktree.
                var common = Git(root, "rev-parse", "--path-format=absolute", "--git-common-dir");
                if (!Path.IsPathFullyQualified(common))
                    throw new InvalidDataException("Use a Git version supporting rev-parse --path-format=absolute.");
                if (!repositories.Add(common))
                    throw new InvalidDataException("Choose only one worktree per repository for injection.");
                Git(root, "check-ref-format", "--branch", batch.Branch);
                if (Git(root, "branch", "--list", batch.Branch).Length > 0)
                    throw new InvalidDataException($"Branch already exists in {root}. Choose a new --branch.");
                batch.RequireClean();
                if (!options.DryRun)
                {
                    Git(root, "var", "GIT_AUTHOR_IDENT");
                    Git(root, "var", "GIT_COMMITTER_IDENT");
                }
                foreach (var file in batch.Paths)
                    Git(root, "ls-files", "--error-unmatch", "--", file);
            }
            batches.Add(batch);
        }
        return batches.ToArray();

        UiProject Inspect(string file) => UiProject.Inspect(file, options.Inject, options.Version);
    }

    private string[] Paths => Changes.Select(change => Path.GetRelativePath(Root, change.Source.Path)).ToArray();

    private void RequireClean()
    {
        if (Git(Root, "status", "--porcelain", "--untracked-files=normal").Length != 0)
            throw new InvalidDataException($"Commit or set aside existing changes in {Root} before batch injection.");
    }

    internal void Apply(bool dryRun, TextWriter output)
    {
        var changes = Changes;
        if (changes.Length == 0) return;
        if (dryRun)
        {
            foreach (var change in changes) change.PrintDiff(output, Root);
            return;
        }
        if (Branch != null)
        {
            RequireClean();
            Git(Root, "switch", "-c", Branch);
            output.WriteLine($"Created local branch {Branch} in {Root}");
        }
        Change.Apply(changes);
        if (Branch != null)
        {
            // Pathspecs are literal, tracked files only. Do not stage unrelated changes.
            try { Git(Root, ["commit", "-m", "Initialize Super in UiPath entry points", "--", .. Paths]); }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"{ex.Message} Inspect local changes on {Branch} before retrying.");
            }
            output.WriteLine($"Committed to {Branch} in {Root}");
        }
        foreach (var change in changes) output.WriteLine($"Updated {change.Source.Path}");
    }

    private static string Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo(ProgramPath.Find("git"))
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR" })
            start.Environment.Remove(key);
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var git = Process.Start(start) ?? throw new IOException("Unable to start Git.");
        git.StandardInput.Close();
        var output = git.StandardOutput.ReadToEndAsync();
        var errors = git.StandardError.ReadToEndAsync();
        if (!git.WaitForExit(60000))
        {
            git.Kill(entireProcessTree: true);
            throw new InvalidDataException($"Git timed out in {root}. Check the local branch and working tree.");
        }
        Task.WaitAll(output, errors);
        if (git.ExitCode != 0)
            throw new InvalidDataException($"Git {args[0]} failed in {root}. Check the branch, tracked files and local commit configuration.");
        return output.Result.Trim();
    }
}
