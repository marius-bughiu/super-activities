using System.Text.RegularExpressions;

namespace Super.Mcp.Activities;

/// <summary>
/// Programs such as npx download a package and run it. Without a version they take the newest one, so every release of
/// its author runs on the robot at once. Containers have the same problem with tags.
/// </summary>
internal static class PackageLauncher
{
    /// <param name="Exact">What a package with its exact version looks like.</param>
    /// <param name="Main">Options that name the package. The first word that is no option then is a command inside it.</param>
    /// <param name="Extra">Options that add packages to the one that runs.</param>
    /// <param name="Valued">Other common options with a value, which would pass for the package.</param>
    private sealed record Family(Regex Exact, string[] Main, string[] Extra, string[] Valued);

    // npm and NuGet read "1" and "1.2" as ranges. Python does not.
    private static readonly Regex Exact = new(@"\A(?:@[^/@\s]+/)?[^@=\s/:]+@\d+(?:\.\d+){2,}[0-9A-Za-z.+-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex ExactPython = new(@"\A[^@=\s/:,]+(?:@|==)\d+(?:\.\d+)*[0-9A-Za-z.+!-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex Digest = new(@"@sha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex CommandSwitch = new(@"\A(?:/[^/]*)*?/[ck](?<rest>.*)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Family Npm = new(Exact, ["-p", "--package"], [], ["--registry", "--prefix", "--cache", "--userconfig"]);
    private static readonly Family Python = new(ExactPython, ["--from", "--spec"], ["-w", "--with"],
        ["-p", "--python", "-i", "--index-url", "--extra-index-url", "--index", "--default-index", "--directory", "--with-requirements", "--with-editable"]);
    private static readonly Family NuGet = new(Exact, [], [], ["--source", "--add-source", "--configfile", "--framework", "-v", "--verbosity"]);
    private static readonly Family Container = new(Digest, [], [], []);

    // The words after the program that turn it into a launcher. "uv run" starts a script, but can add packages to it.
    private static readonly (string Program, string[] Words, Family Family, bool OnlyExtra)[] Launchers =
    [
        ("npx", [], Npm, false), ("npm", ["exec"], Npm, false), ("npm", ["x"], Npm, false), ("pnpx", [], Npm, false),
        ("pnpm", ["dlx"], Npm, false), ("yarn", ["dlx"], Npm, false), ("bunx", [], Npm, false), ("bun", ["x"], Npm, false),
        ("uvx", [], Python, false), ("uv", ["tool", "run"], Python, false), ("uv", ["run"], Python, true), ("pipx", ["run"], Python, false),
        ("dnx", [], NuGet, false), ("dotnet", ["dnx"], NuGet, false), ("dotnet", ["tool", "exec"], NuGet, false),
        ("docker", ["run"], Container, false), ("docker", ["container", "run"], Container, false),
        ("podman", ["run"], Container, false), ("podman", ["container", "run"], Container, false),
    ];

    /// <summary>The name of a program without its folder and Windows extension.</summary>
    internal static string NameOf(string command)
    {
        var name = command.Split('/', '\\')[^1];
        return Regex.Replace(name, @"\.(?:exe|cmd|bat|com)\z", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>Whether the command would run whatever version is the newest.</summary>
    internal static bool IsUnpinned(string command, IReadOnlyList<string> arguments)
    {
        string program = NameOf(command).ToLowerInvariant();
        if (program == "cmd") return IsUnpinnedForCmd(arguments);
        return Launchers.Any(launcher => launcher.Program == program && After(launcher.Words, arguments) is { } rest &&
            // An image stands somewhere between options with values. Its digest is unmistakable.
            (launcher.Family == Container ? !rest.Any(Digest.IsMatch) : !Packages(rest, launcher.Family, launcher.OnlyExtra).All(launcher.Family.Exact.IsMatch)));
    }

    // Many instructions for Windows start npx through cmd.exe, as "/c npx", "/d /s /c npx" or with the whole line as one argument.
    private static bool IsUnpinnedForCmd(IReadOnlyList<string> arguments)
    {
        for (int i = 0; i < arguments.Count && arguments[i].StartsWith('/'); i++)
        {
            if (CommandSwitch.Match(arguments[i]) is not { Success: true } match) continue;
            var line = arguments.Skip(i + 1).Prepend(match.Groups["rest"].Value).Where(part => part.Length > 0).ToList();
            var words = line.SelectMany(part => part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Select(word => word.Trim('"')).ToList();
            return line.Count > 0 && (IsUnpinned(line[0], line.Skip(1).ToList()) || words.Count > 0 && IsUnpinned(words[0], words.Skip(1).ToList()));
        }
        return false;
    }

    /// <summary>
    /// The arguments after the words that make a program a launcher, or null if it is none. An option before them can have
    /// a value, which cannot be told from a word. After an option, the words count wherever they are.
    /// </summary>
    private static List<string>? After(string[] words, IReadOnlyList<string> arguments)
    {
        int found = 0;
        bool option = false;
        for (int i = 0; ; i++)
        {
            if (found == words.Length) return arguments.Skip(i).ToList();
            if (i == arguments.Count) return null;
            if (arguments[i].StartsWith('-')) option = true;
            else if (arguments[i] == words[found]) found++;
            else if (!option) return null;
        }
    }

    private static List<string> Packages(List<string> arguments, Family family, bool onlyExtra)
    {
        string? named = null, word = null, version = null;
        var packages = new List<string>();
        for (int i = 0; i < arguments.Count; i++)
        {
            string option = arguments[i];
            if (!option.StartsWith('-'))
            {
                word ??= option;
                // "dnx Package --version 1.2.3" has it after the name. For the others the rest belongs to the package.
                if (family != NuGet) break;
                continue;
            }
            // What follows belongs to the package.
            if (option == "--" && word != null) break;
            string? value = null;
            if (option.Split('=', 2) is [var left, var right]) (option, value) = (left, right);
            string Value() => value ?? (++i < arguments.Count ? arguments[i] : "");
            if (family.Main.Contains(option))
            {
                named = Value();
                packages.Add(named);
            }
            else if (family.Extra.Contains(option)) packages.AddRange(Value().Split(','));
            else if (option == "--version" && family == NuGet) version = Value();
            else if (family.Valued.Contains(option)) Value();
        }
        // Nothing to check is nothing to trust.
        if (named == null && !onlyExtra) packages.Add(version == null ? word ?? "" : $"{word}@{version}");
        return packages;
    }
}
