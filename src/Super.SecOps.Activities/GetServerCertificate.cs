using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities;

/// <summary>
/// Reads the TLS certificate of a server and checks its dates, name and chain. An invalid certificate is a result
/// and not an error, so check <see cref="IsValid"/>.
/// </summary>
[DisplayName(Name)]
[Description("Connects to a server, reads its TLS certificate and reports every problem. Sends no data after the handshake. Check Is valid, because an invalid certificate does not fail the step.")]
public sealed class GetServerCertificate : AsyncCodeActivity
{
    internal const string HostDescription = "Name or IP address of the server, such as shop.example. No URL and no port.";
    internal const string PortDescription = "TCP port that starts with a TLS handshake. Defaults to 443. STARTTLS, as on port 587 or 25, is not supported.";
    internal const string ServerNameDescription = "Name to ask for and to compare with the certificate (SNI). Defaults to Host. Set it to check one server behind a load balancer by its address.";
    internal const string TimeoutDescription = "Longest time for the name lookup, the connection and the handshake together. Defaults to 15 seconds.";
    internal const string CertificateDescription = "Public data of the certificate with its problems, chain, protocol and cipher suite.";
    internal const string IsValidDescription = "True when the dates, name and chain have no problem on this robot. It does not tell whether the certificate was revoked.";
    internal const string ProblemsDescription = "Every problem, such as Expired, WrongName. None when there is none.";
    private const string Name = "Get Server Certificate";

    /// <summary>Creates a Get Server Certificate activity.</summary>
    public GetServerCertificate() => DisplayName = Name;

    /// <summary>Name or IP address of the server.</summary>
    [RequiredArgument, Description(HostDescription)]
    public InArgument<string> Host { get; set; } = new();

    /// <summary>TCP port of the server.</summary>
    [Description(PortDescription)]
    public InArgument<int> Port { get; set; } = 443;

    /// <summary>Name that the server and the certificate are asked for.</summary>
    [Description(ServerNameDescription)]
    public InArgument<string> ServerName { get; set; } = new();

    /// <summary>Longest time for the whole check.</summary>
    [Description(TimeoutDescription)]
    public InArgument<TimeSpan> Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The certificate and its problems.</summary>
    [Description(CertificateDescription)]
    public OutArgument<CertificateInfo> Certificate { get; set; } = new();

    /// <summary>Whether no check found a problem.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>The problems of the certificate.</summary>
    [Description(ProblemsDescription)]
    public OutArgument<CertificateProblems> Problems { get; set; } = new();

    /// <summary>Returns the roots to trust instead of those of the system. Only tests set it.</summary>
    internal Func<X509Certificate2Collection>? Roots { get; init; }

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        string host = ReadName(Host.Get(context), "Host");
        string? other = ServerName.Get(context);
        string serverName = (string.IsNullOrWhiteSpace(other) ? host : ReadName(other, "Server name")).TrimEnd('.');
        int port = Port.Get(context);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
        var timeout = Timeout.Get(context);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(Timeout), "Timeout must be longer than zero and at most one hour.");

        var cancel = new CancellationTokenSource();
        context.UserState = cancel;
        var done = new TaskCompletionSource<CertificateInfo>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { done.SetResult(await ServerProbe.ReadAsync(host, port, serverName, timeout, Roots, cancel.Token).ConfigureAwait(false)); }
            catch (Exception) when (cancel.IsCancellationRequested) { done.SetCanceled(cancel.Token); }
            catch (Exception error)
            {
                done.SetException(error);
                // A step that was canceled meanwhile does not read the error.
                _ = done.Task.Exception;
            }
            callback(done.Task);
        });
        return done.Task;
    }

    /// <inheritdoc />
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        // The cancellation can arrive when the certificate has already been read.
        if (context.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }
        var info = ((Task<CertificateInfo>)result).GetAwaiter().GetResult();
        Certificate.Set(context, info);
        IsValid.Set(context, info.IsValid);
        Problems.Set(context, info.Problems);
    }

    /// <inheritdoc />
    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

    internal static string ReadName(string? value, string input)
    {
        string text = value?.Trim() ?? "";
        // .NET ignores a port after a bracket.
        bool cut = text.StartsWith('[') && !text.EndsWith(']');
        if (!cut && text.Contains(':') && IPAddress.TryParse(text, out var address)) return address.ToString();
        if (HostName.ToAscii(text) is { } name)
        {
            // Without the dot at the end, the system can add a domain of its own and find another server.
            if (!IndicatorScanner.EndsInNumber(name)) return text.EndsWith('.') ? name + "." : name;
            // The system reads 010 as 8 and 192.168.1 as 192.168.0.1, so the step would check another server. The last
            // part of a name is never a number, so only an ordinary address passes with one.
            if (IpNetwork.TryParseIPv4(name, fourParts: true, out _, out bool unusual) && !unusual) return name;
        }
        throw new ArgumentException($"{input} must be a name such as shop.example or an IP address, without https:// and without a port. Write an IPv4 address with four decimal numbers and without leading zeros.");
    }
}
