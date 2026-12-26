namespace Super.CodingAgents.Activities;

/// <summary>Refuses a working folder that has more in it than the work of an agent.</summary>
internal static class AgentFolder
{
    /// <summary>Returns the full path of a folder in which an agent can work.</summary>
    /// <param name="folder">Path from the workflow.</param>
    /// <param name="home">Home folder of the user, or blank if there is none.</param>
    internal static string Check(string? folder, string home)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.Contains('\0') || !Path.IsPathFullyQualified(folder)) throw NoFullPath();
        var full = Clean(folder);
        // Windows has more names for each folder, which start like this. The comparison below does not know them.
        if (new[] { @"\\?\", @"\\.\", @"\??\" }.Any(start => full.StartsWith(start, StringComparison.Ordinal))) throw NoFullPath();
        if (!Directory.Exists(full)) throw new CodingAgentException("The working folder of the agent does not exist.");

        string target;
        try { target = Follow(full); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CodingAgentException("Cannot see where the path of the working folder leads. Use a path without links, in folders that the user of the robot can read.");
        }
        // The home folder holds credentials and the settings of the agent itself. Each folder above it contains them too.
        var homes = Homes(home);
        if (new[] { full, target }.Any(path => Path.GetDirectoryName(path) == null || homes.Any(one => IsIn(one, path))))
            throw new CodingAgentException("An agent cannot work in a whole drive, in the home folder of the user or in a folder above it. Use a folder with only the files that it needs.");
        return full;
    }

    private static CodingAgentException NoFullPath() => new("The working folder of an agent needs a full path. On Windows it starts with a drive or a share.");

    private static string Clean(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // The home folder can be behind a link too.
    private static List<string> Homes(string home)
    {
        var all = new List<string>();
        if (home.Length == 0) return all;
        all.Add(Clean(home));
        // It can be missing or closed to this user.
        try { all.Add(Follow(all[0])); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return all;
    }

    private static bool IsIn(string path, string folder) => (path + Path.DirectorySeparatorChar).StartsWith(folder + Path.DirectorySeparatorChar,
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>The path without links and junctions. .NET follows only the last part of a path, so this takes one part after the other.</summary>
    private static string Follow(string path)
    {
        var reached = Path.GetPathRoot(path)!;
        var steps = new Stack<string>(Steps(path));
        for (int links = 0; steps.TryPop(out var step);)
        {
            // Only the target of a link can still have this step.
            if (step == "..")
            {
                reached = Path.GetDirectoryName(reached) ?? reached;
                continue;
            }
            var folder = new DirectoryInfo(Path.Combine(reached, step));
            var (place, target) = OperatingSystem.IsWindows() ? FollowOnWindows(folder) : (folder.FullName, folder.LinkTarget);
            if (target == null) reached = place;
            else
            {
                // Links can lead in a circle. Linux gives up after the same number.
                if (++links > 40) throw new IOException();
                if (Path.IsPathRooted(target)) reached = Path.GetPathRoot(target)!;
                foreach (var next in Steps(target)) steps.Push(next);
            }
        }
        return reached;

        // The last step comes first, because a stack returns what it got last.
        static IEnumerable<string> Steps(string path) => path[Path.GetPathRoot(path)!.Length..]
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Where(step => step != ".").Reverse();
    }

    /// <summary>The place of a folder, or the target of a link that needs more steps.</summary>
    private static (string Place, string? Target) FollowOnWindows(DirectoryInfo folder)
    {
        // The search for a target needs the right to list the folder above, which not every user has.
        if ((folder.Attributes & FileAttributes.ReparsePoint) == 0) return (folder.FullName, null);
        // Windows returns a path without any other link.
        try { return (folder.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? folder.FullName, null); }
        // It has none on a volume without a drive letter, where the profile of the user can be. Then each link is followed by itself, up to
        // the one that leads to the volume. .NET 6 returns that target without the start that makes it a path.
        catch (IOException) { return (folder.FullName, folder.LinkTarget is { } target && Path.IsPathFullyQualified(target) ? target : null); }
    }
}
