using System.Activities.DesignViewModels;
using System.Activities;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="McpClientScope"/>.</summary>
public sealed class McpClientScopeViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public McpClientScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="McpClientScope.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Transport"/>
    public DesignProperty<McpServerTransport> Transport { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Command"/>
    public DesignInArgument<string> Command { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Arguments"/>
    public DesignInArgument<string[]> Arguments { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Url"/>
    public DesignInArgument<string> Url { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.EnvironmentVariables"/>
    public DesignInArgument<Dictionary<string, string>> EnvironmentVariables { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.SecretVariables"/>
    public DesignInArgument<Dictionary<string, SecureString>> SecretVariables { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.WorkingFolder"/>
    public DesignInArgument<string> WorkingFolder { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.AllowUnpinnedPackage"/>
    public DesignProperty<bool> AllowUnpinnedPackage { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Headers"/>
    public DesignInArgument<Dictionary<string, string>> Headers { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.SecretHeaders"/>
    public DesignInArgument<Dictionary<string, SecureString>> SecretHeaders { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.BearerToken"/>
    public DesignInArgument<SecureString> BearerToken { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.TokenEndpoint"/>
    public DesignInArgument<string> TokenEndpoint { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.ClientId"/>
    public DesignInArgument<string> ClientId { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.ClientSecret"/>
    public DesignInArgument<SecureString> ClientSecret { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.Scopes"/>
    public DesignInArgument<string> Scopes { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.ProtocolVersion"/>
    public DesignProperty<McpProtocolVersion> ProtocolVersion { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.ConnectTimeout"/>
    public DesignInArgument<TimeSpan> ConnectTimeout { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.RequestTimeout"/>
    public DesignInArgument<TimeSpan> RequestTimeout { get; set; } = new();
    /// <inheritdoc cref="McpClientScope.ServerName"/>
    public DesignInArgument<string> ServerName { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Body, 0, "Body", McpClientScope.BodyDescription, principal: true);
        Configure(Transport, 1, "Transport", McpClientScope.TransportDescription, principal: true);
        Configure(Command, 2, "Command", McpClientScope.CommandDescription, principal: true);
        Configure(Arguments, 3, "Arguments", McpClientScope.ArgumentsDescription, principal: true);
        Configure(Url, 4, "URL", McpClientScope.UrlDescription, principal: true);
        Configure(EnvironmentVariables, 5, "Environment variables", McpClientScope.EnvironmentVariablesDescription);
        Configure(SecretVariables, 6, "Secret environment variables", McpClientScope.SecretVariablesDescription);
        Configure(WorkingFolder, 7, "Working folder", McpClientScope.WorkingFolderDescription);
        Configure(AllowUnpinnedPackage, 8, "Allow unpinned package", McpClientScope.AllowUnpinnedPackageDescription);
        Configure(Headers, 9, "Headers", McpClientScope.HeadersDescription);
        Configure(SecretHeaders, 10, "Secret headers", McpClientScope.SecretHeadersDescription);
        Configure(BearerToken, 11, "Bearer token", McpClientScope.BearerTokenDescription);
        Configure(TokenEndpoint, 12, "Token endpoint", McpClientScope.TokenEndpointDescription);
        Configure(ClientId, 13, "Client ID", McpClientScope.ClientIdDescription);
        Configure(ClientSecret, 14, "Client secret", McpClientScope.ClientSecretDescription);
        Configure(Scopes, 15, "OAuth scopes", McpClientScope.ScopesDescription);
        Configure(ProtocolVersion, 16, "Protocol version", McpClientScope.ProtocolVersionDescription);
        Configure(ConnectTimeout, 17, "Connect timeout", McpClientScope.ConnectTimeoutDescription);
        Configure(RequestTimeout, 18, "Request timeout", McpClientScope.RequestTimeoutDescription);
        Configure(ServerName, 19, "Server name", McpClientScope.ServerNameDescription);
        Body.IsRequired = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        Choose(Transport, static value => value == McpServerTransport.Stdio ? "Stdio" : "Streamable HTTP");
        Choose(ProtocolVersion, static value => value switch
        {
            McpProtocolVersion.V2026_07_28 => "2026-07-28",
            McpProtocolVersion.V2025_11_25 => "2025-11-25",
            _ => "Automatic"
        });
    }
}
