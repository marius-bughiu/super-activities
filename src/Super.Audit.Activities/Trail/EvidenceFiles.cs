using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>
/// The files that workflows attached to the trail. Each one is first copied to a private folder on this machine, so that the
/// record names exactly the bytes that are sent, and a file whose delivery fails waits there for a later run.
/// </summary>
/// <param name="directory">The private folder.</param>
/// <param name="maxBytes">The limit for all waiting files.</param>
/// <param name="limit">The longest time that a step waits for all stores.</param>
/// <param name="stores">Where each file goes.</param>
internal sealed class EvidenceFiles(string directory, long maxBytes, TimeSpan limit, IReadOnlyList<IAuditStore> stores)
{
    // S3 and Azure both accept a file of this size in one request.
    internal const long MaxFile = 4L * 1024 * 1024 * 1024;
    private const int MaxFiles = 10000, MaxFailures = 3, Buffer = 128 * 1024;

    /// <summary>The largest file that a step can attach.</summary>
    internal long Largest { get; init; } = MaxFile;

    /// <summary>
    /// Copy the source and calculate its digest on the way. The copy stays open, so that no other run sends it. The caller closes it.
    /// </summary>
    /// <returns>Null if the folder cannot take the file. A problem of the source is an exception.</returns>
    internal async Task<EvidenceFile?> AddAsync(Stream source, Guid id, CancellationToken cancellation)
    {
        long expected = source.Length;
        if (expected > Largest) throw TooLarge();
        EvidenceFile? file = null;
        try
        {
            // Do not write gigabytes that cannot stay.
            if (!HasRoom(1, expected)) return null;
            string name = PrivateFiles.Evidence.Name(DateTime.UtcNow, id);
            long length = 0;
            byte[] sha256 = [];
            var content = await PrivateFiles.Evidence.CreateAsync(directory, name, async target =>
                (length, sha256) = await CopyAsync(source, target, maxBytes, cancellation).ConfigureAwait(false)).ConfigureAwait(false);
            if (content == null) return null;
            file = new(name, content, length, sha256);
            // The source can grow during the copy, and other steps add files too.
            if (HasRoom(0, 0)) return file;
        }
        catch (SourceException ex) { ExceptionDispatchInfo.Throw(ex.InnerException!); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && ex is not OperationCanceledException) { }
        if (file != null)
        {
            Discard(file);
            file.Content.Dispose();
        }
        return null;
    }

    private static ArgumentException TooLarge() => new("Attach Evidence File accepts files up to 4 GiB.");

    private sealed class SourceException(Exception cause) : Exception(null, cause);

    /// <summary>Remove a file without a record. The caller still has it open.</summary>
    internal void Discard(EvidenceFile file)
    {
        try { File.Delete(PathOf(file.Name)); }
        // A later run sends it, and verify writes a note that no record names it.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string name) => Path.Combine(directory, name);

    private bool HasRoom(int files, long bytes)
    {
        var waiting = Waiting();
        return waiting.Length + files <= MaxFiles && waiting.Sum(static file => file.Length) + bytes <= maxBytes;
    }

    private FileInfo[] Waiting()
    {
        var folder = PrivateFiles.Local(directory);
        return folder.Exists ? [.. PrivateFiles.Evidence.List(folder).Select(static item => item.File)] : [];
    }

    private async Task<(long Length, byte[] Sha256)> CopyAsync(Stream source, Stream target, long most, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Buffer];
        long length = 0;
        while (true)
        {
            int count;
            try { count = await source.ReadAsync(buffer, cancellation).ConfigureAwait(false); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && ex is not OperationCanceledException) { throw new SourceException(ex); }
            if (count == 0) return (length, hash.GetHashAndReset());
            length += count;
            if (length > Largest) throw new SourceException(TooLarge());
            if (length > most) throw new IOException("The local evidence folder is full.");
            hash.AppendData(buffer, 0, count);
            await target.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Send a new file to every store and then delete it here. False if a store does not have it in time.</summary>
    internal Task<bool> DeliverAsync(EvidenceFile file, CancellationToken cancellation) => DeliverAsync(file, limit / stores.Count, cancellation);

    private async Task<bool> DeliverAsync(EvidenceFile file, TimeSpan most, CancellationToken cancellation)
    {
        bool complete = true;
        foreach (var store in stores)
        {
            using var each = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            each.CancelAfter(most);
            try { await store.SaveFileAsync(file, each.Token).ConfigureAwait(false); }
            // One store that fails must not hold up the other. Its error can contain an address or account details.
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested) { complete = false; }
        }
        // The file is still open, so nobody can take it over before it is gone.
        try { if (complete) File.Delete(PathOf(file.Name)); }
        // A later run finds it in every store and tries again to delete it.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return complete;
    }

    /// <summary>Send what earlier runs on this machine left. False if some of it stays.</summary>
    internal async Task<bool> RecoverAsync(CancellationToken cancellation)
    {
        PrivateFiles.Evidence.Clean(directory, days: null, DateTime.UtcNow);
        int failures = 0;
        // A few files that a store always refuses must not hold up the others in every run, so the order is random.
        var left = Waiting().OrderBy(static _ => Random.Shared.Next()).Select(static file => file.Name).ToList();
        long start = Environment.TickCount64;
        while (true)
        {
            var busy = new List<string>();
            foreach (string name in left)
            {
                cancellation.ThrowIfCancellationRequested();
                bool? sent = await SendAsync(name, cancellation).ConfigureAwait(false);
                if (sent == null) busy.Add(name);
                // The store itself has a problem, and each further file would only wait for it.
                else if (sent == false && ++failures == MaxFailures) return false;
            }
            if (busy.Count == 0) return failures == 0;
            // Usually a step sends it, for no longer than this. On Windows it can also be a virus scanner, and then nobody sends it.
            if (Environment.TickCount64 - start > limit.TotalMilliseconds) return false;
            left = busy;
            await Task.Delay(500, cancellation).ConfigureAwait(false);
        }
    }

    // True if the file is gone, and null if another program has it open.
    private async Task<bool?> SendAsync(string name, CancellationToken cancellation)
    {
        FileStream content;
        try { content = PrivateFiles.Claim(PathOf(name)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        using (content)
        {
            // Elsewhere than on Windows its last owner can delete it after it was opened here.
            if (!File.Exists(PathOf(name))) return true;
            try
            {
                // The digest is of the bytes that are here now. If somebody changed them, verify compares it with the record.
                var (length, sha256) = await CopyAsync(content, Stream.Null, long.MaxValue, cancellation).ConfigureAwait(false);
                // No step waits here. A large file gets the time that it needs at one megabit in a second.
                return await DeliverAsync(new(name, content, length, sha256), limit + TimeSpan.FromSeconds(length / 125_000), cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested) { return false; }
        }
    }
}
