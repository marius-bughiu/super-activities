using System.Security.Cryptography;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>
/// The files that workflows attached to the trail. Each one is first copied to a private folder on this machine, so that the
/// record names exactly the bytes that are sent, and a file whose delivery fails waits there for a later run.
/// </summary>
internal sealed class EvidenceFiles(string directory, long maxBytes, TimeSpan limit, IReadOnlyList<IAuditStore> stores)
{
    // S3 and Azure both accept a file of this size in one request.
    internal const long MaxFile = 4L * 1024 * 1024 * 1024;
    private const int MaxFiles = 10000, MaxFailures = 3, Buffer = 128 * 1024;

    /// <summary>Copy the source and calculate its digest on the way. A full folder is an <see cref="IOException"/>.</summary>
    internal async Task<(string Name, long Length, byte[] Sha256)> AddAsync(Stream source, Guid id, CancellationToken cancellation)
    {
        // Do not write gigabytes that cannot stay.
        Reserve(1, source.Length);
        string name = PrivateFiles.Evidence.Name(DateTime.UtcNow, id);
        long length = 0;
        byte[] sha256 = [];
        await PrivateFiles.Evidence.WriteAsync(directory, name, async target =>
            (length, sha256) = await CopyAsync(source, target, Math.Min(MaxFile, maxBytes), cancellation).ConfigureAwait(false)).ConfigureAwait(false);
        try
        {
            // The source can grow during the copy, and other steps add files too.
            Reserve(0, 0);
            return (name, length, sha256);
        }
        catch
        {
            Discard(name);
            throw;
        }
    }

    /// <summary>Remove a file whose record was refused.</summary>
    internal void Discard(string name) => File.Delete(Path.Combine(directory, name));

    private void Reserve(int files, long bytes)
    {
        var waiting = Waiting();
        if (waiting.Length + files > MaxFiles || waiting.Sum(static file => file.Length) + bytes > maxBytes)
            throw new IOException("The local evidence folder is full.");
    }

    private FileInfo[] Waiting()
    {
        var folder = PrivateFiles.Local(directory);
        return folder.Exists ? [.. PrivateFiles.Evidence.List(folder).Select(static item => item.File)] : [];
    }

    private static async Task<(long Length, byte[] Sha256)> CopyAsync(Stream source, Stream target, long most, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Buffer];
        long length = 0;
        for (int count; (count = await source.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0; length += count)
        {
            if (length + count > most) throw new IOException("The file is too large.");
            hash.AppendData(buffer, 0, count);
            await target.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
        }
        return (length, hash.GetHashAndReset());
    }

    /// <summary>Send one waiting file to every store and then delete it here. False if a store does not have it.</summary>
    internal async Task<bool> DeliverAsync(string name, CancellationToken cancellation)
    {
        string path = Path.Combine(directory, name);
        FileStream content;
        // Nobody else can open the file meanwhile. If another process has it, that one sends it and reports a problem.
        try { content = new(path, FileMode.Open, FileAccess.Read, FileShare.None, Buffer, useAsync: true); }
        catch (IOException) { return true; }
        bool complete = true;
        using (content)
        {
            // The digest is of the bytes that are here now. If somebody changed them, verify compares it with the record.
            var (length, sha256) = await CopyAsync(content, Stream.Null, long.MaxValue, cancellation).ConfigureAwait(false);
            var file = new EvidenceFile(name, content, length, sha256);
            foreach (var store in stores)
            {
                using var each = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                each.CancelAfter(limit / stores.Count);
                try { await store.SaveFileAsync(file, each.Token).ConfigureAwait(false); }
                // One store that fails must not hold up the other. Its error can contain an address or account details.
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested) { complete = false; }
            }
            // Elsewhere than on Windows an open file can be deleted, and then nobody can take it over before that.
            if (complete && !OperatingSystem.IsWindows()) File.Delete(path);
        }
        try { if (complete) File.Delete(path); }
        // Another process has it already and finds the file in every store.
        catch (IOException) { }
        return complete;
    }

    /// <summary>Send what earlier runs on this machine left. False if some of it stays.</summary>
    internal async Task<bool> RecoverAsync(CancellationToken cancellation)
    {
        PrivateFiles.Evidence.Clean(directory, days: null, DateTime.UtcNow);
        int failures = 0;
        // A few files that a store always refuses must not hold up the others in every run, so the order is random.
        foreach (var file in Waiting().OrderBy(static _ => Random.Shared.Next()))
        {
            cancellation.ThrowIfCancellationRequested();
            if (await DeliverAsync(file.Name, cancellation).ConfigureAwait(false)) continue;
            // The store itself has a problem, and each further file would only wait for it.
            if (++failures == MaxFailures) break;
        }
        return failures == 0;
    }
}
