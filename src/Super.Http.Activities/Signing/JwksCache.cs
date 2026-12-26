using System.Net;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

/// <summary>
/// Key sets of this process, by address and network settings. An unknown key ID causes one more download, at most once
/// a minute for each address, so that made-up tokens cannot turn the robot into a load generator.
/// </summary>
internal sealed class JwksCache
{
    internal const int BodyLimit = 256 * 1024;
    internal const int MaxEntries = 32;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);
    internal static JwksCache Shared { get; } = new();

    private readonly Dictionary<(string, HttpProfile), Entry> _entries = [];

    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;

    private sealed class Entry
    {
        internal SemaphoreSlim Gate { get; } = new(1);
        // Replaced as a whole, because a job reads it without the gate.
        internal volatile Download? Last;
        internal volatile SignatureSettingsException? Failure;
        internal DateTimeOffset Tried;
    }

    private sealed record Download(JwtKeySet Keys, DateTimeOffset At)
    {
        internal bool IsFresh(DateTimeOffset now) => now >= At && now - At < Lifetime;
    }

    internal void Clear()
    {
        lock (_entries) _entries.Clear();
    }

    /// <summary>Whether a key from the address made the signature. The issuer can have a new key since the last download.</summary>
    internal async Task<bool> VerifyAsync(JwtToken token, Uri address, HttpProfile profile, CancellationToken cancellation)
    {
        var keys = await GetAsync(address, profile, null, cancellation).ConfigureAwait(false);
        if (keys.Verify(token)) return true;
        // A key with the ID of the token needs no second look.
        if (keys.Knows(token.KeyId)) return false;
        var newer = await GetAsync(address, profile, keys, cancellation).ConfigureAwait(false);
        return newer != keys && newer.Verify(token);
    }

    /// <summary>Get the key set. Pass the set that lacks a key as <paramref name="outdated"/> to ask for a newer one.</summary>
    internal async Task<JwtKeySet> GetAsync(Uri address, HttpProfile profile, JwtKeySet? outdated, CancellationToken cancellation)
    {
        Entry? entry;
        lock (_entries)
        {
            var key = (address.AbsoluteUri, profile);
            if (!_entries.TryGetValue(key, out entry))
            {
                // The number of issuers of a robot is small. A workflow that builds addresses from data starts again here.
                if (_entries.Count >= MaxEntries) _entries.Clear();
                _entries.Add(key, entry = new Entry());
            }
        }
        var before = entry.Failure;
        // A job with a known key does not wait for the download that another job needs.
        if (entry.Last is { } ready && ready.Keys != outdated && ready.IsFresh(UtcNow())) return ready.Keys;
        await entry.Gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var now = UtcNow();
            var last = entry.Last is { } download && download.IsFresh(now) ? download.Keys : null;
            if (last != null && last != outdated) return last;
            // The download failed while this job waited for it. Another try would add its time to the wait.
            // A job that comes later starts a new one, so that a retry in the workflow can succeed.
            if (entry.Failure is { } failure && failure != before) throw new SignatureSettingsException(failure.Message);
            if (last != null && now >= entry.Tried && now - entry.Tried < RefreshInterval) return last;
            try { entry.Last = new(await DownloadAsync(address, profile, cancellation).ConfigureAwait(false), now); }
            catch (SignatureSettingsException ex)
            {
                (entry.Failure, entry.Tried) = (ex, now);
                throw;
            }
            entry.Tried = now;
            return entry.Last.Keys;
        }
        finally { entry.Gate.Release(); }
    }

    private static async Task<JwtKeySet> DownloadAsync(Uri address, HttpProfile profile, CancellationToken cancellation)
    {
        try
        {
            using var client = profile.CreateIdentityClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.Add(new("application/json"));
            // The timeout of the client ends with the headers here, so this one covers the body too.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(client.Timeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            // The client follows no redirect.
            if (response.StatusCode != HttpStatusCode.OK) throw Failure($"The server answered with HTTP status {(int)response.StatusCode}.");
            var bytes = new byte[BodyLimit + 1];
            int length = 0;
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            for (int count; length < bytes.Length &&
                 (count = await stream.ReadAsync(bytes.AsMemory(length), limit.Token).ConfigureAwait(false)) > 0;) length += count;
            if (length > BodyLimit) throw Failure($"The answer is larger than {BodyLimit / 1024} KB.");
            return JwtKeySet.Parse(bytes.AsMemory(0, length)) ?? throw Failure("The answer has no usable public signature key.");
        }
        catch (SignatureSettingsException) { throw; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw new OperationCanceledException(cancellation); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw Failure("Check the address, the network settings and the trusted certificates.");
        }
    }

    private static SignatureSettingsException Failure(string reason) => new("Cannot download the key set. " + reason);
}
