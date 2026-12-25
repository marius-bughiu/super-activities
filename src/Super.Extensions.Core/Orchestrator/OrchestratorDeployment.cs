using System.Globalization;
using System.Text;

namespace Super.Orchestrator;

/// <summary>Trusted tenant and identity endpoints. Obtain these from deployment configuration.</summary>
public sealed class OrchestratorDeployment
{
    private OrchestratorDeployment(Uri baseUrl, Uri tokenEndpoint, Uri organization, bool isStandalone)
    {
        BaseUrl = baseUrl;
        TokenEndpoint = tokenEndpoint;
        Organization = organization;
        IsStandalone = isStandalone;
    }

    /// <summary>Tenant URL ending in a slash, without odata.</summary>
    public Uri BaseUrl { get; }

    /// <summary>Client credentials endpoint for this authority and organization.</summary>
    public Uri TokenEndpoint { get; }

    /// <summary>Root of the services of the organization. A standalone installation has its own root here.</summary>
    internal Uri Organization { get; }

    internal bool IsStandalone { get; }

    /// <summary>Use Automation Cloud. Supply the regional authority for e.g. Public Sector.</summary>
    public static OrchestratorDeployment Cloud(string organization, string tenant, Uri? authority = null) =>
        Suite(authority ?? new Uri("https://cloud.uipath.com"), organization, tenant);

    /// <summary>Use the Automation Suite tenant under a trusted HTTPS authority.</summary>
    public static OrchestratorDeployment Suite(Uri authority, string organization, string tenant)
    {
        var root = Resource(authority);
        if (root.AbsolutePath != "/") throw new ArgumentException("Supply the authority without a path.");
        var organizationUrl = new Uri(root, Segment(organization) + "/");
        return new(new Uri(organizationUrl, Segment(tenant) + "/orchestrator_/"),
            new Uri(organizationUrl, "identity_/connect/token"), organizationUrl, isStandalone: false);
    }

    /// <summary>Use the standalone installation root, including its virtual directory if present.</summary>
    public static OrchestratorDeployment Standalone(Uri baseUrl)
    {
        var root = Resource(baseUrl);
        return new(root, new Uri(root, "identity/connect/token"), root, isStandalone: true);
    }

    /// <summary>
    /// The deployment behind the address of a tenant. An address that ends with /organization/tenant/orchestrator_ is
    /// Automation Cloud or Automation Suite. Any other one is a standalone installation.
    /// </summary>
    internal static OrchestratorDeployment FromAddress(string address)
    {
        var root = Resource(Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null!);
        var parts = root.Segments.Select(part => Uri.UnescapeDataString(part.TrimEnd('/'))).ToArray();
        return parts is [_, var organization, var tenant, "orchestrator_"]
            ? Suite(new Uri(root.GetLeftPart(UriPartial.Authority)), organization, tenant) : Standalone(root);
    }

    internal static Uri Resource(Uri url)
    {
        if (url is not { IsAbsoluteUri: true } || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            !url.IsWellFormedOriginalString())
            throw new ArgumentException("Supply an absolute HTTPS root without credentials, query or fragment.");
        return new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
    }

    private static string Segment(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Any(char.IsControl) ||
            name.Trim() != name || name.IndexOfAny(['/', '\\', '?', '#', '%']) >= 0)
            throw new ArgumentException("Supply a single organization or tenant name.");
        return Uri.EscapeDataString(name);
    }
}

/// <summary>Exactly one folder selector, applied to each request and each page.</summary>
public sealed class OrchestratorFolder
{
    private OrchestratorFolder(string header, string value)
    {
        Header = header;
        Value = value;
    }

    internal string Header { get; }
    internal string Value { get; }

    /// <summary>Select a folder by its numeric ID.</summary>
    public static OrchestratorFolder ById(long id) => id > 0
        ? new("X-UIPATH-OrganizationUnitId", id.ToString(CultureInfo.InvariantCulture))
        : throw new ArgumentOutOfRangeException(nameof(id));

    /// <summary>Select a folder by its stable key.</summary>
    public static OrchestratorFolder ByKey(Guid key) => key != Guid.Empty
        ? new("X-UIPATH-FolderKey", key.ToString("D"))
        : throw new ArgumentException("Supply a nonempty folder key.");

    /// <summary>Supply a plain folder path. Use encoded mode for non-ASCII names.</summary>
    public static OrchestratorFolder ByPath(string path, bool encoded = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Trim() != path || path.Any(char.IsControl) ||
            (!encoded && path.Any(c => c > 126)))
            throw new ArgumentException("Supply a folder path. Choose encoded mode for non-ASCII names.");
        return encoded
            ? new("X-UIPATH-FolderPath-Encoded", Convert.ToBase64String(Encoding.Unicode.GetBytes(path)))
            : new("X-UIPATH-FolderPath", path);
    }
}
