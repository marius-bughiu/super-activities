using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using static Super.Audit.Activities.Tests.CloudTestData;

namespace Super.Audit.Activities.Tests;

public sealed class AuditStoreTests
{
    private static readonly SealedSegment Segment = new(Guid.Parse("ef1ecb06-5b3a-419e-91b5-b074dadc3924"), 7, "{\"a\":1}\n{\"b\":2}\n"u8.ToArray());
    private const string Container = "https://sample.blob.core.windows.net/audit";
    private const string Blob = Container + "/ef1ecb06-5b3a-419e-91b5-b074dadc3924-0.jsonl";

    [Fact]
    public async Task ABlobIsCreatedOnceAndThenOnlyAppendedTo()
    {
        var service = new StubService((404, ""), (201, ""), (201, ""), (201, ""));
        var store = new AzureBlobStore(service.Client, Azure(), Container);
        await store.SaveAsync(Segment, default);
        await store.SaveAsync(Segment with { Checkpoint = 8 }, default);

        Assert.Equal([$"PUT {Blob}?comp=appendblock", $"PUT {Blob}", $"PUT {Blob}?comp=appendblock", $"PUT {Blob}?comp=appendblock"], service.Requests.Select(request => request.Line));
        Assert.All(service.Requests, request => Assert.Equal(("Bearer synthetic-token", "2022-11-02"), (request.Headers["Authorization"], request.Headers["x-ms-version"])));
        var create = service.Requests[1];
        // The condition keeps a second process from replacing the blob while no policy protects it.
        Assert.Equal(("AppendBlob", "*", "0"), (create.Headers["x-ms-blob-type"], create.Headers["If-None-Match"], create.Headers["Content-Length"]));
        Assert.Empty(create.Body);
        Assert.All(new[] { 0, 2, 3 }, index =>
        {
            Assert.Equal(Segment.Content, service.Requests[index].Body);
            Assert.False(service.Requests[index].Headers.ContainsKey("If-None-Match"));
        });
    }

    [Theory]
    [InlineData(409)]
    [InlineData(412)]
    public async Task AnotherProcessCanCreateTheBlobFirst(int status)
    {
        var service = new StubService((404, ""), (status, ""), (201, ""));
        await new AzureBlobStore(service.Client, Azure(), Container).SaveAsync(Segment, default);
        Assert.Equal(3, service.Requests.Count);
    }

    [Fact]
    public async Task ALongChainGetsAnotherBlobBeforeTheVerifierRefusesIt()
    {
        var service = new StubService((201, ""), (201, ""));
        var store = new AzureBlobStore(service.Client, Azure(), Container + "/robots");
        await store.SaveAsync(Segment with { Checkpoint = 499 }, default);
        await store.SaveAsync(Segment with { Checkpoint = 500 }, default);
        Assert.Equal(new[] { 0, 1 }.Select(blob => $"PUT {Container}/robots/ef1ecb06-5b3a-419e-91b5-b074dadc3924-{blob}.jsonl?comp=appendblock"), service.Requests.Select(request => request.Line));
        // Every segment can arrive twice.
        Assert.True(2L * AzureBlobStore.SegmentsPerBlob * 4 * 1024 * 1024 <= Super.Cli.Trail.ChainFiles.MaxFile);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.OK)]
    public async Task AnyOtherAnswerOfAStoreIsAFailureWithoutItsText(HttpStatusCode status)
    {
        var service = new StubService(((int)status, "account-details"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new AzureBlobStore(service.Client, Azure(), Container).SaveAsync(Segment, default));
        Assert.DoesNotContain("account-details", error.ToString());
        if (status == HttpStatusCode.OK) return;
        error = await Assert.ThrowsAsync<HttpRequestException>(() => Bucket(service).SaveAsync(Segment, default));
        Assert.DoesNotContain("account-details", error.ToString());
    }

    private static S3Store Bucket(StubService service, string? prefix = null) =>
        new(service.Client, Aws, "sample-audit", "eu-central-1", prefix, 365) { UtcNow = () => Now };

    [Fact]
    public async Task AnObjectIsLockedInComplianceModeWithAChecksum()
    {
        var service = new StubService((200, ""));
        await Bucket(service, "robots/production").SaveAsync(Segment, default);
        var (line, headers, body) = Assert.Single(service.Requests);
        Assert.Equal("PUT https://sample-audit.s3.eu-central-1.amazonaws.com/robots/production/ef1ecb06-5b3a-419e-91b5-b074dadc3924/00000007.jsonl", line);
        Assert.Equal(Segment.Content, body);
        Assert.Equal(("COMPLIANCE", "2027-03-19T10:15:30Z", "*"),
            (headers["x-amz-object-lock-mode"], headers["x-amz-object-lock-retain-until-date"], headers["If-None-Match"]));
        byte[] digest = SHA256.HashData(Segment.Content);
        Assert.Equal(("SHA256", Convert.ToBase64String(digest), Convert.ToHexString(digest).ToLowerInvariant()),
            (headers["x-amz-sdk-checksum-algorithm"], headers["x-amz-checksum-sha256"], headers["x-amz-content-sha256"]));
        Assert.False(headers.ContainsKey("Content-MD5"));
        // Every header that carries a decision is part of the signature.
        Assert.Contains("/eu-central-1/s3/aws4_request, SignedHeaders=content-length;content-type;host;if-none-match;x-amz-checksum-sha256;x-amz-content-sha256;" +
            "x-amz-date;x-amz-object-lock-mode;x-amz-object-lock-retain-until-date;x-amz-sdk-checksum-algorithm,", headers["Authorization"]);
    }

    [Fact]
    public async Task AnObjectThatExistsCountsAsStored()
    {
        await Bucket(new StubService((412, ""))).SaveAsync(Segment, default);
        // A conflict with a write at the same moment does not say who won.
        await Assert.ThrowsAsync<HttpRequestException>(() => Bucket(new StubService((409, ""))).SaveAsync(Segment, default));
    }

    [Fact]
    public void AnAddressThatNeedsEncodingOrCarriesACredentialIsRefused()
    {
        foreach (var address in new[] { "http://sample.blob.core.windows.net/audit", "https://sample.blob.core.windows.net", Container + "?sig=x", Container + "/a b", "https://user:x@sample.blob.core.windows.net/audit" })
            Assert.Throws<FormatException>(() => new AzureBlobStore(new StubService().Client, Azure(), address));
        foreach (var (bucket, region, prefix) in new[] { ("a.b.c", "eu-central-1", null), ("sample", "eu", null), ("sample", "eu-central-1", "a/../b"), ("Sample", "eu-central-1", null), ("sample", "eu-central-1", "a/") })
            Assert.Throws<FormatException>(() => new S3Store(new StubService().Client, Aws, bucket, region, prefix, 1));
    }

    [Fact]
    public async Task ALocalFolderKeepsWholeSegments()
    {
        var root = TrailJob.TemporaryFolder();
        try
        {
            await new FolderStore(Path.Combine(root.FullName, "sealed"), 30).SaveAsync(Segment, default);
            var file = Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
            Assert.Equal(Segment.Content, await File.ReadAllBytesAsync(file.FullName));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FolderStore(root.FullName, 30).SaveAsync(Segment, new CancellationToken(true)));
        }
        finally { root.Delete(recursive: true); }
    }
}
