using System.Activities;
using System.Collections;
using System.ComponentModel;
using System.Data;

namespace Super.SecOps.Activities;

/// <summary>Sorts certificates by the days that are left and picks those that end soon.</summary>
[DisplayName(Name)]
[Description("Sorts certificates by the days until they end. Returns those that end soon as a list, and every certificate as a table.")]
public sealed class CheckCertificateExpiry : CodeActivity
{
    internal const string CertificatesDescription = "Certificates from Get Server Certificate or Get Certificates From Store. One certificate, an array or a list.";
    internal const string WarningDaysDescription = "A certificate that ends within this number of days is expiring. Defaults to 30.";
    internal const string ExpiringDescription = "Certificates that have ended or end within the warning days, the earliest first.";
    internal const string TableDescription = "All certificates, the earliest end first. DaysLeft has the full days until the end and is negative after it.";
    private const string Name = "Check Certificate Expiry";

    /// <summary>Creates a Check Certificate Expiry activity.</summary>
    public CheckCertificateExpiry() => DisplayName = Name;

    /// <summary>Certificates to check.</summary>
    [RequiredArgument, Description(CertificatesDescription)]
    public InArgument<object> Certificates { get; set; } = new();

    /// <summary>Number of days before the end that counts as expiring.</summary>
    [Description(WarningDaysDescription)]
    public InArgument<int> WarningDays { get; set; } = 30;

    /// <summary>Certificates that need a renewal.</summary>
    [Description(ExpiringDescription)]
    public OutArgument<CertificateInfo[]> Expiring { get; set; } = new();

    /// <summary>All certificates with the days that are left.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        int days = WarningDays.Get(context);
        if (days is < 0 or > 36500) throw new ArgumentOutOfRangeException(nameof(WarningDays), "WarningDays must be between 0 and 36500.");
        var (expiring, table) = Check(Read(Certificates.Get(context)), days, DateTime.UtcNow);
        Expiring.Set(context, expiring);
        Table.Set(context, table);
    }

    internal static (CertificateInfo[] Expiring, DataTable Table) Check(IEnumerable<CertificateInfo> certificates, int warningDays, DateTime now)
    {
        var sorted = certificates.OrderBy(static one => one.NotAfter).ThenBy(static one => one.Source, StringComparer.Ordinal).ToList();
        var table = new DataTable("Certificates")
        {
            Columns =
            {
                "Source", "Subject", "Names", "Issuer",
                new DataColumn("NotBefore", typeof(DateTime)) { DateTimeMode = DataSetDateTime.Utc },
                new DataColumn("NotAfter", typeof(DateTime)) { DateTimeMode = DataSetDateTime.Utc },
                { "DaysLeft", typeof(int) }, { "IsExpiring", typeof(bool) }, { "IsValid", typeof(bool) },
                "Problems", "ChainStatus", "KeyAlgorithm", { "KeySize", typeof(int) }, "SignatureAlgorithm", "SerialNumber",
                "Sha1Thumbprint", "Sha256Thumbprint"
            }
        };
        foreach (var one in sorted)
        {
            // An end 12 hours ago is day -1, so 0 always means that the certificate still works today.
            table.Rows.Add(one.Source, one.Subject, string.Join(", ", one.Names), one.Issuer, one.NotBefore, one.NotAfter,
                (int)Math.Floor((one.NotAfter - now).TotalDays), IsExpiring(one), one.IsValid, one.Problems.ToString(), one.ChainStatus,
                one.KeyAlgorithm, one.KeySize, one.SignatureAlgorithm, one.SerialNumber, one.Sha1Thumbprint, one.Sha256Thumbprint);
        }
        return ([.. sorted.Where(IsExpiring)], table);

        bool IsExpiring(CertificateInfo one) => one.NotAfter - now <= TimeSpan.FromDays(warningDays);
    }

    private static List<CertificateInfo> Read(object? input)
    {
        if (input is CertificateInfo single) return [single];
        if (input is not IEnumerable list || input is string)
            throw new ArgumentException("Certificates must be a certificate or a list of certificates from Get Server Certificate or Get Certificates From Store.");
        var certificates = new List<CertificateInfo>();
        foreach (object? item in list)
            certificates.Add(item as CertificateInfo
                ?? throw new ArgumentException($"Certificates has an item at position {certificates.Count} that is not a certificate."));
        return certificates;
    }
}
