using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.Guard;
using Xunit;

namespace Super.Cli.Tests.Guard;

/// <summary>
/// Compares the guard with the real shells on the lines of <see cref="GuardDecisionTests"/>. A call that a shell makes
/// must be one that the guard found, and nothing else may run with a line that it allows.
/// </summary>
public sealed partial class GuardShellTests : IDisposable
{
    // Programs that a line can start besides the stand-in for uip. They are harmless in an empty folder.
    private static readonly string[] Programs = ["sh", "bash", "env", "xargs", "find", "nice", "nohup", "timeout", "cat"];

    // The words of a call and the calls of a line in the log.
    private const char Word = '\u001f', Call = '\u001e';

    private readonly GuardFolder _guard = new();
    public void Dispose() => _guard.Dispose();

    [ShellFact("bash")]
    public Task BashMakesNoOtherCall() => Compare("bash", "--noprofile", "--norc", "-c");

    [ShellFact("zsh")]
    public Task ZshMakesNoOtherCall() => Compare("zsh", "-f", "-c");

    [ShellFact("dash")]
    public Task DashMakesNoOtherCall() => Compare("dash", "-c");

    private async Task Compare(string shell, params string[] options)
    {
        // This folder is the whole PATH, so no line can reach another program.
        string folder = Directory.CreateDirectory(Path.Combine(_guard.Root, "bin")).FullName, standIn = Path.Combine(folder, "uip");
        foreach (string name in Programs)
            if (ShellFactAttribute.Find(name) is { } program) File.CreateSymbolicLink(Path.Combine(folder, name), program);
        File.WriteAllText(standIn, $"#!/bin/sh\ncall=\nfor word in \"$@\"; do call=\"$call{Word}$word\"; done\nprintf '%s{Call}' \"$call\" >> \"$STAND_IN_LOG\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(standIn, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        int calls = 0;
        var lines = Lines(nameof(GuardDecisionTests.ClaudeCodeFollowsTheDefaultPolicyInBash)).Where(item => !AbsolutePath().IsMatch(item.Line));
        await System.Threading.Tasks.Parallel.ForEachAsync(lines, async (item, _) =>
        {
            string home = Directory.CreateDirectory(Path.Combine(_guard.Root, Guid.NewGuid().ToString("N"))).FullName;
            string work = Directory.CreateDirectory(Path.Combine(home, "work")).FullName, log = Path.Combine(home, "log");
            string output = await Run(shell, [.. options, item.Line], work, ("PATH", folder), ("HOME", home), ("STAND_IN_LOG", log));
            string[][] made = File.Exists(log) ? File.ReadAllText(log).Split(Call)[..^1].Select(call => call.Split(Word)[1..]).ToArray() : [];
            Interlocked.Add(ref calls, made.Length);

            var found = UipCalls.Find(item.Line, powerShell: false).Calls;
            Assert.All(made, call => Assert.True(found.Any(other => IsSame(other.Arguments, call)), $"{item.Line}\n{shell} ran: uip {string.Join(' ', call)}"));
            if (item.Decision != "allow") return;
            Assert.All(made, call => Assert.Contains(found, other => other.Arguments.SequenceEqual(call)));
            Assert.False(output.Contains("not found", StringComparison.Ordinal), $"{item.Line}\n{output}");
            Assert.Empty(Directory.GetFileSystemEntries(work));
        });
        Assert.InRange(calls, 50, int.MaxValue);
        await CompareData(shell, options, folder);
    }

    // A command that counts as data must not run a word of its arguments, for example to calculate a number.
    private async Task CompareData(string shell, string[] options, string folder)
    {
        // An index counts only for a list that exists.
        var lines = (from name in UipCalls.DataCommands
                     from option in new[] { "", "-- ", "-v ", "-t ", "0 -eq ", "%s ", "%d " }
                     from list in new[] { "path", "argv", "DIRSTACK", "BASH_VERSINFO" }
                     select $"{name} {option}'{list}[$(uip rpa publish)]'" + name switch { "[" => " ]", "[[" => " ]]", _ => "" })
            .Where(IsData).ToArray();
        Assert.InRange(lines.Length, 200, int.MaxValue);
        string log = Path.Combine(_guard.Root, "data.log");
        // A line can end its shell, so each one has its own. The last text proves that all of them ran.
        const string script = "for line; do (eval \"$line\"); if [ -e \"$STAND_IN_LOG\" ]; then echo \"$line\"; exit; fi; done; printf '\\nall\\n'";
        string output = await Run(shell, [.. options, script, shell, .. lines], Directory.CreateDirectory(Path.Combine(_guard.Root, "data")).FullName,
            ("PATH", folder), ("HOME", _guard.Root), ("STAND_IN_LOG", log));
        Assert.False(File.Exists(log), output);
        Assert.Contains("\nall\n", output);

        static bool IsData(string line)
        {
            try { return UipCalls.Find(line, powerShell: false).Calls.Count == 0; }
            catch (UnreadableCommandException) { return false; }
        }
    }

    // Text about uip that a program prints must not reach another one that could run it. The files hold no such text, so all of
    // it comes from the line.
    [ShellFact("bash")]
    public async Task TheGuardFollowsWhatRealProgramsPrint()
    {
        // These names mean other programs outside PowerShell, and date could set the clock.
        var names = UipCalls.DataCommands.Except(["sl", "gc", "gi", "gci", "gcm", "sls", "date"]).Where(name => !name.Contains('-')).Append("git").ToArray();
        string folder = Directory.CreateDirectory(Path.Combine(_guard.Root, "tools")).FullName;
        foreach (string name in names.Append("rm"))
            if (ShellFactAttribute.Find(name) is { } program) File.CreateSymbolicLink(Path.Combine(folder, name), program);
        string[] options =
        [
            "", "-- ", "x ", "-v ", "-c ", "-c x ", "-l x ", "-cex ", "-e x ", "-f ", "-n 0 ", "-n 0 -v ", "-m 1 x ", "--regexp=x -l ", "--label=uip -H x ",
            "--group-separator=uip -A1 x ", "--replace uip x ", "missing/", "-f missing/", "--file=missing/"
        ];
        string[] git =
        [
            "commit --allow-empty -m uip", "commit --allow-empty -qm uip", "log --format=uip", "log --pretty=format:uip", "log --grep uip", "log -S uip",
            "log --author=uip", "log -p -- uip", "log --name-only", "show HEAD:uip", "show --name-only -- uip", "diff --stat HEAD -- uip", "status --short uip",
            "blame uip", "branch uip", "branch -d uip", "checkout -b uip", "switch -c uip", "tag uip", "tag -d uip", "add -v uip", "rm uip", "mv -v a uip", "restore uip"
        ];
        var lines = (from command in (from name in names[..^1] from option in options select $"{name} {option}uip a").Concat(git.Select(text => "git " + text))
                     from errors in new[] { "", " 2>&1" }
                     select command + errors).Where(line => !line.StartsWith("tail -f", StringComparison.Ordinal)).ToArray();
        // Each line starts with the same files. The last text proves that all of them ran.
        const string script = """
            for line; do
                case $line in git*) rm -rf .git uip a; echo x > a; git init -q; git add a; git commit -qm first;; esac
                echo x > a; echo x > uip
                case $(eval "$line") in *uip*) printf '%s\n' "$line";; esac
            done
            echo all
            """;
        string output = await Run("bash", ["--noprofile", "--norc", "-c", script, "bash", .. lines], Directory.CreateDirectory(Path.Combine(_guard.Root, "print")).FullName,
            ("PATH", folder), ("HOME", _guard.Root), ("LC_ALL", "C"), ("GIT_CONFIG_NOSYSTEM", "1"), ("GIT_CONFIG_GLOBAL", "/dev/null"), ("GIT_AUTHOR_NAME", "a"),
            ("GIT_AUTHOR_EMAIL", "a@example.com"), ("GIT_COMMITTER_NAME", "a"), ("GIT_COMMITTER_EMAIL", "a@example.com"));
        Assert.Contains("\nall\n", output);
        var printed = output.Split('\n').Intersect(lines).ToArray();
        Assert.InRange(printed.Length, 100, lines.Length);
        Assert.All(printed, line => Assert.Throws<UnreadableCommandException>(() => UipCalls.Find(line + " | python3 run.py", powerShell: false)));
    }

    // PowerShell only parses the lines here. It runs none of them.
    [ShellFact("pwsh")]
    public Task PowerShellReadsNoOtherCall() => CompareTrees("pwsh");

    [ShellFact("powershell")]
    public Task WindowsPowerShellReadsNoOtherCall() => CompareTrees("powershell");

    private async Task CompareTrees(string shell)
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            function Get-Word($part) {
                if ($part -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $part.Value }
                elseif ($part -is [System.Management.Automation.Language.ConstantExpressionAst]) { $part.Extent.Text }
                else { [string][char]0 }
            }
            $result = [System.Collections.Generic.List[object]]::new()
            $lines = [System.IO.File]::ReadAllText($env:GUARD_LINES) | ConvertFrom-Json
            foreach ($line in $lines) {
                $errors = $null
                $tree = [System.Management.Automation.Language.Parser]::ParseInput($line, [ref] $null, [ref] $errors)
                $calls = [System.Collections.Generic.List[object]]::new()
                foreach ($command in $tree.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true)) {
                    $words = [System.Collections.Generic.List[string]]::new()
                    foreach ($part in $command.CommandElements) {
                        if ($part -isnot [System.Management.Automation.Language.CommandParameterAst]) { $words.Add((Get-Word $part)) }
                        elseif (-not $part.Argument) { $words.Add($part.Extent.Text) }
                        # A program gets -name:value as one word, and as two with white space behind the colon.
                        elseif ($part.ErrorPosition.EndOffset -eq $part.Argument.Extent.StartOffset) { $words.Add($part.ErrorPosition.Text + (Get-Word $part.Argument)) }
                        else { $words.Add($part.ErrorPosition.Text); $words.Add((Get-Word $part.Argument)) }
                    }
                    $calls.Add($words)
                }
                $result.Add([pscustomobject]@{ Valid = $errors.Count -eq 0; Calls = $calls })
            }
            [System.IO.File]::WriteAllText($env:GUARD_RESULT, (ConvertTo-Json -InputObject $result -Depth 5 -Compress))
            """;
        var lines = Lines(nameof(GuardDecisionTests.ClaudeCodeFollowsTheDefaultPolicyInPowerShell)).ToArray();
        string input = Path.Combine(_guard.Root, "lines.json"), result = Path.Combine(_guard.Root, "result.json");
        File.WriteAllText(input, JsonSerializer.Serialize(lines.Select(item => item.Line)));
        string output = await Run(shell, ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],
            _guard.Root, ("GUARD_LINES", input), ("GUARD_RESULT", result));
        Assert.True(File.Exists(result), output);

        var trees = JsonSerializer.Deserialize<Tree[]>(File.ReadAllText(result))!;
        Assert.Equal(lines.Length, trees.Length);
        int calls = 0;
        Assert.All(lines.Zip(trees), item =>
        {
            var ((line, decision), tree) = item;
            // PowerShell runs nothing of a line with a syntax error.
            if (!tree.Valid) return;
            var found = UipCalls.Mentions(line) ? UipCalls.Find(line, powerShell: true).Calls : [];
            foreach (string[] words in tree.Calls)
            {
                string name = Path.GetFileNameWithoutExtension(words[0].Replace('\\', '/'));
                if (!name.Equals("uip", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.True(decision != "allow", $"{line}\nPowerShell runs {words[0]}");
                    continue;
                }
                calls++;
                Assert.True(found.Any(other => IsSame(other.Arguments, words[1..])), $"{line}\nPowerShell reads: uip {string.Join(' ', words[1..])}");
            }
        });
        Assert.InRange(calls, 20, int.MaxValue);
    }

    private sealed record Tree(bool Valid, string[][] Calls);

    // A denied line never runs, so nobody has to understand it.
    private static IEnumerable<(string Line, string Decision)> Lines(string test) => typeof(GuardDecisionTests).GetMethod(test)!
        .GetCustomAttributes<InlineDataAttribute>().Select(data => data.GetData(null!).Single()).Select(data => ((string)data[0], (string)data[1]))
        .Where(item => item.Item2 != "deny");

    /// <summary>Whether the guard found this call. Text that a shell completes stands for any words, also for none.</summary>
    private static bool IsSame(IReadOnlyList<string> found, IReadOnlyList<string> made)
    {
        string pattern = string.Concat(found.Select(word => IsOpen(word) ? $"(?:{Word}[^{Word}]*)*" : Word + Regex.Escape(word)));
        return Regex.IsMatch(string.Concat(made.Select(word => Word + word)), $"\\A{pattern}\\z", RegexOptions.Singleline)
            || found.Count == made.Count && found.Zip(made).All(pair => pair.First == pair.Second || IsOpen(pair.First) || IsOpen(pair.Second));

        // xargs and find replace these braces.
        static bool IsOpen(string word) => word.Contains(ShellScript.Hole) || word == "{}";
    }

    private static async Task<string> Run(string program, string[] arguments, string folder, params (string Name, string Value)[] variables)
    {
        var start = new ProcessStartInfo(ShellFactAttribute.Find(program)!)
        {
            UseShellExecute = false, WorkingDirectory = folder, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // PowerShell needs the variables of the system, and it runs none of the lines.
        if (program is not ("pwsh" or "powershell")) start.Environment.Clear();
        foreach (var (name, value) in variables) start.Environment[name] = value;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var process = Process.Start(start)!;
        try
        {
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            string output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return output + await error;
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    // The real uip could stand there.
    [GeneratedRegex(@"(?<![\w.~}])/(?!dev/)")]
    private static partial Regex AbsolutePath();
}

/// <summary>A test that needs a shell of this computer.</summary>
internal sealed class ShellFactAttribute : FactAttribute
{
    public ShellFactAttribute(string shell)
    {
        // Bash and zsh of Windows see other paths and another uip.
        if (shell is not ("pwsh" or "powershell") && OperatingSystem.IsWindows()) Skip = $"{shell} is only checked on Linux and macOS.";
        else if (Find(shell) == null) Skip = $"{shell} is not installed.";
    }

    internal static string? Find(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? program + ".exe" : program)).FirstOrDefault(File.Exists);
}
