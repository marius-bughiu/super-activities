using System.Text;
using Super.Shared;

namespace Super.Extensions;

/// <summary>
/// Verified policies in the account's private folder. The files are signed documents and their names hold the time
/// of the last successful read. Each read verifies the signature again, because the account can change the files.
/// </summary>
internal sealed class PolicyCache
{
    // Enough for jobs that finish a read at the same time. The newest file always holds the highest version.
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
    internal (SuperPolicy Policy, DateTime Read)? Newest(DateTime utcNow)
    {
        (SuperPolicy Policy, DateTime Read)? best = null;
        (long, bool, DateTime) Rank(SuperPolicy policy, DateTime read) => (policy.Stamp.Version, read <= utcNow, read);
        try
        {
            if (_directory == null || PrivateFiles.Local(_directory) is not { Exists: true } folder) return null;
            foreach (var (file, stamp) in PrivateFiles.Policy.List(folder))
            {
                try
                {
                    if (file.Length > SignedDocument.MaxLength) continue;
                    var policy = SuperPolicy.Parse(SignedDocument.Verify(File.ReadAllText(file.FullName), _options.Pins).Payload);
                    if (_options.Id != null && policy.Stamp.Id != _options.Id) continue;
                    if (best is not { } known || Rank(policy, stamp).CompareTo(Rank(known.Policy, known.Read)) > 0) best = (policy, stamp);
                }
                // A file of a removed key, a damaged one or one that another job deleted.
                catch (Exception ex) when (ex is PolicyException or IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return best;
    }

    internal bool Save(string document)
    {
        if (_directory == null) return false;
        try
        {
            var now = DateTime.UtcNow;
            PrivateFiles.Policy.Publish(_directory, Encoding.UTF8.GetBytes(document.Trim()), MaxFiles, Days, now);
            RemoveFuture(now);
            return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    // Retention keeps the newest files, so copies from a clock that was ahead would hold their places until that date.
    // The caller has just saved the same or a higher version. Spare what another job saved in the meantime.
    private void RemoveFuture(DateTime now)
    {
        foreach (var (file, stamp) in PrivateFiles.Policy.List(PrivateFiles.Local(_directory!)).ToArray())
        {
            try { if (stamp - now > TimeSpan.FromMinutes(5)) file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
