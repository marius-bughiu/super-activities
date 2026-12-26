using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>Why a launcher could run something else than its author reviewed.</summary>
internal enum PackageProblem
{
    /// <summary>A package has no exact version, or an image no digest.</summary>
    Unpinned,
    /// <summary>An unknown option stands before the package. What follows can be its value or the package.</summary>
    Unclear
}

/// <summary>
/// Programs such as npx download a package and run it. Without a version they take the newest one, so every release of
/// its author runs on the robot at once. Containers have the same problem with tags.
/// </summary>
internal static class PackageLauncher
{
    /// <param name="Exact">What a package with its exact version looks like.</param>
    /// <param name="Main">Options that name the package. The first word that is no option then is a command inside it.</param>
    /// <param name="Extra">Options that add packages to the one that runs.</param>
    /// <param name="Valued">Other options with a value, which would pass for the package.</param>
    /// <param name="Flags">Options without a value. After any other one, the package cannot be told from a value.</param>
    private sealed record Family(Regex Exact, string[] Main, string[] Extra, string[] Valued, string[] Flags);

    // npm and NuGet read "1" and "1.2" as ranges. Python does not.
    private static readonly Regex Exact = new(@"\A(?:@[^/@\s]+/)?[^@=\s/:]+@\d+(?:\.\d+){2,}[0-9A-Za-z.+-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex ExactPython = new(@"\A[^@=\s/:,]+(?:@|==)\d+(?:\.\d+)*[0-9A-Za-z.+!-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex Digest = new(@"\A[^@\s]+@sha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex CommandSwitch = new(@"\A(?:/[^/]*)*?/[ck](?<rest>.*)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    // "-c" is missing on purpose. It has a value for npm and none for pnpm.
    private static readonly Family Npm = new(Exact, ["-p", "--package"], [],
        Words("--allow-build --cache --call --globalconfig --loglevel --node-options --prefix --registry --reporter --script-shell --userconfig --workspace"),
        Words("-d -f -g -q -s -y --bun --force --foreground-scripts --global --ignore-existing --ignore-scripts --legacy-peer-deps --no --no-audit " +
            "--no-fund --no-install --no-progress --no-update-notifier --offline --prefer-offline --prefer-online --quiet --silent --verbose --yes"));
    private static readonly Family Python = new(ExactPython, ["--from", "--spec"], ["-w", "--with"],
        Words("-b -c -C -f -i -p -P --allow-insecure-host --build-constraints --cache-dir --color --config-file --config-setting --constraints " +
            "--default-index --directory --env-file --exclude-newer --exclude-newer-package --extra --extra-index-url --find-links --fork-strategy --group " +
            "--index --index-strategy --index-url --keyring-provider --link-mode --no-binary-package --no-build-isolation-package --no-build-package " +
            "--no-extra --no-group --only-group --overrides --package --pip-args --prerelease --project --python --python-platform --refresh-package " +
            "--reinstall-package --resolution --torch-backend --upgrade-package --with-editable --with-requirements"),
        Words("-m -n -q -s -U -v --active --all-extras --all-groups --all-packages --compile-bytecode --exact --fetch-missing-python --frozen --gui-script " +
            "--isolated --locked --managed-python --module --native-tls --no-binary --no-build --no-build-isolation --no-cache --no-config " +
            "--no-default-groups --no-dev --no-editable --no-env-file --no-index --no-managed-python --no-progress --no-project --no-python-downloads " +
            "--no-sources --no-sync --offline --only-dev --path --pypackages --quiet --refresh --reinstall --script --system-certs --system-site-packages " +
            "--upgrade --verbose"));
    private static readonly Family NuGet = new(Exact, [], [], Words("-v --add-source --configfile --framework --source --verbosity"),
        Words("-y --allow-roll-forward --disable-parallel --ignore-failed-sources --interactive --no-cache --no-http-cache --prerelease --yes"));
    // https://docs.docker.com/reference/cli/docker/container/run/
    private static readonly Family Container = new(Digest, [], [],
        Words("-a -c -e -h -l -m -p -u -v -w --add-host --annotation --attach --blkio-weight --blkio-weight-device --cap-add --cap-drop --cgroup-parent " +
            "--cgroupns --cidfile --cpu-period --cpu-quota --cpu-rt-period --cpu-rt-runtime --cpu-shares --cpus --cpuset-cpus --cpuset-mems --detach-keys " +
            "--device --device-cgroup-rule --device-read-bps --device-read-iops --device-write-bps --device-write-iops --dns --dns-option --dns-search " +
            "--domainname --entrypoint --env --env-file --expose --gpus --group-add --health-cmd --health-interval --health-retries " +
            "--health-start-interval --health-start-period --health-timeout --hostname --ip --ip6 --ipc --isolation --label --label-file --link " +
            "--link-local-ip --log-driver --log-opt --mac-address --memory --memory-reservation --memory-swap --memory-swappiness --mount --name --net " +
            "--network --network-alias --oom-score-adj --pid --pids-limit --platform --publish --pull --restart --runtime --security-opt --shm-size " +
            "--stop-signal --stop-timeout --storage-opt --sysctl --tmpfs --ulimit --user --userns --uts --volume --volume-driver --volumes-from --workdir"),
        Words("-d -i -P -q -t --detach --init --interactive --no-healthcheck --oom-kill-disable --privileged --publish-all --quiet --read-only --rm " +
            "--sig-proxy --tty"));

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

    private static string[] Words(string text) => text.Split(' ');

    /// <summary>The name of a program without its folder and Windows extension.</summary>
    internal static string NameOf(string command)
    {
        // Windows ignores spaces and dots at the end of a file name.
        var name = command.Split('/', '\\')[^1].TrimEnd(' ', '.');
        return Regex.Replace(name, @"\.(?:exe|cmd|bat|com)\z", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// The package or the command that a program such as npx starts, with the arguments that it gets. Null for a program that is
    /// no such launcher. Empty if it starts nothing, or if an unknown option could have the next word as its value.
    /// </summary>
    internal static List<string>? NpmCommand(List<string> line)
    {
        string program = NameOf(line[0]).ToLowerInvariant();
        var launchers = Launchers.Where(launcher => launcher.Family == Npm && launcher.Program == program).ToList();
        if (launchers.Count == 0) return null;
        // npm keeps every option in front of "--" for itself. The others pass on all words behind the package.
        int own = program != "npm" ? 0 : line.IndexOf("--") is > 0 and var end ? end : line.Count;
        int found = 0;
        for (int i = 1; i < line.Count; i++)
        {
            if (!line[i].StartsWith('-'))
            {
                if (launchers.Any(launcher => launcher.Words.Length == found))
                    return line.Where((word, index) => index >= i && (index > own || !word.StartsWith('-'))).ToList();
                launchers.RemoveAll(launcher => launcher.Words[found] != line[i]);
                found++;
            }
            else if (Npm.Main.Contains(line[i]) || Npm.Valued.Contains(line[i])) i++;
            else if (line[i] != "--" && !line[i].Contains('=') && !Npm.Flags.Contains(line[i])) break;
        }
        return [];
    }

    /// <summary>Why the command could run whatever version is the newest, or null if it does not.</summary>
    internal static PackageProblem? Check(string command, IReadOnlyList<string> arguments)
    {
        string program = NameOf(command).ToLowerInvariant();
        if (program == "cmd") return CheckForCmd(arguments);
        return Launchers.Where(launcher => launcher.Program == program)
            .Select(launcher => After(launcher.Words, arguments) is { } start
                ? Check([.. PackageOptions(arguments.Take(start).ToList(), launcher.Family), .. arguments.Skip(start)], launcher.Family, launcher.OnlyExtra) : null)
            .FirstOrDefault(problem => problem != null);
    }

    // Many instructions for Windows start npx through cmd.exe, as "/c npx", "/d /s /c npx" or with the whole line as one argument.
    private static PackageProblem? CheckForCmd(IReadOnlyList<string> arguments)
    {
        for (int i = 0; i < arguments.Count && arguments[i].StartsWith('/'); i++)
        {
            if (CommandSwitch.Match(arguments[i]) is not { Success: true } match) continue;
            var line = arguments.Skip(i + 1).Prepend(match.Groups["rest"].Value).Where(part => part.Length > 0).ToList();
            if (line.Count == 0) return null;
            var problem = Check(line[0], line.Skip(1).ToList());
            // With a space, the first part is a path or already several words of the line.
            if (problem != null || !line[0].Any(char.IsWhiteSpace)) return problem;
            var words = line.SelectMany(part => part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Select(word => word.Trim('"')).ToList();
            return words.Count > 0 ? Check(words[0], words.Skip(1).ToList()) : null;
        }
        return null;
    }

    /// <summary>
    /// The position after the words that make a program a launcher, or null if it is none. An option before them can have
    /// a value, which cannot be told from a word. After an option, the words count wherever they are.
    /// </summary>
    private static int? After(string[] words, IReadOnlyList<string> arguments)
    {
        int found = 0;
        bool option = false;
        for (int i = 0; ; i++)
        {
            if (found == words.Length) return i;
            if (i == arguments.Count) return null;
            if (arguments[i].StartsWith('-')) option = true;
            else if (arguments[i] == words[found]) found++;
            else if (!option) return null;
        }
    }

    // npm and pnpm also read them in front of the word, as in "pnpm --package=name@1.2.3 dlx name". Nothing else counts there.
    private static IEnumerable<string> PackageOptions(List<string> arguments, Family family)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            string option = arguments[i].Split('=')[0];
            if (!family.Main.Contains(option) && !family.Extra.Contains(option)) continue;
            yield return arguments[i];
            if (option.Length == arguments[i].Length) yield return arguments.ElementAtOrDefault(++i) ?? "";
        }
    }

    private static PackageProblem? Check(List<string> arguments, Family family, bool onlyExtra)
    {
        string? word = null, version = null;
        bool named = false;
        var packages = new List<string>();
        for (int i = 0; i < arguments.Count; i++)
        {
            string option = arguments[i];
            // What follows the package belongs to it.
            if (option == "--")
            {
                word ??= arguments.ElementAtOrDefault(i + 1);
                break;
            }
            if (!option.StartsWith('-'))
            {
                word ??= option;
                // "dnx Package --version 1.2.3" has it after the name.
                if (family != NuGet) break;
                continue;
            }
            string? value = null;
            if (option.StartsWith("--", StringComparison.Ordinal))
            {
                if (option.Split('=', 2) is [var left, var right]) (option, value) = (left, right);
            }
            else
            {
                // "-it" stands for "-i -t", and "-p80" for "-p 80".
                int last = 1;
                while (last < option.Length - 1 && family.Flags.Contains($"-{option[last]}")) last++;
                string rest = option[Math.Min(last + 1, option.Length)..];
                if (last < option.Length) option = $"-{option[last]}";
                // Behind an unknown letter can be more letters, and the last one can have a value.
                if (rest.Length > 0 && family.Main.Concat(family.Extra).Concat(family.Valued).Contains(option))
                    value = rest[0] == '=' ? rest[1..] : rest;
            }
            string Value() => value ?? (++i < arguments.Count ? arguments[i] : "");
            if (family.Main.Contains(option))
            {
                named = true;
                packages.Add(Value());
            }
            else if (family.Extra.Contains(option)) packages.AddRange(Value().Split(','));
            else if (option == "--version" && family == NuGet) version = Value();
            else if (family.Valued.Contains(option)) Value();
            else if (value == null && word == null && !family.Flags.Contains(option) &&
                // "uv run" starts a script. Without an added package behind the option there is nothing to mistake.
                (!onlyExtra || arguments.Skip(i + 1).Any(later => family.Extra.Any(extra => later.StartsWith(extra, StringComparison.Ordinal)))))
                return PackageProblem.Unclear;
        }
        // Nothing to check is nothing to trust.
        if (!named && !onlyExtra) packages.Add(version == null ? word ?? "" : $"{word}@{version}");
        return packages.All(family.Exact.IsMatch) ? null : PackageProblem.Unpinned;
    }
}
