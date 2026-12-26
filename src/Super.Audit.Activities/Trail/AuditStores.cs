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

    /// <summary>
    /// Store one attached file under its own name and never replace another one. The name has a random part, so a
    /// file that is already there is an earlier attempt.
    /// </summary>
    Task SaveFileAsync(EvidenceFile file, CancellationToken cancellation);
}

/// <summary>A complete file in the local folder of the trail. The caller keeps the stream open.</summary>
internal sealed record EvidenceFile(string Name, Stream Content, long Length, byte[] Sha256);

/// <summary>The body of a request, read from the disk while it is sent. It can be sent again and leaves the stream open.</summary>
internal sealed class EvidenceContent : HttpContent
{
    private readonly EvidenceFile _file;

    internal EvidenceContent(EvidenceFile file)
    {
        _file = file;
        // The storage must not give it a type that a browser runs. The record has the type that the workflow gave.
        Headers.ContentType = new("application/octet-stream");
        Headers.ContentLength = file.Length;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        _file.Content.Position = 0;
        return _file.Content.CopyToAsync(stream, cancellationToken);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _file.Length;
        return true;
    }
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

    /// <summary>The client for attached files. The time limit of the other one can be too short for a large file.</summary>
    internal HttpClient? Files { get; init; }

    // One block blob for each file. The container policy protects it from its first moment.
    public async Task SaveFileAsync(EvidenceFile file, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{_container}/{file.Name}") { Content = new EvidenceContent(file) };
        request.Headers.Add("x-ms-version", Version);
        request.Headers.Add("x-ms-blob-type", "BlockBlob");
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Headers.Authorization = new("Bearer",
            await _credential.TokenAsync("https://storage.azure.com", cancellation).ConfigureAwait(false));
        using var response = await (Files ?? _client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        // A conflict has other causes too, such as a container that is being deleted.
        bool exists = response.StatusCode == HttpStatusCode.PreconditionFailed || response.StatusCode == HttpStatusCode.Conflict &&
            response.Headers.TryGetValues("x-ms-error-code", out var codes) && codes.Any(code => code is "BlobAlreadyExists" or "BlobImmutableDueToPolicy");
        if (response.StatusCode != HttpStatusCode.Created && !exists)
            throw new HttpRequestException("The container refused the file.", null, response.StatusCode);
    }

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

    /// <summary>The client for attached files. The time limit of the other one can be too short for a large file.</summary>
    internal HttpClient? Files { get; init; }

    public async Task SaveAsync(SealedSegment segment, CancellationToken cancellation)
    {
        var content = new ByteArrayContent(segment.Content);
        content.Headers.ContentType = new("application/x-ndjson");
        await PutAsync(_client, $"{segment.Chain:D}/{segment.Checkpoint:D8}.jsonl", content, SHA256.HashData(segment.Content), cancellation).ConfigureAwait(false);
    }

    public Task SaveFileAsync(EvidenceFile file, CancellationToken cancellation) =>
        PutAsync(Files ?? _client, file.Name, new EvidenceContent(file), file.Sha256, cancellation);

    private async Task PutAsync(HttpClient client, string name, HttpContent content, byte[] sha256, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, _address + name) { Content = content };
        // The signature covers this header, so it has to be there before the content is sent.
        content.Headers.ContentLength ??= 0;
        // Never add a version on top of an object that is already there.
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Headers.Add("x-amz-object-lock-mode", "COMPLIANCE");
        request.Headers.Add("x-amz-object-lock-retain-until-date",
            UtcNow().AddDays(_days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        // S3 requires a checksum for an object with a retention date. MD5, the other choice, is not approved.
        request.Headers.Add("x-amz-sdk-checksum-algorithm", "SHA256");
        request.Headers.Add("x-amz-checksum-sha256", Convert.ToBase64String(sha256));
        await _credential.SignAsync(request, Convert.ToHexString(sha256).ToLowerInvariant(), _region, "s3", cancellation).ConfigureAwait(false);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        // 412 means that the object exists. Its name belongs to this content alone.
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.PreconditionFailed)
            throw new HttpRequestException("The bucket refused the object.", null, response.StatusCode);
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

    public async Task SaveFileAsync(EvidenceFile file, CancellationToken cancellation)
    {
        file.Content.Position = 0;
        using (await PrivateFiles.Evidence.CreateAsync(directory, file.Name, target => file.Content.CopyToAsync(target, cancellation)).ConfigureAwait(false)) { }
        try { PrivateFiles.Evidence.Clean(directory, days, DateTime.UtcNow); }
        // The file is stored. The next one tries again.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
