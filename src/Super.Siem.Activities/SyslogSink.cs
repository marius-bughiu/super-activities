using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>
/// Sends records to a syslog receiver over TCP. Syslog has no acknowledgement, so each batch has a connection of its own. Super
/// ends its side after the last message and waits until the receiver ends the other one, which it does after it has read
/// everything. A batch is repeated after a broken connection, so a record can also arrive twice. Every copy has the same ID.
/// </summary>
internal sealed class SyslogSink(SyslogSettings settings, DestinationLog log, SyslogSink.Limits? limits = null) : IConfirmingSink, IDisposable
{
    /// <param name="Batch">Time for all attempts to deliver one batch.</param>
    /// <param name="Connect">Time to connect, with the TLS handshake.</param>
    /// <param name="Settle">Time after that, and after one more round trip, for the receiver to refuse the connection.</param>
    /// <param name="Write">Time to hand over the messages of one attempt.</param>
    /// <param name="Close">Time for the receiver to end the connection.</param>
    /// <param name="FirstWait">The wait before the first repetition. It doubles up to 30 seconds.</param>
    internal sealed record Limits(TimeSpan Batch, TimeSpan Connect, TimeSpan Settle, TimeSpan Write, TimeSpan Close, TimeSpan FirstWait);

    internal const string Name = "SecuritySyslog";
    private const double MaxWaitMs = 30_000;
    private static readonly Limits Default = new(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(100),
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));
    private readonly Limits _limits = limits ?? Default;
    private long _hurryUntil;

    internal static SinkOptions Options(TimeSpan flushTimeout) => new()
    {
        DiagnosticName = Name,
        // A broken connection repeats the whole batch, so keep it small.
        BatchSize = 256,
        BatchDelay = TimeSpan.FromSeconds(1),
        // The sink repeats a batch itself, and only if that can help.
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
        var missing = new HashSet<int>();
        byte[] messages = Frame(batch, missing);
        if (missing.Count > 0) log.Report("gets no copy of some security events, because they do not fit into Super.Siem.Syslog.MaxBytes. Set a higher limit.");
        if (messages.Length > 0 && !await DeliverAsync(messages, cancellationToken).ConfigureAwait(false))
            missing.UnionWith(Enumerable.Range(0, batch.Count));
        return Task.FromResult<IReadOnlySet<int>>(missing);
    }

    public void Hurry(long until) => Volatile.Write(ref _hurryUntil, until);

    private byte[] Frame(IReadOnlyList<SinkEvent> batch, HashSet<int> missing)
    {
        using var stream = new MemoryStream();
        for (int i = 0; i < batch.Count; i++)
        {
            if (settings.Encoder.Encode(batch[i]) is not { } message)
            {
                missing.Add(i);
                continue;
            }
            if (settings.CountOctets) stream.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{message.Length} ")));
            stream.Write(message);
            if (!settings.CountOctets) stream.WriteByte((byte)'\n');
        }
        return stream.ToArray();
    }

    /// <summary>Repeat an attempt until the receiver has read the messages or the time ends.</summary>
    private async Task<bool> DeliverAsync(byte[] messages, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(_limits.Batch);
        string problem = "did not answer in time";
        int failures = 0;
        while (true)
        {
            try
            {
                if (await AttemptAsync(messages, limit.Token).ConfigureAwait(false)) return true;
                // It most likely has the messages. A repetition would send every batch to such a receiver many times.
                log.Report("took security events but did not end the connection, so Super does not know whether it has read them. " +
                    "Check that Super.Siem.Syslog.Address leads to a syslog receiver, and its load.");
                return false;
            }
            catch (AuthenticationException)
            {
                problem = "could not be reached, because the secure connection failed. Check its certificate, the name in Super.Siem.Syslog.Address " +
                    "and the certificates in the outbound HTTP settings";
            }
            catch (SocketException) { problem = "could not be reached"; }
            // A receiver with TLS 1.3 refuses a client certificate only after the handshake.
            catch (IOException) { problem = "broke the connection"; }
            catch (OperationCanceledException) when (!limit.IsCancellationRequested) { problem = "did not answer in time"; }
            catch (OperationCanceledException) { return End(); }
            // One failure is ordinary while a server restarts.
            if (++failures == 2) Report();
            try { await WaitAsync(failures, limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return End(); }
        }

        void Report() => log.Report($"{problem}. Super repeats the messages for a limited time. Security events can be lost.");

        // The attempts of one batch can fail in different ways, and one message about them is enough.
        bool End()
        {
            if (failures < 2) Report();
            return false;
        }
    }

    /// <summary>Send everything over a new connection.</summary>
    /// <returns>Whether the receiver ended the connection after it had read everything. False if it did not end it in time.</returns>
    private async Task<bool> AttemptAsync(byte[] messages, CancellationToken limit)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit);
        attempt.CancelAfter(_limits.Connect);
        using var client = new TcpClient();
        long start = Environment.TickCount64;
        await client.ConnectAsync(settings.Host, settings.Port, attempt.Token).ConfigureAwait(false);
        var trip = TimeSpan.FromMilliseconds(Environment.TickCount64 - start);
        Stream stream = client.GetStream();
        SslStream? secure = null;
        if (settings.Tls != null)
        {
            stream = secure = new SslStream(stream);
            await secure.AuthenticateAsClientAsync(settings.Tls, attempt.Token).ConfigureAwait(false);
        }
        using var owned = stream;
        var end = ReadToEndAsync(stream, limit);
        // A receiver can check the client certificate or its number of connections only now. It then closes without a word, and
        // that would look like the end after the last message.
        await Task.WhenAny(end, Task.Delay(_limits.Settle + trip, limit)).ConfigureAwait(false);
        limit.ThrowIfCancellationRequested();
        await ThrowIfEnded().ConfigureAwait(false);
        attempt.CancelAfter(_limits.Write);
        await stream.WriteAsync(messages, attempt.Token).ConfigureAwait(false);
        await ThrowIfEnded().ConfigureAwait(false);
        if (secure != null) await secure.ShutdownAsync().WaitAsync(attempt.Token).ConfigureAwait(false);
        client.Client.Shutdown(SocketShutdown.Send);

        // If messages are still unread at the receiver, its system resets the connection, and this fails.
        try { await end.WaitAsync(_limits.Close, limit).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
        return true;

        async Task ThrowIfEnded()
        {
            if (!end.IsCompleted) return;
            await end.ConfigureAwait(false);
            throw new IOException("The receiver ended the connection too early.");
        }
    }

    // A receiver has nothing to say. With TLS 1.3 its system sends session tickets, or refuses a certificate.
    private static Task ReadToEndAsync(Stream stream, CancellationToken limit)
    {
        var end = Read();
        // If writing fails first, nobody waits for this one.
        _ = end.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return end;

        async Task Read()
        {
            var answer = new byte[1024];
            while (await stream.ReadAsync(answer, limit).ConfigureAwait(false) > 0) { }
        }
    }

    private async Task WaitAsync(int failures, CancellationToken limit)
    {
        double wait = Math.Min(MaxWaitMs, _limits.FirstWait.TotalMilliseconds * Math.Pow(2, Math.Min(failures - 1, 20))) / 2 * (1 + Random.Shared.NextDouble());
        long start = Environment.TickCount64;
        // Look again from time to time, because the end of the run can begin to wait in the meantime.
        while (true)
        {
            bool hurried = Environment.TickCount64 < Volatile.Read(ref _hurryUntil);
            double left = (hurried ? Math.Min(wait, SecurityHttp.HurriedWaitMs) : wait) - (Environment.TickCount64 - start);
            if (left <= 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(left, 100)), limit).ConfigureAwait(false);
        }
    }

    public void Dispose() => log.Dispose();
}
