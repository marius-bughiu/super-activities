using System.Text;
using Super.Shared;

namespace Super.Extensions;

/// <summary>
/// Verified policies in the account's private folder. The files are signed documents and their names hold the time
/// of the last successful read. Each read verifies the signature again, because the account can change the files.
/// </summary>
internal sealed class PolicyCache
{
    // Enough for jobs that read the folder while others save.
    private const int MaxFiles = 4, Days = 3650;
    private readonly PolicyOptions _options;
    private readonly string? _directory;

    internal PolicyCache(PolicyOptions options)
    {
        _options = options;
        var root = options.CacheDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify) switch { "" => null, var local => Path.Combine(local, "SuperActivities", "Policy") };
        // Another source has its own version numbers.
        if (root != null) _directory = Path.Combine(root, SignedDocument.Hash(Encoding.UTF8.GetBytes(options.Store))[..32]);
    }

    /// <summary>
    /// The highest version that was ever read, with the time of its last read. Null without one. A time in the future
    /// comes from a wrong clock. It says nothing about the age, so it only counts if this version has no other.
    /// </summary>
    internal (SuperPolicy Policy, DateTime Read)? Newest(DateTime utcNow) =>
        Read(utcNow).FirstOrDefault() is { Policy: { } policy } best ? (policy, best.Stamp) : null;

    // The best copy first. Files that say nothing, such as those of a removed key, come last.
    private List<(FileInfo File, DateTime Stamp, SuperPolicy? Policy)> Read(DateTime utcNow)
    {
        var files = new List<(FileInfo File, DateTime Stamp, SuperPolicy? Policy)>();
        try
        {
            if (_directory == null || PrivateFiles.Local(_directory) is not { Exists: true } folder) return files;
            foreach (var (file, stamp) in PrivateFiles.Policy.List(folder))
            {
                try { files.Add((file, stamp, Verify(file))); }
                // Another job deleted it, or nobody can read it now.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return files.OrderByDescending(item => (item.Policy?.Stamp.Version ?? 0, item.Stamp <= utcNow, item.Stamp)).ToList();
    }

    private SuperPolicy? Verify(FileInfo file)
    {
        if (file.Length > SignedDocument.MaxLength) return null;
        try
        {
            var policy = SuperPolicy.Parse(SignedDocument.Verify(File.ReadAllText(file.FullName), _options.Pins).Payload);
            return _options.Id == null || policy.Stamp.Id == _options.Id ? policy : null;
        }
        catch (PolicyException) { return null; }
    }

    internal bool Save(string document)
    {
        if (_directory == null) return false;
        try
        {
            // Retention by time could remove the highest version, because a slower job can still save an older one.
            PrivateFiles.Policy.Publish(_directory, Encoding.UTF8.GetBytes(document.Trim()), 10000, Days, DateTime.UtcNow, delete: static _ => { });
            RemoveOld(DateTime.UtcNow);
            return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    // Jobs in several processes do this at the same time without a lock. Each one keeps the best copies that it sees, so
    // none can delete the highest version. A copy from a clock that was ahead must not look fresh when that date comes.
    private void RemoveOld(DateTime utcNow)
    {
        int kept = 0;
        bool known = false;
        foreach (var (file, stamp, _) in Read(utcNow))
        {
            bool future = stamp - utcNow > TimeSpan.FromMinutes(5);
            if (kept < MaxFiles && !(future && known))
            {
                kept++;
                known |= !future;
                continue;
            }
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
