using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Super.Cli;

/// <summary>Starts Git for a folder without a prompt, a pager or settings of another repository.</summary>
internal static class GitRepository
{
    internal static ProcessStartInfo Command(string folder, params IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(ProgramPath.Find("git"), args)
        {
            WorkingDirectory = folder,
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
        return start;
    }

    /// <summary>
    /// A command that only reads objects. In a partial clone Git would otherwise contact the remote for a missing
    /// object with a program that the repository can choose. Replacements would show other content than the commit has.
    /// </summary>
    private static ProcessStartInfo Read(string folder, params string[] args)
    {
        var start = Command(folder, ["--no-pager", "-c", "core.fsmonitor=false", .. args]);
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "none";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.StandardOutputEncoding = new UTF8Encoding(false);
        return start;
    }

    /// <summary>The ID of the tree of a commit, a tag or a tree.</summary>
    internal static async Task<string> TreeAsync(string folder, string revision, CancellationToken token)
    {
        // The parser refuses this too. An option of git must never come from a branch name.
        if (revision.Length == 0 || revision[0] == '-' || revision.Any(char.IsControl)) throw new InvalidDataException("Expected a branch, a tag or a commit.");
        string id = (await RunAsync(Read(folder, "rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{tree}"),
            "Git does not know one of the versions here. Check the name, the folder and how much history was fetched.", token)).Trim();
        return id.Length is 40 or 64 && id.All(char.IsAsciiHexDigitLower) ? id : throw new InvalidDataException("Git returned no single version.");
    }

    /// <summary>The folder inside the repository, empty or with a slash at the end.</summary>
    internal static async Task<string> PrefixAsync(string folder, CancellationToken token) =>
        (await RunAsync(Read(folder, "rev-parse", "--show-prefix"), "The folder is in no Git repository.", token)).TrimEnd('\r', '\n');

    /// <summary>The ordinary files of a tree. Links and submodules are left out.</summary>
    /// <returns>Exact is false for a name with bytes that are no UTF-8. Several such names can have the same path here.</returns>
    internal static async Task<List<(string Path, bool Exact, string Id)>> FilesAsync(string folder, string tree, CancellationToken token)
    {
        var start = Read(folder, "ls-tree", "-r", "-z", "--full-tree", tree);
        // One character for each byte.
        start.StandardOutputEncoding = Encoding.Latin1;
        string list = await RunAsync(start, "Git cannot list the files of one version.", token);
        var files = new List<(string, bool, string)>();
        foreach (string entry in list.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t');
            if (tab < 0 || entry[..tab].Split(' ') is not ["100644" or "100755", "blob", var id]) continue;
            byte[] name = Encoding.Latin1.GetBytes(entry[(tab + 1)..]);
            string path = Encoding.UTF8.GetString(name);
            files.Add((path, name.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(path)), id));
        }
        return files;
    }

    private static async Task<string> RunAsync(ProcessStartInfo start, string failure, CancellationToken token)
    {
        using var git = Process.Start(start) ?? throw new Win32Exception();
        try
        {
            git.StandardInput.Close();
            var output = git.StandardOutput.ReadToEndAsync(token);
            var errors = git.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(output, errors, git.WaitForExitAsync(token));
            // The message of Git can contain the name of a branch from somebody else.
            return git.ExitCode == 0 ? output.Result : throw new InvalidDataException(failure);
        }
        catch
        {
            Stop(git);
            throw;
        }
    }

    private static void Stop(Process git)
    {
        try { git.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>A clone can leave out the content of files. Then most of them are missing, so this ends the whole command.</summary>
    internal sealed class IncompleteCloneException() : Exception("Git has no content for a file. Fetch the complete commit.");

    /// <summary>Reads objects through one git cat-file. This applies no filter and no text conversion.</summary>
    internal sealed class Objects(string folder) : IDisposable
    {
        private Process? _git;

        internal async Task<byte[]?> ReadAsync(string id, int limit, CancellationToken token)
        {
            // The field can be empty again before the registration ends.
            var git = _git ??= Start();
            using var stop = token.Register(() => Stop(git));
            try
            {
                await git.StandardInput.BaseStream.WriteAsync(Encoding.ASCII.GetBytes(id + "\n"), token);
                await git.StandardInput.BaseStream.FlushAsync(token);
                var output = git.StandardOutput.BaseStream;
                var header = new StringBuilder();
                var one = new byte[1];
                while (true)
                {
                    await output.ReadExactlyAsync(one, token);
                    if (one[0] == '\n') break;
                    if (header.Append((char)one[0]).Length > 200) throw new InvalidDataException("Git returned an unexpected answer.");
                }
                if (header.ToString().Split(' ') is not [_, "blob", var length] || !long.TryParse(length, out long size))
                    throw new IncompleteCloneException();
                if (size > limit)
                {
                    // The next answer would start behind this content.
                    Dispose();
                    return null;
                }
                var content = new byte[size];
                await output.ReadExactlyAsync(content, token);
                await output.ReadExactlyAsync(one, token);
                return content;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                token.ThrowIfCancellationRequested();
                // Git ends at a damaged object. The next file gets a new process.
                Dispose();
                throw new InvalidDataException("Git stopped before it returned the file. Check the repository with git fsck.");
            }
        }

        private Process Start()
        {
            var git = Process.Start(Read(folder, "cat-file", "--batch")) ?? throw new Win32Exception();
            git.ErrorDataReceived += static (_, _) => { };
            git.BeginErrorReadLine();
            return git;
        }

        public void Dispose()
        {
            if (_git == null) return;
            Stop(_git);
            _git.Dispose();
            _git = null;
        }
    }
}
