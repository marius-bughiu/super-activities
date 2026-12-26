using System.Net;
using System.Net.Http.Headers;
using Super.Extensions;
using Super.Shared;

namespace Super.Siem.Activities;

/// <summary>
/// Sends records to the Logs Ingestion API of Azure Monitor as well as a limited time and memory allow. A request is
/// repeated when nobody knows whether Azure has it, so a record can also arrive twice. Every copy has the same EventId.
/// </summary>
internal sealed class SentinelSink(SentinelSettings settings, SecurityHttp http, TimeSpan? batchLimit = null) : IConfirmingSink, IDisposable
{
    internal const string Name = "SecuritySentinel";
    // Azure limits a call to 1 MB before and after compression.
    internal const int MaxRequestBytes = 1_000_000;
    private readonly TimeSpan _limit = batchLimit ?? TimeSpan.FromMinutes(10);

    internal static SinkOptions Options(TimeSpan flushTimeout) => new()
    {
        DiagnosticName = Name,
        BatchSize = 1024,
        BatchDelay = TimeSpan.FromSeconds(1),
        // Repeating a whole batch would also repeat the events that Azure has accepted.
        MaxRetries = 0,
        DrainTimeout = flushTimeout
    };

    public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        if ((await (await SendAsync(batch, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false)).Count > 0)
            throw new InvalidOperationException("The batch was not fully delivered.");
    }

    public async ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        // After a flush gave up, the pipeline still hands over the remaining batches to count them.
        cancellationToken.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limit);
        var missing = Enumerable.Range(0, batch.Count).ToHashSet();
        var rows = batch.Select(static (item, position) => (Position: position, Json: SentinelRow.Encode(item)));
        // One byte more than the rows and their commas goes to the brackets.
        foreach (var part in SecurityHttp.Split(rows, static row => row.Json.Length + 1, MaxRequestBytes - 1))
        {
            var reply = await http.PostAsync(settings.Address, Join(part), compress: true, AuthorizeAsync, limit.Token).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.NoContent)
            {
                missing.ExceptWith(part.Select(static row => row.Position));
                continue;
            }
            if (reply.Status is not { } status) break;
            http.Report(Explain(status));
            // The next request would get the same answer.
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound) break;
        }
        return Task.FromResult<IReadOnlySet<int>>(missing);
    }

    public void Hurry(long until) => http.Hurry(until);

    private async Task AuthorizeAsync(HttpRequestHeaders headers, CancellationToken limit)
    {
        try { headers.Authorization = new("Bearer", await settings.Credential.TokenAsync(settings.Resource, limit).ConfigureAwait(false)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !limit.IsCancellationRequested)
        {
            bool transient = AzureCredential.IsTransient(ex);
            string reason = ex switch
            {
                OAuthFailure => ex.Message,
                HttpRequestException { StatusCode: { } status } => $"The managed identity endpoint of this machine returned HTTP {(int)status}.",
                _ when settings.Credential.TenantId != null => "Check the certificate, the token file and the clock of this machine.",
                _ when transient => "The managed identity endpoint of this machine did not answer.",
                _ => "The managed identity endpoint of this machine sent no usable answer."
            };
            throw new SecurityHttp.CredentialException("gets no security events, because there is no token for it. " +
                (transient ? reason.TrimEnd('.') : reason + " Events are lost. Check the Super.Siem.Sentinel settings for the sign-in."), transient, AzureCredential.RetryAfter(ex));
        }
    }

    // Fixed texts only. An error of the service can name the subscription or quote the request.
    private static string Explain(HttpStatusCode status)
    {
        string answer = $"(HTTP {(int)status})";
        return status switch
        {
            HttpStatusCode.BadRequest => $"refused the format of security events {answer}. They are lost. " +
                "Deploy the template of this package version again, so that the rule knows every column.",
            HttpStatusCode.Unauthorized => $"refused the token {answer}. Security events are lost. " +
                "Check the clock of this machine and that the identity belongs to the tenant of the data collection rule.",
            HttpStatusCode.Forbidden => $"does not allow the identity to send security events {answer}. They are lost. Give it the role Monitoring Metrics " +
                "Publisher on the data collection rule. A new assignment can need 30 minutes. A data collection endpoint can also refuse public networks.",
            HttpStatusCode.NotFound => $"does not know the data collection rule or its stream {answer}. Security events are lost. " +
                "Check Super.Siem.Sentinel.Endpoint, RuleId and Stream.",
            HttpStatusCode.RequestEntityTooLarge => $"or a proxy in front of it refused the size of a request {answer}. Its security events are lost.",
            _ when (int)status < 300 => "sent no usable answer to security events. They can be missing. Check that no proxy answers instead.",
            _ => $"refused security events {answer}. They are lost. Check Super.Siem.Sentinel.Endpoint and the proxy."
        };
    }

    private static byte[] Join(IReadOnlyList<(int Position, byte[] Json)> rows)
    {
        using var body = new MemoryStream();
        body.WriteByte((byte)'[');
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0) body.WriteByte((byte)',');
            body.Write(rows[i].Json);
        }
        body.WriteByte((byte)']');
        return body.ToArray();
    }

    public void Dispose() => http.Dispose();
}
