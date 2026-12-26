using System.Globalization;
using System.Net;
using Super.Extensions;
using Super.Shared;
using UiPath.Activities.Api.Base;

namespace Super.Audit.Activities;

// Every setting belongs to the machine's operator. A project cannot turn the trail on or off, choose
// where it goes or change what it signs with. It can only classify its own steps.
internal sealed class AuditTrailSettings
{
    internal const string Prefix = "Super.Audit.Trail.";
    internal static readonly AuditTrailSettings Off = new();
    /// <summary>Replaces keys and stores in tests.</summary>
    internal static Func<IActivitiesSettingsReader?, AuditTrailSettings> Source { get; set; } = Read;

    internal bool Enabled { get; init; }
    internal bool CaptureInputs { get; init; }
    internal SecurityActivityMap Map { get; init; } = SecurityActivityMap.Default;
    internal SegmentStore Spool { get; init; } = null!;
    /// <summary>When to close a segment with a checkpoint.</summary>
    internal int CheckpointRecords { get; init; } = 200;
    internal TimeSpan CheckpointAge { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>The longest time that the end of a run waits for the trail.</summary>
    internal TimeSpan Flush { get; init; } = TimeSpan.FromSeconds(5);
    internal IDigestSigner Signer { get; init; } = null!;
    internal TimestampClient? Timestamps { get; init; }
    internal IReadOnlyList<IAuditStore> Stores { get; init; } = [];
    /// <summary>Files that a workflow attached and that wait for the stores.</summary>
    internal EvidenceFiles Evidence { get; init; } = null!;

    internal static AuditTrailSettings Read(IActivitiesSettingsReader? reader)
    {
        try
        {
            var settings = reader as RunConfiguration ?? new RunConfiguration(reader);
            if (settings.Disabled || settings.Failed || settings.IsDisabled(typeof(AuditTrailExtension))) return Off;
            string? Operator(string name) => settings.ResolveOperator(Prefix + name) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
            string Needed(string name) => Operator(name) ?? throw new FormatException();
            if (!Flag(Operator("Enabled"))) return Off;

            string directory = Needed("Directory");
            var http = OutboundHttp.Resolve(settings);
            var (client, identity) = (http.CreateClient(), http.CreateIdentityClient());
            // A workflow must not choose the identity that signs and stores its own trail.
            string? Secret(string name) => settings.ResolveOperatorSecret(Prefix + name, hostOnly: true) is { } text &&
                !string.IsNullOrWhiteSpace(text) ? text : null;
            var azure = new Lazy<AzureCredential>(() =>
            {
                string? thumbprint = Operator("Azure.CertificateThumbprint");
                var credential = new AzureCredential(http.Profile, identity)
                {
                    Authority = Operator("Azure.Authority") ?? "https://login.microsoftonline.com",
                    TenantId = Operator("Azure.TenantId"), ClientId = Operator("Azure.ClientId"), Secret = Secret("Azure.ClientSecret"),
                    Thumbprint = thumbprint, MachineStore = thumbprint != null && Flag(Operator("MachineStore")),
                    PfxPath = Operator("Azure.CertificatePath"),
                    PfxPassword = Secret("Azure.CertificatePassword") is { } password ? new NetworkCredential("", password).SecurePassword : null
                };
                credential.Validate();
                return credential;
            });
            var aws = new Lazy<AwsCredential>(() => (Operator("Aws.AccessKeyId"), Secret("Aws.SecretAccessKey")) switch
            {
                (null, null) => new(identity),
                ({ } id, { } secret) => new(new AwsKeys(id, secret, Secret("Aws.SessionToken"))),
                _ => throw new FormatException()
            });

            string key = Needed("Key");
            SignatureAlgorithm Algorithm() => Operator("Algorithm") switch
            {
                null or "ES256" => SignatureAlgorithm.ES256,
                "PS256" => SignatureAlgorithm.PS256,
                _ => throw new FormatException()
            };
            IDigestSigner signer = Needed("Signer") switch
            {
                "KeyVault" => new KeyVaultSigner(client, azure.Value, key, Algorithm()),
                "Kms" => new KmsSigner(client, aws.Value, key, Algorithm()),
                "Certificate" => CertificateSigner.Open(key, Flag(Operator("MachineStore"))),
                _ => throw new FormatException()
            };
            // The trail itself ends an upload that takes too long. The operator's limit for a request is made for small ones.
            var files = http.CreateClient();
            files.Timeout = Timeout.InfiniteTimeSpan;
            var stores = new List<IAuditStore>();
            if (Operator("Azure.ContainerUrl") is { } container) stores.Add(new AzureBlobStore(client, azure.Value, container) { Files = files });
            if (Operator("Aws.Bucket") is { } bucket)
                stores.Add(new S3Store(client, aws.Value, bucket, Needed("Aws.Region"), Operator("Aws.Prefix"),
                    Limit(Needed("Aws.RetentionDays"), 0, 1, 36500)) { Files = files });
            if (stores.Count == 0)
                stores.Add(new FolderStore(Path.Combine(directory, "sealed"), Limit(Operator("LocalRetentionDays"), 30, 1, 3650)));

            return new()
            {
                Enabled = true,
                Spool = new(PrivateFiles.Audit, directory, Limit(Operator("MaxMegabytes"), 256, 1, 10240) * 1024L * 1024),
                CaptureInputs = Flag(Operator("CaptureInputs")),
                CheckpointRecords = Limit(Operator("CheckpointRecords"), 200, 1, 10000),
                CheckpointAge = TimeSpan.FromSeconds(Limit(Operator("CheckpointSeconds"), 60, 1, 3600)),
                Flush = TimeSpan.FromSeconds(Limit(Operator("FlushSeconds"), 5, 1, 60)),
                Signer = signer,
                Timestamps = Operator("TimestampUrl") is { } url ? new(client, url) : null,
                Stores = stores,
                Evidence = new(Path.Combine(directory, "evidence"), Limit(Operator("EvidenceMegabytes"), 1024, 1, 102400) * 1024L * 1024,
                    TimeSpan.FromSeconds(Limit(Operator("EvidenceSeconds"), 120, 1, 3600)), stores),
                Map = ProjectMap(settings)
            };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Never disclose an address, a key name or the rejected text.
            RunHealth.Warn("SUPER-D029", "The audit trail is off for this run. Check the Super.Audit.Trail settings, the signing key and the network settings.");
            return Off;
        }
    }

    // A mistake in the project must not turn off what the operator enabled. The forwarder reports it.
    private static SecurityActivityMap ProjectMap(RunConfiguration settings)
    {
        try { return SecurityActivityMap.Parse(settings.ResolveOptional(SecurityActivityMap.SettingKey)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D029", $"{SecurityActivityMap.SettingKey} is invalid or unavailable. The audit trail uses the default activity map.");
            return SecurityActivityMap.Default;
        }
    }

    private static bool Flag(string? text) => text != null && (bool.TryParse(text, out bool on) ? on : throw new FormatException());

    private static int Limit(string? text, int fallback, int minimum, int maximum) =>
        text == null ? fallback : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) &&
            value >= minimum && value <= maximum ? value : throw new FormatException();
}
