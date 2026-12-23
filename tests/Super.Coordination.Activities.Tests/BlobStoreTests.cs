using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Super.Coordination.Activities.Tests;

[Collection("Coordination diagnostics")]
public sealed class BlobStoreTests
{
    private const string Container = "https://account.blob.example.test/locks?sv=2022-11-02&sp=w&sig=not-a-real-secret";
    private static readonly LeaseRequest Lock = new(ResourceKey.Create("lock", "ledger"), 1, TimeSpan.FromSeconds(15));
    private static readonly LeaseRequest Semaphore = new(ResourceKey.Create("semaphore", "ledger"), 2, TimeSpan.FromSeconds(15));
    private readonly FakeBlobs _service = new();

    private BlobStore Open() => new(Container, _service);

    [Fact]
    public async Task CreatesTheBlobOnceThenHoldsRenewsAndReleasesALease()
    {
        await using var store = Open();
        await store.ConnectAsync(default);
        var lease = await store.TryAcquireAsync(Lock, default);
        Assert.Equal((Lock.Duration, Lock.Duration / 3), (lease!.Validity, lease.Interval));
        var blob = $"https://account.blob.example.test/locks/{Lock.Key.Replace(':', '/')}/0?";
        const string token = "sv=2022-11-02&sp=w&sig=not-a-real-secret";
        Assert.Equal([$"PUT {blob}comp=lease&{token}", $"PUT {blob}{token}", $"PUT {blob}comp=lease&{token}"], _service.Requests);

        await using var other = Open();
        Assert.Null(await other.TryAcquireAsync(Lock, default));
        Assert.True(await lease.RenewAsync(default));
        Assert.True(await lease.ReleaseAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
        Assert.False(await lease.RenewAsync(default));
        _service.Requests.Clear();
        Assert.NotNull(await other.TryAcquireAsync(Lock, default));
        Assert.Single(_service.Requests);
    }

    [Fact]
    public async Task LeaseLastsForTheWholeSecondsThatAzureCounts()
    {
        await using var store = Open();
        var lease = await store.TryAcquireAsync(Lock with { Duration = TimeSpan.FromSeconds(15.9) }, default);
        Assert.InRange(Assert.Single(_service.Blobs.Values).End, DateTime.MinValue, DateTime.UtcNow.AddSeconds(15));
        Assert.Equal((TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5)), (lease!.Validity, lease.Interval));
    }

    [Fact]
    public async Task ExpiredLeaseCanBeTakenOverAndIsThenLost()
    {
        await using var store = Open();
        var lease = await store.TryAcquireAsync(Lock, default);
        _service.Expire();
        // Nobody entered in the meantime, so the lease continues.
        Assert.True(await lease!.RenewAsync(default));
        _service.Expire();
        await using var other = Open();
        Assert.NotNull(await other.TryAcquireAsync(Lock, default));
        Assert.False(await lease.RenewAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
    }

    [Fact]
    public async Task SemaphoreHasOneBlobPerHolder()
    {
        await using var store = Open();
        var first = await store.TryAcquireAsync(Semaphore, default);
        Assert.NotNull(await store.TryAcquireAsync(Semaphore, default));
        Assert.Null(await store.TryAcquireAsync(Semaphore, default));
        Assert.Equal(["0", "1"], _service.Blobs.Keys.Select(name => name[^1..]).Order());
        await first!.ReleaseAsync(default);
        Assert.NotNull(await store.TryAcquireAsync(Semaphore, default));
    }

    [Fact]
    public async Task LongSearchForAFreePermitDoesNotUseUpTheLease()
    {
        var clock = new ManualClock();
        var searched = 0;
        _service.Receiving = (_, _) =>
        {
            // The job finds the only free permit with its last request, after as many seconds as the lease lasts.
            clock.Sleep(0.15);
            return Task.FromResult(++searched < 100 ? FakeBlobs.Answer(409, "LeaseAlreadyPresent") : null);
        };
        var session = new LeaseSession(Open, Semaphore with { Permits = 100 }, clock);
        Assert.True(await session.AcquireAsync(TimeSpan.Zero, default));
        Assert.False(session.IsLost);
        await clock.Advance(60);
        Assert.True(session.IsHeld);
        Assert.Equal((true, null), await session.EndAsync());
    }

    [Fact]
    public async Task JobsThatCreateTheBlobTogetherStillExcludeEachOther()
    {
        // The other job creates and leases the blob between the first two requests.
        await using var other = Open();
        await using var store = Open();
        var pending = true;
        _service.Receiving = async (request, _) =>
        {
            if (pending && !request.RequestUri!.Query.Contains("comp=lease"))
            {
                pending = false;
                Assert.NotNull(await other.TryAcquireAsync(Lock, default));
            }
            return null;
        };
        Assert.Null(await store.TryAcquireAsync(Lock, default));
    }

    [Theory]
    [InlineData(403, "AuthenticationFailed", "Azure Storage rejected the request (403 AuthenticationFailed).")]
    [InlineData(404, "ContainerNotFound", "Azure Storage rejected the request (404 ContainerNotFound).")]
    [InlineData(409, "ContainerBeingDeleted", "Azure Storage rejected the request (409 ContainerBeingDeleted).")]
    [InlineData(302, "text about account.blob.example.test", "Azure Storage rejected the request (302).")]
    public async Task ServiceErrorKeepsOnlyItsCode(int status, string code, string expected)
    {
        await using var store = Open();
        _service.Receiving = (_, _) => Task.FromResult<HttpResponseMessage?>(FakeBlobs.Answer(status, code));
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal(expected, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task NetworkErrorsAreOutages()
    {
        await using var store = Open();
        _service.Receiving = (_, _) => throw new HttpRequestException("account.blob.example.test", new SocketException((int)SocketError.HostNotFound));
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("Cannot connect to Azure Storage (HostNotFound).", error.Message);
        _service.Receiving = (_, _) => throw new HttpRequestException("account.blob.example.test");
        error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("Cannot connect to Azure Storage (HttpRequestException).", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantWithoutAnAnswerIsReleased(bool canceled)
    {
        await using var store = Open();
        await (await store.TryAcquireAsync(Lock, default))!.ReleaseAsync(default);
        _service.Requests.Clear();
        _service.Silent = true;
        using var cancel = new CancellationTokenSource();
        if (canceled)
        {
            _service.Receiving = (_, _) =>
            {
                cancel.Cancel();
                return Task.FromResult<HttpResponseMessage?>(null);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TryAcquireAsync(Lock, cancel.Token));
        }
        else
        {
            var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
            Assert.Equal("Azure Storage did not answer in time.", error.Message);
        }
        await ManualClock.Eventually(() => _service.Requests.Count == 2 && _service.Blobs.Values.All(blob => blob.Holder is null));
    }

    [Fact]
    public async Task ClosingLetsALateReleaseFinish()
    {
        var store = Open();
        await (await store.TryAcquireAsync(Lock, default))!.ReleaseAsync(default);
        _service.Silent = true;
        _service.Receiving = async (_, cancellation) =>
        {
            await Task.Delay(100, cancellation);
            return null;
        };
        await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        await store.DisposeAsync();
        Assert.Null(Assert.Single(_service.Blobs.Values).Holder);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AccountName=account;AccountKey=secret")]
    [InlineData("https://account.blob.example.test/?sig=secret")]
    [InlineData("https://account.blob.example.test/locks")]
    [InlineData("http://account.blob.example.test/locks?sig=secret")]
    [InlineData("ftp://127.0.0.1/locks?sig=secret")]
    public void NeedsAnHttpsContainerUrlWithAToken(string connection)
    {
        var error = Assert.Throws<CoordinationStoreException>(() => new BlobStore(connection));
        Assert.Equal("Azure Blob needs the HTTPS URL of a container with a SAS token.", error.Message);
    }

    [Fact]
    public async Task ScopesInALoopReuseTheConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connections = 0;
        var serving = ServeAsync();
        for (var item = 0; item < 5; item++)
        {
            await using var store = new BlobStore($"http://{listener.LocalEndpoint}/locks?sig=not-a-real-secret");
            await (await store.TryAcquireAsync(Lock, default))!.ReleaseAsync(default);
        }
        Assert.Equal(1, connections);
        listener.Stop();
        await serving;

        async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    connections++;
                    _ = Task.Run(async () =>
                    {
                        using var reader = new StreamReader(client.GetStream());
                        while (await reader.ReadLineAsync() is { } line)
                            if (line.Length == 0)
                                await client.GetStream().WriteAsync("HTTP/1.1 201 Created\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
                    });
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        }
    }

    [Fact]
    public async Task RealClientCreatesNoTraceBecauseTheUrlHoldsTheToken()
    {
        var traces = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = trace => traces += trace.OperationName == "System.Net.Http.HttpRequestOut" ? 1 : 0
        };
        ActivitySource.AddActivityListener(listener);
        const string closed = "http://127.0.0.1:1/locks?sig=not-a-real-secret";
        using var parent = new Activity("workflow").Start();
        using (var plain = new HttpClient()) await Assert.ThrowsAsync<HttpRequestException>(() => plain.GetAsync(closed));
        Assert.Equal(1, traces);
        await using var store = new BlobStore(closed);
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("Cannot connect to Azure Storage (ConnectionRefused).", error.Message);
        Assert.Equal(1, traces);
    }
}
