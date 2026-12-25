using System.Net;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.Siem.Activities;

/// <summary>What the operator set for Microsoft Sentinel. Each error text is safe to log.</summary>
/// <param name="Address">The stream of one data collection rule.</param>
/// <param name="Resource">The service that the token is for.</param>
/// <param name="Credential">The identity with the role on the rule.</param>
internal sealed record SentinelSettings(Uri Address, string Resource, AzureCredential Credential)
{
    internal const string Prefix = SecuritySettings.Prefix + "Sentinel.";
    internal const string DefaultStream = "Custom-SuperSecurity_CL";

    // Each cloud has its own names. An endpoint also stands for its sign-in service, so nobody can combine two clouds.
    private static readonly (string Suffix, string Resource, string Authority)[] Clouds =
    [
        (".ingest.monitor.azure.com", "https://monitor.azure.com", "https://login.microsoftonline.com"),
        (".ingest.monitor.azure.us", "https://monitor.azure.us", "https://login.microsoftonline.us"),
        (".ingest.monitor.azure.cn", "https://monitor.azure.cn", "https://login.partner.microsoftonline.cn")
    ];

    /// <summary>The destination, or null if the operator names no endpoint. A mistake in the Sentinel settings costs Sentinel alone.</summary>
    internal static SecurityDestination? Open(RunConfiguration run, TimeSpan flushTimeout)
    {
        string problem = "Check the Super.Siem.Sentinel settings and the policy of the host.";
        try
        {
            if (run.ResolveOperator(Prefix + "Endpoint") is not { } endpoint) return null;
            // Look at the address first. Without a valid one the secret stays unread.
            var (address, resource, authority) = Read(run, endpoint);
            problem = "Check the outbound HTTP settings.";
            var transport = OutboundHttp.Resolve(run);
            problem = "Check the Super.Siem.Sentinel settings for the sign-in.";
            var settings = new SentinelSettings(address, resource, ReadCredential(run, transport, authority));
            return new(() => new SinkPipeline(new SentinelSink(settings, new SecurityHttp(transport.CreateClient(), "Microsoft Sentinel",
                SuperExtensions.CaptureLogger("SUPER-D009"))), SentinelSink.Options(flushTimeout)),
                Route: new(SentinelSink.Name, transport, address));
        }
        catch (FormatException ex) { problem = ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        RunHealth.Warn("SUPER-D014", $"Microsoft Sentinel gets no security events in this run. {problem} Other destinations are not affected.");
        return new(null);
    }

    internal static (Uri Address, string Resource, string Authority) Read(RunConfiguration run, string endpoint)
    {
        // The endpoint gets a token, so only the hosts of Azure Monitor are possible. Private link uses the same names.
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var host) || host.Scheme != "https" || !host.IsDefaultPort ||
            host.UserInfo.Length + host.Query.Length + host.Fragment.Length > 0 || host.AbsolutePath != "/" ||
            Clouds.FirstOrDefault(cloud => host.IdnHost.EndsWith(cloud.Suffix, StringComparison.OrdinalIgnoreCase)) is not { Suffix: not null } cloud ||
            // The metrics endpoint of the same resource takes no logs.
            host.IdnHost.Contains(".metrics.ingest.", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"{Prefix}Endpoint must be the logs ingestion endpoint of the data collection rule or endpoint, " +
                "such as https://name.region-1.ingest.monitor.azure.com, without a path.");
        string rule = run.ResolveOperator(Prefix + "RuleId") ?? "", stream = run.ResolveOperator(Prefix + "Stream") ?? DefaultStream;
        if (!Regex.IsMatch(rule, @"\Adcr-[0-9A-Za-z]{1,64}\z"))
            throw new FormatException($"{Prefix}RuleId must be the immutable ID of the data collection rule, which starts with dcr-.");
        if (!Regex.IsMatch(stream, @"\ACustom-[A-Za-z][A-Za-z0-9_]{0,63}\z"))
            throw new FormatException($"{Prefix}Stream must be a stream of the data collection rule, such as {DefaultStream}.");
        return (new Uri(host, $"/dataCollectionRules/{rule}/streams/{stream}?api-version=2023-01-01"), cloud.Resource, cloud.Authority);
    }

    private static AzureCredential ReadCredential(RunConfiguration run, OutboundHttp transport, string authority)
    {
        string? Operator(string name) => run.ResolveOperator(Prefix + name);
        string? Secret(string name)
        {
            try { return run.ResolveOperatorSecret(Prefix + name); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                throw new FormatException($"{Prefix}{name} is not available. Set it in the environment or name a credential asset there or in the machine file.");
            }
        }

        string? tenant = Operator("TenantId"), client = Operator("ClientId"), secret = Secret("ClientSecret");
        string? thumbprint = Operator("CertificateThumbprint"), pfx = Operator("CertificatePath"), token = Operator("TokenFile");
        int credentials = new[] { secret, thumbprint, pfx, token }.Count(value => value != null);
        // A forgotten secret must not become a sign-in as the machine.
        if (credentials > 1 || credentials == 0 && tenant != null)
            throw new FormatException($"Set exactly one of {Prefix}ClientSecret, CertificateThumbprint, CertificatePath and TokenFile for an application. " +
                "Leave them and TenantId out for a managed identity.");
        if (credentials == 1 && (tenant == null || client == null))
            throw new FormatException($"An application also needs {Prefix}TenantId and {Prefix}ClientId.");
        bool machine = Operator("MachineStore") is { } store && (bool.TryParse(store, out bool on) ? on
            : throw new FormatException($"{Prefix}MachineStore must be true or false."));
        var credential = new AzureCredential(transport.Profile, transport.CreateIdentityClient())
        {
            Authority = authority, TenantId = tenant, ClientId = client, Secret = secret, Thumbprint = thumbprint,
            MachineStore = machine && thumbprint != null, PfxPath = pfx, TokenFile = token,
            PfxPassword = pfx != null && Secret("CertificatePassword") is { } password ? new NetworkCredential("", password).SecurePassword : null
        };
        credential.Validate();
        return credential;
    }
}
