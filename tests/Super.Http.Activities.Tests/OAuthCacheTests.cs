using System.Globalization;
using Super.Shared;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class OAuthCacheTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-10T12:00:00Z", CultureInfo.InvariantCulture);
    private static readonly string Key = new('A', 64);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static OAuthResult Result(int minutes = 10) => new("synthetic", Now.AddMinutes(minutes), "read", "rotated");
    private static TaskCompletionSource<OAuthResult> Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task<OAuthResult> Unexpected(CancellationToken _) => throw new InvalidOperationException("Unexpected refresh");

    [Fact]
    public async Task ReusesUntilTheExactSkewBoundaryThenRefreshes()
    {
        var clock = Now;
        var cache = new OAuthCache(() => clock);
        int calls = 0;
        Task<OAuthResult> Read() => cache.GetAsync(Key, false, TimeSpan.FromMinutes(1),
            _ => Task.FromResult(Result(10 * ++calls)), default);
        var first = await Read();
        clock = Now.AddMinutes(9).AddTicks(-1);
        Assert.Same(first, await Read());
        clock = clock.AddTicks(1);
        var second = await Read();
        Assert.NotSame(first, second);
        Assert.Same(second, await Read());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ConcurrentCallersShareOneAcquisitionAndOtherKeysRemainIndependent()
    {
        var cache = new OAuthCache(() => Now);
        var pending = Pending();
        int requests = 0;
        var group = Enumerable.Range(0, 40).Select(i => cache.GetAsync(Key, false, TimeSpan.Zero, _ =>
        {
            Interlocked.Increment(ref requests);
            return pending.Task;
        }, default)).ToArray();
        var other = Result();
        Assert.Same(other, await cache.GetAsync(new string('B', 64), false, TimeSpan.Zero,
            _ => Task.FromResult(other), default).WaitAsync(Limit));
        var first = Result();
        pending.SetResult(first);
        Assert.All(await Task.WhenAll(group).WaitAsync(Limit), item => Assert.Same(first, item));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task FailureIsSharedOnlyByCurrentWaiters()
    {
        var cache = new OAuthCache(() => Now);
        var pending = Pending();
        var first = cache.GetAsync(Key, false, TimeSpan.Zero, _ => pending.Task, default);
        var follower = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default);
        pending.SetException(new InvalidOperationException("invalid_client"));
        foreach (var task in new[] { first, follower })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => task.WaitAsync(Limit));
            Assert.Equal("invalid_client", error.Message);
        }
        var next = Result();
        Assert.Same(next, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Fact]
    public async Task CancellingAWaiterLeavesTheLeaderAndOtherWaitersRunning()
    {
        var cache = new OAuthCache(() => Now);
        using var cancel = new CancellationTokenSource();
        var pending = Pending();
        var leader = cache.GetAsync(Key, false, TimeSpan.Zero, _ => pending.Task, default);
        var cancelled = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, cancel.Token);
        var survivor = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Limit));
        var fresh = Result();
        pending.SetResult(fresh);
        Assert.Same(fresh, await leader.WaitAsync(Limit));
        Assert.Same(fresh, await survivor.WaitAsync(Limit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, cancel.Token));
    }

    [Fact]
    public async Task CancellingTheFirstCallerKeepsItsAcquisitionForTheOthers()
    {
        var cache = new OAuthCache(() => Now);
        using var cancel = new CancellationTokenSource();
        var pending = Pending();
        CancellationToken shared = default;
        var leader = cache.GetAsync(Key, false, TimeSpan.Zero, token =>
        {
            shared = token;
            return pending.Task;
        }, cancel.Token);
        // A provider can already have consumed the refresh token. Never send it again.
        var follower = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader.WaitAsync(Limit));
        Assert.False(shared.IsCancellationRequested);
        var fresh = Result();
        pending.SetResult(fresh);
        Assert.Same(fresh, await follower.WaitAsync(Limit));
        Assert.Same(fresh, await cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default));
    }

    [Fact]
    public async Task TheLastCallerToCancelStopsTheAcquisition()
    {
        var cache = new OAuthCache(() => Now);
        using var early = new CancellationTokenSource();
        using var late = new CancellationTokenSource();
        CancellationToken shared = default;
        var leader = cache.GetAsync(Key, false, TimeSpan.Zero, token =>
        {
            shared = token;
            return Pending().Task.WaitAsync(token);
        }, early.Token);
        var follower = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, late.Token);
        early.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader.WaitAsync(Limit));
        Assert.False(shared.IsCancellationRequested);
        late.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follower.WaitAsync(Limit));
        Assert.True(shared.IsCancellationRequested);
        var next = Result();
        Assert.Same(next, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(next), default).WaitAsync(Limit));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewCallerWaitsForAnAbandonedAcquisitionBeforeStartingItsOwn(bool answered)
    {
        var cache = new OAuthCache(() => Now);
        using var cancel = new CancellationTokenSource();
        var pending = Pending();
        var abandoned = cache.GetAsync(Key, false, TimeSpan.Zero, _ => pending.Task, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(Limit));

        int requests = 0;
        var own = Result();
        var caller = cache.GetAsync(Key, false, TimeSpan.Zero, _ =>
        {
            requests++;
            return Task.FromResult(own);
        }, default);
        Assert.Equal(0, requests);
        // The answer can still arrive after cancellation. It may carry the only valid refresh token.
        var received = Result();
        if (answered) pending.SetResult(received);
        else pending.SetException(new OperationCanceledException());
        var expected = answered ? received : own;
        Assert.Same(expected, await caller.WaitAsync(Limit));
        Assert.Equal(answered ? 0 : 1, requests);
        Assert.Same(expected, await cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default));
    }

    [Fact]
    public async Task ATokenWithoutALifetimeReachesCurrentCallersButIsNeverCached()
    {
        var cache = new OAuthCache(() => Now);
        var pending = Pending();
        var leader = cache.GetAsync(Key, false, TimeSpan.Zero, _ => pending.Task, default);
        var follower = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default);
        var unlimited = new OAuthResult("synthetic", null, "read", null);
        pending.SetResult(unlimited);
        Assert.Same(unlimited, await leader.WaitAsync(Limit));
        Assert.Same(unlimited, await follower.WaitAsync(Limit));
        var next = Result();
        Assert.Same(next, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Fact]
    public async Task TheKeyForARotatedCredentialSharesTheResultUntilTheCacheIsCleared()
    {
        var cache = new OAuthCache(() => Now);
        string rotated = new('B', 64);
        var issued = Result();
        await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(issued), default, result =>
        {
            Assert.Same(issued, result);
            return rotated;
        });
        Assert.Same(issued, await cache.GetAsync(rotated, false, TimeSpan.Zero, Unexpected, default));
        Assert.Same(issued, await cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default));
        cache.Clear(false);
        var next = Result();
        Assert.Same(next, await cache.GetAsync(rotated, false, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Fact]
    public async Task ClearDetachesEarlierFlightsWithoutRemovingTheirReplacements()
    {
        var cache = new OAuthCache(() => Now);
        var before = Pending();
        var first = cache.GetAsync(Key, false, TimeSpan.Zero, _ => before.Task, default);
        cache.Clear(false);
        var after = Pending();
        var second = cache.GetAsync(Key, false, TimeSpan.Zero, _ => after.Task, default);
        var old = Result();
        before.SetResult(old);
        Assert.Same(old, await first.WaitAsync(Limit));
        var follower = cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default);
        var fresh = Result();
        after.SetResult(fresh);
        Assert.Same(fresh, await second.WaitAsync(Limit));
        Assert.Same(fresh, await follower.WaitAsync(Limit));
        Assert.Same(fresh, await cache.GetAsync(Key, false, TimeSpan.Zero, Unexpected, default));
        cache.Clear(false);
        Assert.Same(old, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(old), default));
    }

    [Fact]
    public async Task LimitsActiveAcquisitionsAndEvictsTheEarliestExpiry()
    {
        var cache = new OAuthCache(() => Now);
        static string Id(int n) => n.ToString("X64", CultureInfo.InvariantCulture);
        var gate = Pending();
        var pending = Enumerable.Range(1, 128).Select(i =>
            cache.GetAsync(Id(i), false, TimeSpan.Zero, _ => gate.Task, default)).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetAsync(Id(129), false, TimeSpan.Zero, _ => Task.FromResult(Result()), default));
        gate.SetResult(Result());
        await Task.WhenAll(pending).WaitAsync(Limit);

        cache.Clear(false);
        for (int i = 1; i <= 129; i++)
            await cache.GetAsync(Id(i), false, TimeSpan.Zero, _ => Task.FromResult(Result(i)), default);
        Assert.Equal(Now.AddMinutes(2), (await cache.GetAsync(Id(2), false, TimeSpan.Zero, Unexpected, default)).ExpiresAt);
        var next = Result();
        Assert.Same(next, await cache.GetAsync(Id(1), false, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Theory]
    [InlineData(200, 2)]
    [InlineData(199, 1)]
    public async Task AFullCacheKeepsBothKeysOfARotationThatExpiresFirst(int next, int evicted)
    {
        var cache = new OAuthCache(() => Now);
        static string Id(int n) => n.ToString("X64", CultureInfo.InvariantCulture);
        for (int i = 1; i <= 128; i++)
            await cache.GetAsync(Id(i), false, TimeSpan.Zero, _ => Task.FromResult(Result(60 + i)), default);
        var rotated = Result(5);
        await cache.GetAsync(Id(199), false, TimeSpan.Zero, _ => Task.FromResult(rotated), default, _ => Id(next));
        foreach (int key in new[] { 199, next })
            Assert.Same(rotated, await cache.GetAsync(Id(key), false, TimeSpan.Zero, Unexpected, default));
        for (int i = 1; i <= 3; i++)
        {
            var read = () => cache.GetAsync(Id(i), false, TimeSpan.Zero, Unexpected, default);
            if (i <= evicted) await Assert.ThrowsAsync<InvalidOperationException>(read);
            else await read();
        }
    }

    [Fact]
    public async Task RejectsInvalidInputAndOversizedOrExpiredResultsWithoutEchoingValues()
    {
        var cache = new OAuthCache(() => Now);
        const string privateText = "synthetic-private-value";
        var invalid = await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.GetAsync(privateText, false, TimeSpan.Zero, Unexpected, default));
        Assert.DoesNotContain(privateText, invalid.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.GetAsync(Key, false, TimeSpan.FromTicks(-1), Unexpected, default));
        foreach (var result in new[]
        {
            Result(0), new OAuthResult("", Now.AddMinutes(1), "", null),
            new OAuthResult(privateText + new string('x', 16384), Now.AddMinutes(1), "", null)
        })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(result), default));
            Assert.DoesNotContain(privateText, error.ToString());
        }
        var expected = Result();
        Assert.Same(expected, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(expected), default));
    }
}
