using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>What the operator set for Splunk. Each error text is safe to log.</summary>
internal sealed record SplunkSettings(Uri Endpoint, string Token, HecEncoder Encoder, bool Compress, bool Acknowledge)
{
    internal const string Prefix = SecuritySettings.Prefix + "Splunk.";
    private const string Collector = "/services/collector/event";

    internal Uri AckEndpoint => new UriBuilder(Endpoint) { Path = Endpoint.AbsolutePath[..^"event".Length] + "ack" }.Uri;

    /// <summary>The destination, or null if the operator names no address. A mistake in the Splunk settings costs Splunk alone.</summary>
    internal static SecurityDestination? Open(RunConfiguration run, TimeSpan flushTimeout)
    {
        string problem = "Check the Super.Siem.Splunk settings and the policy of the host.";
        try
        {
            if (run.ResolveOperator(Prefix + "Url") is not { } address) return null;
            var settings = Read(run, address);
            problem = "Check the outbound HTTP settings.";
            var transport = OutboundHttp.ResolveOptional(run).For(settings.Endpoint);
            return new(() => new SinkPipeline(new SplunkSink(settings, new SecurityHttp(transport.CreateClient(), "Splunk",
                SuperExtensions.CaptureLogger("SUPER-D009"))), SplunkSink.Options(flushTimeout)),
                Route: new(SplunkSink.Name, transport, settings.Endpoint));
        }
        catch (FormatException ex) { problem = ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        RunHealth.Warn("SUPER-D014", $"Splunk gets no security events in this run. {problem} Other destinations are not affected.");
        return new(null);
    }

    internal static SplunkSettings Read(RunConfiguration run, string address)
    {
        string? Operator(string name) => run.ResolveOperator(Prefix + name);
        string? Name(string name, Predicate<string> valid) => Operator(name) is not { } text ? null
            : valid(text) ? text : throw new FormatException($"{Prefix}{name} is not a valid name.");
        bool Flag(string name, bool fallback) => Operator(name) is not { } text ? fallback
            : bool.TryParse(text, out bool on) ? on : throw new FormatException($"{Prefix}{name} must be true or false.");

        return new(Address(address), ReadToken(run),
            new(Name("Index", ValidIndex), Name("SourceType", ValidLabel) ?? "super:security",
                Name("Source", ValidLabel) ?? "M.Super.Siem.Activities", Name("Host", ValidLabel)),
            Flag("Compress", false), Flag("Acknowledge", false));
    }

    private static Uri Address(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http") ||
            address.UserInfo.Length + address.Query.Length + address.Fragment.Length > 0)
            throw new FormatException($"{Prefix}Url must be the https address of the HTTP Event Collector, without a user name or a query.");
        // The transport never sends a loopback request through a proxy, so it stays on this computer.
        if (address is { Scheme: "http", IsLoopback: false })
            throw new FormatException($"{Prefix}Url must start with https. Plain HTTP would send the token to another computer without encryption.");
        // People also copy the address of the endpoint from an example.
        string path = Regex.Replace(address.AbsolutePath, @"(/services/collector(/event)?)?/*\z", "");
        return new UriBuilder(address) { Path = path + Collector }.Uri;
    }

    private static string ReadToken(RunConfiguration run)
    {
        string? token;
        try { token = run.ResolveOperatorSecret(Prefix + "Token"); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { token = null; }
        // An invalid character would make HttpClient repeat the value in an exception.
        return token is { Length: > 0 } && token.All(static c => c is > ' ' and <= '~') ? token : throw new FormatException(
            $"{Prefix}Token is missing or its asset is unavailable. Set it in the environment or name a credential asset there or in the machine file.");
    }

    /// <summary>The naming rules for an index. Names with an underscore in front belong to Splunk.</summary>
    internal static bool ValidIndex(string text) => Regex.IsMatch(text, @"\A[a-z0-9][a-z0-9_-]{0,79}\z") && !text.Contains("kvstore");

    internal static bool ValidLabel(string text) => Regex.IsMatch(text, @"\A[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}\z");
}
