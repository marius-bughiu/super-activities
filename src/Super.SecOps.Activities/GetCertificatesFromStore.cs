using System.Activities;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities;

/// <summary>Lists the certificates in one Windows certificate store with their problems. It changes nothing.</summary>
[DisplayName(Name)]
[Description("Lists the certificates in a Windows certificate store with their dates and problems. Reads no private key and changes nothing. Fails on Linux.")]
public sealed class GetCertificatesFromStore : CodeActivity
{
    internal const string LocationDescription = "Store of the machine or of the user who runs the job. Defaults to LocalMachine.";
    internal const string StoreDescription = "Name of the store. Defaults to My, which Windows shows as Personal. Others are WebHosting, CA and Root.";
    internal const string CertificatesDescription = "Every certificate in the store. Use Check Certificate Expiry to sort them by the days that are left.";
    private const string Name = "Get Certificates From Store";

    /// <summary>Creates a Get Certificates From Store activity.</summary>
    public GetCertificatesFromStore() => DisplayName = Name;

    /// <summary>Store of the machine or of the user.</summary>
    [Description(LocationDescription)]
    public StoreLocation Location { get; set; } = StoreLocation.LocalMachine;

    /// <summary>Name of the store.</summary>
    [Description(StoreDescription)]
    public InArgument<string> Store { get; set; } = "My";

    /// <summary>The certificates in the store.</summary>
    [Description(CertificatesDescription)]
    public OutArgument<CertificateInfo[]> Certificates { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        if (!Enum.IsDefined(Location)) throw new ArgumentOutOfRangeException(nameof(Location));
        string name = Store.Get(context)?.Trim() ?? "";
        // Windows reads \\server\My as the store of another machine.
        if (name.Length == 0 || name.IndexOfAny(['\\', '/']) >= 0)
            throw new ArgumentException("Store must be the name of a store on this machine, such as My.");
        // An empty list would look like a machine without certificates.
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Certificate stores exist only on Windows. This robot runs on another system.");

        using var store = new X509Store(name, Location);
        try { store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly); }
        catch (CryptographicException error)
        {
            throw new InvalidOperationException($"The store {Location}\\{name} does not exist or this user cannot read it.", error);
        }
        Certificates.Set(context, Read(store.Certificates, $"{Location}\\{name}", DateTime.UtcNow));
    }

    internal static CertificateInfo[] Read(X509Certificate2Collection certificates, string source, DateTime now)
    {
        try { return [.. certificates.Select(one => CertificateReader.Read(one, source, now))]; }
        finally
        {
            foreach (var one in certificates) one.Dispose();
        }
    }
}
