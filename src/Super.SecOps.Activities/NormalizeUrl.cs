using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>
/// Writes a URL so that equal addresses have equal text and names its host and registered domain. The URL can
/// be defanged. It is never opened.
/// </summary>
[DisplayName(Name)]
[Description("Writes a URL in one standard form and returns its host and registered domain. Accepts defanged URLs. Never opens the URL.")]
public sealed class NormalizeUrl : CodeActivity
{
    internal const string UrlDescription = "A URL, live or defanged. Without a scheme, http is assumed.";
    internal const string RemoveFragmentDescription = "Remove the part behind #, which browsers do not send to the server. Off by default.";
    internal const string IsValidDescription = "True if the text is a URL with a valid host. False leaves the other outputs empty.";
    internal const string NormalizedUrlDescription = "Live URL with a lower-case scheme and host, Punycode, a dotted IPv4 address and no default port. Defang it before you show it to people.";
    internal const string HostDescription = "Host name or IP address without the port.";
    internal const string RegistrableDomainDescription = "The domain that somebody registered, such as example.co.uk, or the customer's name at a hosting provider. Empty for IP addresses and names without one.";
    private const string Name = "Normalize URL";

    /// <summary>Creates a Normalize URL activity.</summary>
    public NormalizeUrl() => DisplayName = Name;

    /// <summary>A URL, live or defanged.</summary>
    [RequiredArgument, Description(UrlDescription)]
    public InArgument<string> Url { get; set; } = new();

    /// <summary>Removes the part behind #.</summary>
    [Description(RemoveFragmentDescription)]
    public InArgument<bool> RemoveFragment { get; set; } = new();

    /// <summary>Path of a newer Public Suffix List file.</summary>
    [Description(ExtractIocs.SuffixListPathDescription)]
    public InArgument<string> SuffixListPath { get; set; } = new();

    /// <summary>True if the text is a URL.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>The URL in its standard form.</summary>
    [Description(NormalizedUrlDescription)]
    public OutArgument<string> NormalizedUrl { get; set; } = new();

    /// <summary>Host name or IP address.</summary>
    [Description(HostDescription)]
    public OutArgument<string> Host { get; set; } = new();

    /// <summary>Registered domain of the host.</summary>
    [Description(RegistrableDomainDescription)]
    public OutArgument<string> RegistrableDomain { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var suffixes = PublicSuffixList.Load(SuffixListPath.Get(context));
        string? url = IndicatorScanner.ReadUrl(Url.Get(context) ?? "", suffixes)?.Normalized;
        string host = url is null ? "" : UrlForm.HostOf(url).Trim('[', ']');
        bool isAddress = host.Contains(':') || IpNetwork.TryParseIPv4(host, fourParts: true, out _, out _);
        IsValid.Set(context, url is not null);
        NormalizedUrl.Set(context, url is null ? "" : RemoveFragment.Get(context) ? UrlForm.WithoutFragment(url) : url);
        Host.Set(context, host);
        // The Public Suffix List lets any unknown ending count as a suffix, but nobody can register server.local.
        RegistrableDomain.Set(context, host.Length == 0 || isAddress || HostName.IsReserved(host) ? "" : suffixes.RegistrableDomain(host, includePrivate: true) ?? "");
    }
}
