using System.Globalization;
using System.Net.Security;
using System.Security.Authentication;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>What the operator set for a syslog receiver. Each error text is safe to log.</summary>
/// <param name="Host">DNS name or IP address of the receiver. Its certificate must name it.</param>
/// <param name="Port">TCP port of the receiver.</param>
/// <param name="Encoder">Turns records into messages.</param>
/// <param name="CountOctets">Whether the length stands before each message. Otherwise a line break ends it.</param>
/// <param name="Tls">Null sends without encryption.</param>
internal sealed record SyslogSettings(string Host, int Port, SyslogEncoder Encoder, bool CountOctets, SslClientAuthenticationOptions? Tls)
{
    internal const string Prefix = SecuritySettings.Prefix + "Syslog.";
    // RFC 5425 registers this port and recommends this length.
    private const int TlsPort = 6514, DefaultBytes = 8192;
    // The header of a message and the fields that every record keeps need this much.
    internal const int MinBytes = 4096, MaxBytes = 64 * 1024;

    /// <summary>The destination, or null if the operator names no address. A mistake in the syslog settings costs syslog alone.</summary>
    internal static SecurityDestination? Open(RunConfiguration run, TimeSpan flushTimeout)
    {
        string problem = "Check the Super.Siem.Syslog settings and the policy of the host.";
        try
        {
            if (run.ResolveOperator(Prefix + "Address") is not { } address) return null;
            var settings = Read(run, address, out bool encrypted);
            if (encrypted)
            {
                problem = "Check the outbound HTTP settings, which also hold the certificates for syslog.";
                settings = settings with { Tls = Secure(OutboundHttp.ResolveOptional(run).CreateTlsOptions(settings.Host)) };
            }
            return new(() => new SinkPipeline(new SyslogSink(settings, new DestinationLog("The syslog receiver",
                SuperExtensions.CaptureLogger("SUPER-D009"))), SyslogSink.Options(flushTimeout)));
        }
        catch (FormatException ex) { problem = ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        RunHealth.Warn("SUPER-D014", $"The syslog receiver gets no security events in this run. {problem} Other destinations are not affected.");
        return new(null);
    }

    // The system may still offer older versions. RFC 9662 asks for TLS 1.2 at least.
    internal static SslClientAuthenticationOptions Secure(SslClientAuthenticationOptions options)
    {
        if (options.EnabledSslProtocols == SslProtocols.None) options.EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        return options;
    }

    internal static SyslogSettings Read(RunConfiguration run, string address, out bool encrypted)
    {
        string? Operator(string name) => run.ResolveOperator(Prefix + name);
        int Number(string name, int fallback, int minimum, int maximum) => Operator(name) is not { } text ? fallback
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= maximum ? value
            : throw new FormatException($"{Prefix}{name} must be a number from {minimum} to {maximum}.");

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("tls" or "tcp") || uri.Port == 0 ||
            Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown ||
            uri.UserInfo.Length + uri.Query.Length + uri.Fragment.Length > 0 || uri.AbsolutePath is not ("" or "/"))
            throw new FormatException($"{Prefix}Address must look like tls://siem.example.com:6514, without a user name or a path.");
        encrypted = uri.Scheme == "tls";
        // No port is registered for syslog over plain TCP, and receivers use different ones.
        if (uri.Port < 0 && !encrypted) throw new FormatException($"{Prefix}Address needs a port after a tcp:// address.");
        var format = Operator("Format") switch
        {
            null or "json" => SyslogFormat.Json,
            "cef" => SyslogFormat.Cef,
            "leef" => SyslogFormat.Leef,
            _ => throw new FormatException($"{Prefix}Format must be json, cef or leef.")
        };
        bool octets = Operator("Framing") switch
        {
            null or "octet-counting" => true,
            "newline" => false,
            _ => throw new FormatException($"{Prefix}Framing must be octet-counting or newline.")
        };
        return new(uri.IdnHost, uri.Port < 0 ? TlsPort : uri.Port,
            new(format, Number("Facility", 16, 0, 23), Number("MaxBytes", DefaultBytes, MinBytes, MaxBytes)), octets, null);
    }
}
