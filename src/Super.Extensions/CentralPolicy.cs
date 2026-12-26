using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Super.Orchestrator;
using Super.Shared;

namespace Super.Extensions;

/// <summary>The operator's signed policy for one workflow, or the reason why there is none.</summary>
internal sealed class CentralPolicy
{
    internal const string RejectedKind = "policy.rejected", UnavailableKind = "policy.unavailable", GapKind = "policy.gap";
    private const string TooLarge = "too_large";
    internal static readonly CentralPolicy None = new(null, null);
    // The whole wait of a job for its policy.
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    // After a slow failure the next runs of this process do not wait for the same store again.
    internal static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(1);
    private static readonly ConcurrentDictionary<string, (string Reason, long Until)> Silent = new(StringComparer.Ordinal);

    private readonly HashSet<(string Key, bool Robot)> _overrides = new();
    private int _announced, _failed;

    private CentralPolicy(PolicyOptions? options, SuperPolicy? rules, string? kind = null, string? reason = null, bool blocks = false)
    {
        (Rules, Kind, Reason, Blocks) = (rules, kind, reason, blocks);
        Source = options?.Source.ToString().ToLowerInvariant();
        Required = rules?.Required() ?? new();
        Forbidden = rules?.List(PolicySetting.ForbiddenTypes) ?? new();
    }

    /// <summary>The rules that apply. They can come from the cache.</summary>
    internal SuperPolicy? Rules { get; }
    /// <summary>Kind of the event, or null if the policy is current.</summary>
    internal string? Kind { get; }
    /// <summary>A fixed word. It never holds an address or a text of the server.</summary>
    internal string? Reason { get; }
    internal string? Source { get; }
    /// <summary>The run has no valid policy and the operator demands one.</summary>
    internal bool Blocks { get; }
    /// <summary>The operator permits no run without the policy, whether the policy or the attach is the problem.</summary>
    internal bool Closed { get; private set; }
    /// <summary>The operator, and not the project, wants a job to fail if Super cannot attach.</summary>
    internal bool FailsJob => Closed || Rules?.Find(SuperExtensionsSettingKeys.FailJobOnAttachFailure) != null;
    /// <summary>The types that the policy names, and those that its switches turn on.</summary>
    internal HashSet<string> Required { get; }
    internal HashSet<string> Forbidden { get; }

    internal bool FirstAnnouncement() => !ReferenceEquals(this, None) && Interlocked.Exchange(ref _announced, 1) == 0;
    internal bool Announced => Volatile.Read(ref _announced) != 0;
    /// <summary>True once, if a run that could not attach has something to report about the policy.</summary>
    internal bool FirstFailure() => (Rules != null || Kind != null && !Announced) && Interlocked.Exchange(ref _failed, 1) == 0;

    /// <summary>One line for each key that the policy overrides, without a value.</summary>
    internal void ReportOverride(RunConfiguration run, string key, string? source)
    {
        lock (_overrides)
            if (!_overrides.Add((key, run.Runtime != null))) return;
        DiagnosticLog.Write(run.Runtime, "SUPER-D038", $"The policy {Rules!.Stamp.Id} version {Rules.Stamp.Version} overrides {key}" +
            (source == null ? "." : $" from {source}."), TraceEventType.Information, "The policy overrides a setting.");
    }

    /// <summary>
    /// Read the policy or its cached copy. Call it on the workflow thread. It waits for <see cref="Deadline"/> at most
    /// and never throws for a reason that the policy or its store causes.
    /// </summary>
    /// <param name="run">The run that needs the policy.</param>
    /// <param name="settings">Reads a setting of the operator.</param>
    /// <param name="profile">The operator's network settings.</param>
    /// <param name="retry">Ask the store even if it was silent a moment ago.</param>
    internal static CentralPolicy Load(RunConfiguration run, Func<string, string?> settings, Func<HttpProfile> profile, bool retry = false)
    {
        PolicyOptions? options;
        bool closed, invalid;
        try { options = PolicyOptions.Read(settings, out closed, out invalid); }
        // The machine file is unreadable or not protected. That already ends every delivery of the run.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return None; }
        if (options == null && !invalid) return None;
        var policy = options == null ? Failed(run, null, closed, UnavailableKind, "configuration", null) : Load(run, options, closed, profile, retry);
        policy.Closed = closed;
        return policy;
    }

    private static CentralPolicy Load(RunConfiguration run, PolicyOptions options, bool closed, Func<HttpProfile> profile, bool retry)
    {
        var cache = new PolicyCache(options);
        var now = DateTimeOffset.UtcNow;
        var cached = cache.Newest(now.UtcDateTime);
        // A time in the future says nothing about the age.
        bool Within(TimeSpan limit) => cached is { } copy && now - copy.Read is var age && age >= TimeSpan.Zero && age <= limit &&
            !copy.Policy.Expired(now);
        if (options.MaxAge > TimeSpan.Zero && Within(options.MaxAge)) return new(options, cached!.Value.Policy);
        // The last valid policy still applies for a while.
        var fallback = Within(options.Grace) ? cached!.Value.Policy : null;
        string document;
        try { document = Fetch(run, options, profile, retry); }
        // The store answered, so this is no outage.
        catch (Exception ex) when (Describe(ex) == TooLarge) { return Failed(run, options, closed, RejectedKind, TooLarge, closed ? null : fallback); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return Failed(run, options, closed && fallback == null, UnavailableKind, Describe(ex), fallback);
        }
        try
        {
            var policy = SuperPolicy.Parse(SignedDocument.Verify(document, options.Pins).Payload);
            if ((options.Id ?? cached?.Policy.Stamp.Id ?? policy.Stamp.Id) != policy.Stamp.Id) throw new PolicyException("wrong_id", "");
            if (cached?.Policy.Stamp is { } known && (policy.Stamp.Version < known.Version ||
                policy.Stamp.Version == known.Version && policy.Stamp.Sha256 != known.Sha256)) throw new PolicyException("old_version", "");
            // Another job can have saved a later version since this one asked. That one applies here too.
            var later = cache.Newest(DateTime.UtcNow)?.Policy;
            bool overtaken = later?.Stamp.Id == policy.Stamp.Id && later.Stamp.Version > policy.Stamp.Version;
            if (overtaken) policy = later!;
            else if (later?.Stamp is { } saved && saved.Id == policy.Stamp.Id && saved.Version == policy.Stamp.Version && saved.Sha256 != policy.Stamp.Sha256)
            {
                // The rules that the other job has just read are not older than the ones from before.
                if (options.Grace > TimeSpan.Zero) fallback = later;
                throw new PolicyException("old_version", "");
            }
            if (policy.Expired(now)) throw new PolicyException("expired", "");
            if (!overtaken && !cache.Save(document))
                DiagnosticLog.Write(run.Runtime, "SUPER-D014", "Could not cache the policy. Later runs need its store, and Super " +
                    "cannot notice an older version. Check Super.Policy.CacheDirectory.", TraceEventType.Warning);
            return new(options, policy);
        }
        catch (PolicyException ex)
        {
            // Somebody replaced the policy, or its author made a mistake. A strict operator wants to know before a job runs.
            return Failed(run, options, closed, RejectedKind, ex.Reason, closed ? null : fallback);
        }
    }

    private static CentralPolicy Failed(RunConfiguration run, PolicyOptions? options, bool blocks, string kind, string reason, SuperPolicy? rules)
    {
        string message = (kind == RejectedKind ? "Super rejected the policy" : "Super could not read the policy") +
            $" ({reason}). " + (rules != null ? $"The cached policy {rules.Stamp.Id} version {rules.Stamp.Version} applies."
            : blocks ? "Super.Policy.FailMode does not permit a run without a policy." : "This run continues without a policy.");
        DiagnosticLog.Write(run.Runtime, "SUPER-D036", message, TraceEventType.Warning);
        return new(options, rules, kind, reason, blocks);
    }

    private static string Describe(Exception ex) => ex switch
    {
        OrchestratorException { StatusCode: { } status } => "http_" + (int)status,
        OrchestratorException { TooLarge: true } => TooLarge,
        TimeoutException or OperationCanceledException => "timeout",
        PolicyException problem => problem.Reason,
        _ => "unreachable"
    };

    private static string Fetch(RunConfiguration run, PolicyOptions options, Func<HttpProfile> profile, bool retry)
    {
        long start = Environment.TickCount64;
        if (!retry && Silent.TryGetValue(options.Store, out var silent) && start < silent.Until) throw new PolicyException(silent.Reason, "");
        try
        {
            var document = Fetch(run, options, profile);
            Silent.TryRemove(options.Store, out _);
            return document;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && Environment.TickCount64 - start >= Slow.TotalMilliseconds)
        {
            Silent[options.Store] = (Describe(ex), Environment.TickCount64 + (long)Pause.TotalMilliseconds);
            throw;
        }
    }

    private static string Fetch(RunConfiguration run, PolicyOptions options, Func<HttpProfile> profile)
    {
        using var limit = new CancellationTokenSource(Deadline);
        Task<string> read;
        if (options.Source == PolicySource.File) read = Task.Run(() => ReadFile(options.Path));
        else
        {
            // A host without a Robot, or one that reads settings before the Robot is known.
            if (run.Runtime == null) throw new PolicyException("no_robot", "");
            read = ReadOrchestrator(SuperExtensions.ConnectAsync(run.Runtime, profile(), options.Scope, limit.Token), options, limit.Token);
        }
        // A file on a share or an older Robot does not watch the token.
        return read.WaitAsync(Deadline).GetAwaiter().GetResult();
    }

    private static async Task<string> ReadOrchestrator(Task<OrchestratorClient> connection, PolicyOptions options, CancellationToken token)
    {
        using var client = await connection.ConfigureAwait(false);
        return options.Source == PolicySource.Asset
            ? (await client.GetTextAssetAsync(options.Folder!, options.Location, token).ConfigureAwait(false)).Value
            : Encoding.UTF8.GetString(await client.ReadBucketFileAsync(options.Folder!, options.Location, options.Path,
                SignedDocument.MaxLength, token).ConfigureAwait(false));
    }

    private static string ReadFile(string path)
    {
        if (new FileInfo(path).Length > SignedDocument.MaxLength) throw new PolicyException(TooLarge, "");
        return File.ReadAllText(path);
    }
}
