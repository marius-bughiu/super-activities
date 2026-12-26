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

    private static readonly byte[] Attachment = "approved"u8.ToArray();
    private const string Name = "super-evidence-20260319T1015400000000Z-9c1f7a345d0e4b7b8a552f6f3a1e0c42.bin";
    private static EvidenceFile File() => new(Name, new MemoryStream(Attachment) { Position = 3 }, Attachment.Length, SHA256.HashData(Attachment));

    [Fact]
    public async Task AFileBecomesABlobThatIsNeverReplaced()
    {
        // The client of the segments has a short limit for each request.
        var (segments, files) = (new StubService(), new StubService((201, "")));
        await new AzureBlobStore(segments.Client, Azure(), Container + "/robots") { Files = files.Client }.SaveFileAsync(File(), default);
        var (line, headers, body) = Assert.Single(files.Requests);
        Assert.Equal($"PUT {Container}/robots/{Name}", line);
        Assert.Equal(Attachment, body);
        Assert.Equal(("BlockBlob", "*", "8", "application/octet-stream", "Bearer synthetic-token"),
            (headers["x-ms-blob-type"], headers["If-None-Match"], headers["Content-Length"], headers["Content-Type"], headers["Authorization"]));
        Assert.Empty(segments.Requests);
    }

    [Theory]
    [InlineData(409, "BlobAlreadyExists", true)]
    [InlineData(409, "BlobImmutableDueToPolicy", true)]
    [InlineData(409, "ContainerBeingDeleted", false)]
    [InlineData(409, null, false)]
    [InlineData(412, null, true)]
    [InlineData(403, null, false)]
    [InlineData(200, null, false)]
    public async Task OnlyABlobThatExistsIsAsGoodAsANewOne(int status, string? code, bool stored)
    {
        using var client = new HttpClient(new Coded(status, code));
        var error = await Record.ExceptionAsync(() => new AzureBlobStore(client, Azure(), Container).SaveFileAsync(File(), default));
        if (stored) Assert.Null(error);
        else Assert.DoesNotContain("account", Assert.IsType<HttpRequestException>(error).ToString());
    }

    private sealed class Coded(int status, string? code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("account-details") };
            if (code != null) response.Headers.Add("x-ms-error-code", code);
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task AFileBecomesALockedObjectWhoseDigestIsSigned()
    {
        var (segments, files) = (new StubService(), new StubService((200, ""), (412, ""), (500, "account-details")));
        var bucket = new S3Store(segments.Client, Aws, "sample-audit", "eu-central-1", "robots", 365) { UtcNow = () => Now, Files = files.Client };
        await bucket.SaveFileAsync(File(), default);
        var (line, headers, body) = Assert.Single(files.Requests);
        Assert.Equal("PUT https://sample-audit.s3.eu-central-1.amazonaws.com/robots/" + Name, line);
        Assert.Equal(Attachment, body);
        Assert.Equal(("COMPLIANCE", "2027-03-19T10:15:30Z", "*", "8"),
            (headers["x-amz-object-lock-mode"], headers["x-amz-object-lock-retain-until-date"], headers["If-None-Match"], headers["Content-Length"]));
        byte[] digest = SHA256.HashData(Attachment);
        Assert.Equal((Convert.ToBase64String(digest), Convert.ToHexString(digest).ToLowerInvariant()), (headers["x-amz-checksum-sha256"], headers["x-amz-content-sha256"]));
        Assert.Contains("SignedHeaders=content-length;content-type;host;if-none-match;x-amz-checksum-sha256;", headers["Authorization"]);
        // The same request with its body in memory has the same signature.
        using var whole = new HttpRequestMessage(HttpMethod.Put, line["PUT ".Length..]) { Content = new ByteArrayContent(Attachment) };
        foreach (var (name, value) in headers)
            if (name is not ("Authorization" or "x-amz-date" or "x-amz-content-sha256") && !whole.Headers.TryAddWithoutValidation(name, value)) whole.Content.Headers.TryAddWithoutValidation(name, value);
        Super.Shared.AwsSignature.Sign(whole, Attachment, Example, "eu-central-1", "s3", Now);
        Assert.Equal(whole.Headers.NonValidated["Authorization"].ToString(), headers["Authorization"]);
        // The object is there already, and then the service fails.
        await bucket.SaveFileAsync(File(), default);
        Assert.DoesNotContain("account-details", (await Assert.ThrowsAsync<HttpRequestException>(() => bucket.SaveFileAsync(File(), default))).ToString());
        Assert.Empty(segments.Requests);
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
            Assert.Equal(Segment.Content, await System.IO.File.ReadAllBytesAsync(file.FullName));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FolderStore(root.FullName, 30).SaveAsync(Segment, new CancellationToken(true)));
        }
        finally { root.Delete(recursive: true); }
    }
}
