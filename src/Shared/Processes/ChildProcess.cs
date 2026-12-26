using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Super.Shared;

/// <summary>A program did not start. The message never contains its arguments or environment.</summary>
internal sealed class ProgramStartException(string message) : Exception(message);

/// <summary>The end of what a program wrote to its error stream. It can contain anything, so redact it.</summary>
/// <param name="Text">Complete lines, unless one line filled the whole buffer.</param>
/// <param name="Cut">Whether there was more before it. The text can then start inside a secret.</param>
internal readonly record struct ProgramErrors(string Text, bool Cut)
{
    /// <summary>Replaces each secret, and removes the rest of one that the cut divided. Secrets without a gap between them become one mask.</summary>
    /// <param name="secrets">What must not stay in the text. They can include variables of a program that are no secrets.</param>
    /// <param name="mask">What appears in place of a secret.</param>
    /// <param name="shortest">Shorter values stay. A variable such as "1" would otherwise take each 1 out of the text.</param>
    internal string Without(IEnumerable<string> secrets, string mask, int shortest = 4)
    {
        var text = Text;
        var known = secrets.Where(secret => secret.Length >= shortest).Distinct().ToList();
        if (Cut) text = text[known.Select(secret => Rest(secret, text)).DefaultIfEmpty().Max()..];
        // Finds all of them before the text changes. Secrets can overlap, and a short one can be a part of the mask.
        var hidden = new bool[text.Length];
        foreach (var secret in known)
            for (int at = 0; (at = text.IndexOf(secret, at, StringComparison.Ordinal)) >= 0; at++)
                Array.Fill(hidden, true, at, secret.Length);
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (!hidden[i]) result.Append(text[i]);
            else if (i == 0 || !hidden[i - 1]) result.Append(mask);
        }
        return result.ToString();
    }

    // The length of the longest end of the secret with which the text starts.
    private static int Rest(string secret, string text)
    {
        for (int length = Math.Min(secret.Length - 1, text.Length); length > 0; length--)
            if (text.AsSpan().StartsWith(secret.AsSpan(secret.Length - length), StringComparison.Ordinal)) return length;
        return 0;
    }
}

/// <summary>
/// A program with redirected streams, together with every process that it starts. Nothing of it stays behind after
/// <see cref="CloseAsync"/> or <see cref="Kill"/>.
/// </summary>
/// <remarks>
/// On Windows a job object holds the processes and ends them even when the executor is killed. On Linux they share a
/// process group. Where neither works, the kill follows the parent of each process and misses one whose parent is gone.
/// </remarks>
internal sealed class ChildProcess
{
    // What cmd.exe gives a meaning of its own, also inside quotes.
    private static readonly char[] BatchCharacters = ['"', '%', '&', '|', '<', '>', '^', '!', '\r', '\n'];
    private const int ErrorLimit = 8 * 1024;

    private readonly Process _process;
    private readonly WindowsJob? _job;
    private readonly bool _group;
    private readonly byte[] _errors = new byte[ErrorLimit];
    private readonly Task _reading;
    private long _errorLength;

    private ChildProcess(Process process, bool group)
    {
        (_process, _group, Id) = (process, group, process.Id);
        // A child that the program starts before this line is not in the job. The kill by parent still finds it.
        if (OperatingSystem.IsWindows()) _job = WindowsJob.TryAssign(process);
        // A program blocks when nobody reads its errors.
        _reading = ReadErrorsAsync();
        Exited = WatchAsync();
    }

    internal int Id { get; }
    internal Stream Input => _process.StandardInput.BaseStream;
    internal Stream Output => _process.StandardOutput.BaseStream;

    /// <summary>Completes with the exit code after the program and everything it started has ended.</summary>
    internal Task<int> Exited { get; }

    /// <param name="program">Full path, as <see cref="ProgramPath"/> finds it.</param>
    /// <param name="arguments">One entry for each argument, without quotes.</param>
    /// <param name="environment">The whole environment, as <see cref="ChildEnvironment"/> creates it.</param>
    /// <param name="folder">Current directory of the program. That of the executor if null.</param>
    internal static ChildProcess Start(string program, IReadOnlyCollection<string> arguments,
        IReadOnlyDictionary<string, string> environment, string? folder = null)
    {
        if (!Path.IsPathFullyQualified(program)) throw new ProgramStartException("A program needs a full path.");
        if (folder != null && !Directory.Exists(folder)) throw new ProgramStartException("The working folder does not exist.");
        if (arguments.Any(argument => argument is null || argument.Contains('\0')))
            throw new ProgramStartException("An argument of the program is missing or invalid.");
        // Windows starts cmd.exe for a batch file on its own.
        if (ProgramPath.IsBatch(program)) CheckBatch(program, arguments);

        var launcher = PosixProcess.GroupLauncher;
        var start = new ProcessStartInfo(launcher ?? program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder ?? "",
        };
        if (launcher != null) start.ArgumentList.Add(program);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment.Clear();
        foreach (var (name, value) in environment) start.Environment[name] = value;
        try { return new(Process.Start(start)!, launcher != null); }
        // The message of the system can repeat the command.
        catch (Win32Exception error)
        {
            throw new ProgramStartException($"{Path.GetFileName(program)} did not start. The system reports error {error.NativeErrorCode}.");
        }
    }

    /// <summary>Refuses what cmd.exe would change or run. The quotes that .NET adds do not protect against it.</summary>
    internal static void CheckBatch(string program, IEnumerable<string> arguments)
    {
        // The program always has quotes. A variable in it could still name another file.
        if (program.IndexOfAny(['%', '!']) >= 0)
            throw new ProgramStartException("Windows runs the program with cmd.exe, which could read a part of its path as a variable. " +
                "Move it to a folder without % and ! in its name.");
        if (arguments.Any(argument => argument.IndexOfAny(BatchCharacters) >= 0))
            throw new ProgramStartException($"Windows runs {Path.GetFileName(program)} with cmd.exe, which could read a part of an argument " +
                "as a command. Remove \" % & | < > ^ ! and line breaks from the arguments, or start the .exe file directly.");
    }

    /// <summary>The last complete lines that the program wrote to its error stream.</summary>
    internal ProgramErrors Errors
    {
        get
        {
            lock (_errors)
            {
                int count = (int)Math.Min(_errorLength, _errors.Length);
                int first = (int)((_errorLength - count) % _errors.Length);
                var text = new byte[count];
                for (int i = 0; i < count; i++) text[i] = _errors[(first + i) % _errors.Length];
                bool cut = _errorLength > count;
                // A filter that knows patterns or whole values misses the rest of a line whose start is gone. Without
                // a line break, skip more than a usual token has.
                int start = !cut ? 0 : Array.IndexOf(text, (byte)'\n') is >= 0 and var end && !text.AsSpan(end).TrimStart("\r\n"u8).IsEmpty
                    ? end + 1 : ErrorLimit / 8;
                return new(Encoding.UTF8.GetString(text, start, count - start), cut);
            }
        }
    }

    /// <summary>
    /// Closes the input, which asks the program to end, and ends it by force after <paramref name="grace"/>.
    /// </summary>
    internal async Task CloseAsync(TimeSpan grace)
    {
        try { Input.Close(); }
        catch (IOException) { }
        if (!await EndsWithin(grace).ConfigureAwait(false))
        {
            if (!OperatingSystem.IsWindows()) PosixProcess.Stop(Id, _group);
            if (OperatingSystem.IsWindows() || !await EndsWithin(grace).ConfigureAwait(false)) Kill();
            await EndsWithin(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        // The last words of the program. An abandoned pipe must not keep the caller.
        await Task.WhenAny(_reading, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        _job?.Dispose();
        if (Exited.IsCompleted) _process.Dispose();
    }

    /// <summary>Ends the program and everything it started at once.</summary>
    internal void Kill()
    {
        _job?.Terminate();
        // First, while the program is still the parent of a child that moved to a group of its own.
        try { _process.Kill(entireProcessTree: true); }
        // It has already ended, or a part of it did meanwhile.
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
        if (_group && !Exited.IsCompleted) PosixProcess.KillGroup(Id);
    }

    private async Task<int> WatchAsync()
    {
        await _process.WaitForExitAsync().ConfigureAwait(false);
        int code = _process.ExitCode;
        // A program can end without the ones it started. Ask only once and right away, before the system can use
        // the number of the group again.
        _job?.Terminate();
        if (_group) PosixProcess.KillGroup(Id);
        return code;
    }

    private async Task<bool> EndsWithin(TimeSpan time) =>
        await Task.WhenAny(Exited, Task.Delay(time)).ConfigureAwait(false) == Exited;

    private async Task ReadErrorsAsync()
    {
        var buffer = new byte[4096];
        try
        {
            while (await _process.StandardError.BaseStream.ReadAsync(buffer).ConfigureAwait(false) is > 0 and var count)
                lock (_errors)
                    for (int i = 0; i < count; i++) _errors[_errorLength++ % _errors.Length] = buffer[i];
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }
}
