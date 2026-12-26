using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Super.Cli;

internal enum EntryKind { File, Link, Submodule, Other }

internal sealed record GitCommit(string Id, string[] Parents, string Author, string Committer, string Message);

/// <summary>
/// One changed path of a commit against one of its parents. Parent is empty for a first commit. OldPath is set for a renamed
/// and for a copied file.
/// </summary>
internal sealed record GitChange(string Commit, string Parent, string? OldPath, bool Copied, string Path, EntryKind OldKind, EntryKind Kind, string Before, string After);

/// <summary>Starts Git for a folder without a prompt, a pager or settings of another repository.</summary>
internal static class GitRepository
{
    private const int MaxText = 256 * 1024 * 1024;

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
    internal static Task<string> TreeAsync(string folder, string revision, CancellationToken token) => ResolveAsync(folder, revision, "tree", token);

    /// <summary>The ID of a commit, also behind a tag.</summary>
    internal static Task<string> CommitAsync(string folder, string revision, CancellationToken token) => ResolveAsync(folder, revision, "commit", token);

    private static async Task<string> ResolveAsync(string folder, string revision, string kind, CancellationToken token)
    {
        // The parser refuses this too. An option of git must never come from a branch name.
        if (revision.Length == 0 || revision[0] == '-' || revision.Any(char.IsControl)) throw new InvalidDataException("Expected a branch, a tag or a commit.");
        string id = (await RunAsync(Read(folder, "rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{" + kind + "}"),
            "Git does not know one of the versions here. Check the name, the folder and how much history was fetched.", token)).Trim();
        return id.Length is 40 or 64 && id.All(char.IsAsciiHexDigitLower) ? id : throw new InvalidDataException("Git returned no single version.");
    }

    /// <summary>The folder inside the repository, empty or with a slash at the end.</summary>
    internal static async Task<string> PrefixAsync(string folder, CancellationToken token) =>
        (await RunAsync(Read(folder, "rev-parse", "--show-prefix"), "The folder is in no Git repository.", token)).TrimEnd('\r', '\n');

    /// <summary>The ordinary files of a tree. Links and submodules are left out.</summary>
    /// <returns>Exact is false for a name with bytes that are no UTF-8. Several such names can have the same path here.</returns>
    internal static async Task<List<(string Path, bool Exact, string Id)>> FilesAsync(string folder, string tree, CancellationToken token) =>
        [.. (await EntriesAsync(folder, tree, token)).Where(entry => entry.Kind == EntryKind.File).Select(entry => (entry.Path, entry.Exact, entry.Id))];

    /// <summary>Every entry of a tree with its path from the root.</summary>
    /// <returns>Exact as for <see cref="FilesAsync"/>.</returns>
    internal static async Task<List<(string Path, bool Exact, EntryKind Kind, string Id)>> EntriesAsync(string folder, string tree, CancellationToken token)
    {
        var start = Read(folder, "ls-tree", "-r", "-z", "--full-tree", tree);
        // One character for each byte.
        start.StandardOutputEncoding = Encoding.Latin1;
        string list = await RunAsync(start, "Git cannot list the files of one version.", token);
        var files = new List<(string, bool, EntryKind, string)>();
        foreach (string entry in list.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t');
            if (tab < 0 || entry[..tab].Split(' ') is not [var mode, _, var id]) continue;
            byte[] name = Encoding.Latin1.GetBytes(entry[(tab + 1)..]);
            string path = Encoding.UTF8.GetString(name);
            files.Add((path, name.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(path)), Kind(mode), id));
        }
        return files;
    }

    private static EntryKind Kind(string mode) => mode switch
    {
        "100644" or "100755" => EntryKind.File,
        "120000" => EntryKind.Link,
        "160000" => EntryKind.Submodule,
        _ => EntryKind.Other
    };

    /// <summary>False if the history ends early. Every question about a range of commits needs all of them.</summary>
    internal static async Task<bool> IsCompleteAsync(string folder, CancellationToken token) =>
        (await RunAsync(Read(folder, "rev-parse", "--is-shallow-repository"), "The folder is in no Git repository.", token)).Trim() == "false";

    /// <summary>The newest common commits of a commit and a merge of the others. There can be several, or none.</summary>
    internal static async Task<string[]> MergeBasesAsync(string folder, string first, IEnumerable<string> others, CancellationToken token) =>
        (await RunAsync(Read(folder, ["merge-base", "--all", first, .. others]), "Git cannot compare the commits. Fetch the complete history.", token, noResult: 1))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The commits that the head has and none of the others. Every commit comes before its parents.</summary>
    internal static async Task<List<GitCommit>> CommitsAsync(string folder, string head, string? without, int limit, CancellationToken token)
    {
        // A person can have log.showSignature on, which would start another program. No name can contain a line break.
        string text = await RunAsync(Read(folder, ["log", "-z", "--topo-order", "--no-show-signature", "--no-notes", "--no-color", "--encoding=UTF-8", $"--max-count={limit + 1}",
            "--format=format:%H%n%P%n%an <%ae>%n%cn <%ce>%n%B", head, .. without == null ? Array.Empty<string>() : ["^" + without], "--"]),
            "Git cannot list the commits. Fetch the complete history.", token);
        var commits = new List<GitCommit>();
        foreach (string commit in text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (commit.Split('\n', 5) is not [var id, var parents, var author, var committer, var message]) throw new InvalidDataException("Git returned an unexpected answer.");
            commits.Add(new(id, parents.Split(' ', StringSplitOptions.RemoveEmptyEntries), author, committer, message));
        }
        return commits.Count <= limit ? commits : throw new InvalidDataException($"More than {limit:N0} commits. Choose a newer first version.");
    }

    /// <summary>
    /// What each commit changed, compared with every parent on its own. Git finds a renamed file by its content, for up to
    /// 1000 new files in one commit.
    /// </summary>
    internal static async Task<List<GitChange>> ChangesAsync(string folder, IEnumerable<GitCommit> commits, CancellationToken token)
    {
        // One line for each parent, because Git does not say which parent of a merge a part belongs to. --always starts a part
        // also without a difference.
        var pairs = commits.SelectMany(commit => commit.Parents.DefaultIfEmpty("").Select(parent => (Commit: commit.Id, Parent: parent))).ToList();
        string text = await RunAsync(Read(folder, "diff-tree", "--stdin", "--always", "-r", "-M", "-l1000", "--root", "-z", "--raw", "--no-abbrev", "--ignore-submodules=none"),
            "Git cannot compare the commits. Fetch the complete history with all files.", token, string.Concat(pairs.Select(pair => $"{pair.Commit} {pair.Parent}".TrimEnd() + "\n")));
        var changes = new List<GitChange>();
        string[] parts = text.Split('\0');
        int pair = -1;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!parts[i].StartsWith(':'))
            {
                if (parts[i].Length != 0 && (++pair == pairs.Count || parts[i] != pairs[pair].Commit)) throw new InvalidDataException("Git returned an unexpected answer.");
                continue;
            }
            if (parts[i].Split(' ') is not [[':', .. var oldMode], var mode, var before, var after, [var status, ..]] || pair < 0) throw new InvalidDataException("Git returned an unexpected answer.");
            bool two = status is 'R' or 'C';
            if (i + (two ? 2 : 1) >= parts.Length) throw new InvalidDataException("Git returned an unexpected answer.");
            string path = parts[++i];
            changes.Add(new(pairs[pair].Commit, pairs[pair].Parent, two ? path : null, status == 'C', two ? parts[++i] : path, Kind(oldMode), Kind(mode), before, after));
        }
        return pair == pairs.Count - 1 ? changes : throw new InvalidDataException("Git returned an unexpected answer.");
    }

    /// <summary>The paths that differ between the two commits of each pair. A renamed file has both of its names here.</summary>
    internal static async Task<List<HashSet<string>>> DifferencesAsync(string folder, List<(string First, string Second)> pairs, CancellationToken token)
    {
        // Git takes the second commit of a line for the parent of the first one. --always starts a part also without a difference.
        string text = await RunAsync(Read(folder, "diff-tree", "--stdin", "--always", "-r", "--no-renames", "-z", "--raw", "--no-abbrev", "--ignore-submodules=none"),
            "Git cannot compare the commits. Fetch the complete history with all files.", token, string.Concat(pairs.Select(pair => $"{pair.First} {pair.Second}\n")));
        var found = new List<HashSet<string>>();
        string[] parts = text.Split('\0');
        for (int i = 0; i < parts.Length; i++)
            if (parts[i].StartsWith(':') && found.Count != 0 && i + 1 < parts.Length) found[^1].Add(parts[++i]);
            else if (parts[i].Length != 0) found.Add(new(StringComparer.Ordinal));
        return found.Count == pairs.Count ? found : throw new InvalidDataException("Git returned an unexpected answer.");
    }

    /// <summary>Copies the newest commit of the default branch into a new folder, without a working tree and without hooks.</summary>
    internal static async Task CloneAsync(string address, string folder, CancellationToken token)
    {
        string parent = Path.GetDirectoryName(folder)!;
        var start = Command(parent, "-c", "core.hooksPath=" + Path.Combine(parent, "no-hooks"), "clone", "--quiet", "--bare", "--depth", "1",
            "--single-branch", "--no-tags", "--template=", "--", address, folder);
        // Any other protocol, such as ext::, can start a program.
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https:ssh:file";
        start.Environment["GCM_INTERACTIVE"] = "never";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        try { await RunAsync(start, "Git cannot clone the repository. Check the address and sign in to the host first.", limit.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new InvalidDataException("The clone took more than 10 minutes."); }
    }

    // noResult: Another exit code that is no failure.
    internal static async Task<string> RunAsync(ProcessStartInfo start, string failure, CancellationToken token, string input = "", int noResult = 0, int limit = MaxText)
    {
        using var git = Process.Start(start) ?? throw new Win32Exception();
        try
        {
            var output = TextAsync(git, limit, token);
            var errors = git.StandardError.ReadToEndAsync(token);
            try
            {
                await git.StandardInput.WriteAsync(input.AsMemory(), token);
                git.StandardInput.Close();
            }
            catch (IOException) { } // Git stopped early. Its exit code says so.
            string text = await output;
            await Task.WhenAll(errors, git.WaitForExitAsync(token));
            // The message of Git can contain the name of a branch from somebody else.
            return git.ExitCode == 0 || git.ExitCode == noResult ? text : throw new InvalidDataException(failure);
        }
        catch
        {
            Stop(git);
            throw;
        }
    }

    private static async Task<string> TextAsync(Process git, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[64 * 1024];
        try
        {
            while (await git.StandardOutput.ReadAsync(buffer.AsMemory(), token) is > 0 and var count)
            {
                if (text.Length + count > limit) throw new InvalidDataException("The answer of Git is too long. Choose a smaller range or repository.");
                text.Append(buffer, 0, count);
            }
            return text.ToString();
        }
        catch
        {
            // Without a reader Git waits, reads no more input, and the caller would wait for its write.
            Stop(git);
            throw;
        }
    }

    /// <summary>Ends a program and its children. Windows deletes no folder that a program still uses, and Kill does not wait for the end.</summary>
    internal static void Stop(Process program)
    {
        try
        {
            program.Kill(entireProcessTree: true);
            program.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>A clone can leave out the content of files. Then most of them are missing, so this ends the whole command.</summary>
    internal sealed class IncompleteCloneException() : Exception("Git has no content for a file. Fetch the complete commit.");

    /// <summary>Reads objects through one git cat-file. This applies no filter and no text conversion.</summary>
    internal sealed class Objects(string folder) : IDisposable
    {
        private Process? _git;

        /// <summary>The content of a file, or null if it is longer than the limit.</summary>
        internal async Task<byte[]?> ReadAsync(string id, int limit, CancellationToken token)
        {
            byte[]? content = null;
            await OpenAsync(id, async (output, size) =>
            {
                if (size > limit) return false;
                content = new byte[size];
                await output.ReadExactlyAsync(content, token);
                return true;
            }, token);
            return content;
        }

        /// <summary>Passes the content on in pieces, so that its size does not matter.</summary>
        internal Task CopyAsync(string id, Action<ReadOnlyMemory<byte>> next, CancellationToken token) => OpenAsync(id, async (output, size) =>
        {
            var buffer = new byte[64 * 1024];
            while (size > 0)
            {
                int count = (int)Math.Min(size, buffer.Length);
                await output.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                next(buffer.AsMemory(0, count));
                size -= count;
            }
            return true;
        }, token);

        // read: Takes the whole content, or returns false to leave it.
        private async Task OpenAsync(string id, Func<Stream, long, Task<bool>> read, CancellationToken token)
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
                // The next answer would start behind the content that was left.
                if (!await read(output, size)) Dispose();
                else await output.ReadExactlyAsync(one, token);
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
