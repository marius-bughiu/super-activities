using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.Audit.Activities;

/// <summary>One signed segment: complete lines that end with a signature line.</summary>
internal sealed record SealedSegment(Guid Chain, int Checkpoint, byte[] Content);

/// <summary>
/// A place that keeps signed segments. Return only after it has accepted the whole segment. A second call with
/// the same segment must not fail, because the first answer can get lost.
/// </summary>
internal interface IAuditStore
{
    /// <summary>Tells this place from every other one.</summary>
    string Address { get; }

    Task SaveAsync(SealedSegment segment, CancellationToken cancellation);
}

/// <summary>
/// One append blob for each chain. A container with a locked time-based retention policy that allows protected
/// append writes accepts new blocks and refuses every change of an old one. It never reads.
/// </summary>
internal sealed class AzureBlobStore : IAuditStore
{
    private const string Version = "2022-11-02";
    // super audit verify reads files up to 4 GiB. A segment stays below 4 MiB, so this many need at most half of that.
    // The rest is for segments that arrive twice because an answer got lost. A blob could hold 50,000 blocks.
    internal const int SegmentsPerBlob = 500;
    private readonly HttpClient _client;
    private readonly AzureCredential _credential;
    private readonly string _container;

    internal AzureBlobStore(HttpClient client, AzureCredential credential, string container)
    {
        // Letters, digits and hyphens need no encoding. A query would be a shared access signature.
        if (!Regex.IsMatch(container, @"\Ahttps://[a-z0-9.-]+/[a-z0-9-]{3,63}(/[A-Za-z0-9_-]+)*\z"))
            throw new FormatException("Supply the HTTPS address of a container.");
        (_client, _credential, _container) = (client, credential, container);
    }

    public string Address => _container;

    public async Task SaveAsync(SealedSegment segment, CancellationToken cancellation)
    {
        string blob = $"{_container}/{segment.Chain:D}-{segment.Checkpoint / SegmentsPerBlob}.jsonl";
        var status = await SendAsync(blob + "?comp=appendblock", segment.Content, cancellation).ConfigureAwait(false);
        if (status == HttpStatusCode.NotFound)
        {
            // Another process can create it in the meantime. A policy then refuses to replace it.
            status = await SendAsync(blob, null, cancellation).ConfigureAwait(false);
            if (status is HttpStatusCode.Created or HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed)
                status = await SendAsync(blob + "?comp=appendblock", segment.Content, cancellation).ConfigureAwait(false);
        }
        if (status != HttpStatusCode.Created) throw new HttpRequestException("The container refused the segment.", null, status);
    }

    private async Task<HttpStatusCode> SendAsync(string address, byte[]? block, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = new ByteArrayContent(block ?? []) };
        request.Headers.Add("x-ms-version", Version);
        if (block == null)
        {
            request.Headers.Add("x-ms-blob-type", "AppendBlob");
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            request.Content.Headers.ContentType = new("application/x-ndjson");
        }
        request.Headers.Authorization = new("Bearer",
            await _credential.TokenAsync("https://storage.azure.com", cancellation).ConfigureAwait(false));
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        return response.StatusCode;
    }
}

/// <summary>
/// One object for each checkpoint, locked in compliance mode. Nobody can delete or shorten that version before
/// its date, not even the root user of the account.
/// </summary>
internal sealed class S3Store : IAuditStore
{
    private readonly HttpClient _client;
    private readonly AwsCredential _credential;
    private readonly string _address, _region;
    private readonly int _days;

    internal S3Store(HttpClient client, AwsCredential credential, string bucket, string region, string? prefix, int days)
    {
        // A dot in the name breaks the certificate of the bucket's own host name.
        if (!Regex.IsMatch(bucket, @"\A[a-z0-9][a-z0-9-]{1,61}[a-z0-9]\z") || !Regex.IsMatch(region, @"\A[a-z]{2}(-[a-z0-9]+)+\z") ||
            prefix != null && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*\z"))
            throw new FormatException("Check the bucket, the region and the prefix.");
        (_client, _credential, _region, _days) = (client, credential, region, days);
        _address = AwsSignature.Endpoint(bucket + ".s3", region) + "/" + (prefix == null ? "" : prefix + "/");
    }

    internal Func<DateTime> UtcNow { get; init; } = static () => DateTime.UtcNow;

    public string Address => _address;

    public async Task SaveAsync(SealedSegment segment, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{_address}{segment.Chain:D}/{segment.Checkpoint:D8}.jsonl")
        {
            Content = new ByteArrayContent(segment.Content)
        };
        request.Content.Headers.ContentType = new("application/x-ndjson");
        // Never add a version on top of an object that is already there.
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Headers.Add("x-amz-object-lock-mode", "COMPLIANCE");
        request.Headers.Add("x-amz-object-lock-retain-until-date",
            UtcNow().AddDays(_days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        // S3 requires a checksum for an object with a retention date. MD5, the other choice, is not approved.
        request.Headers.Add("x-amz-sdk-checksum-algorithm", "SHA256");
        request.Headers.Add("x-amz-checksum-sha256", Convert.ToBase64String(SHA256.HashData(segment.Content)));
        await _credential.SignAsync(request, _region, "s3", cancellation).ConfigureAwait(false);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        // 412 means that the object exists. Its name belongs to this checkpoint alone.
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.PreconditionFailed)
            throw new HttpRequestException("The bucket refused the segment.", null, response.StatusCode);
    }
}

/// <summary>A local folder, for tests and for machines whose own collector picks up the files. It is not immutable.</summary>
internal sealed class FolderStore(string directory, int days) : IAuditStore
{
    public string Address => directory;

    public Task SaveAsync(SealedSegment segment, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Publish adds the last line break itself.
        PrivateFiles.Audit.Publish(directory, segment.Content.AsMemory(0, segment.Content.Length - 1), 10000, days, DateTime.UtcNow);
        return Task.CompletedTask;
    }
}
