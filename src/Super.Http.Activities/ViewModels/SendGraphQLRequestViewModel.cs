using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SendGraphQLRequest"/>.</summary>
public sealed class SendGraphQLRequestViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SendGraphQLRequestViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SendGraphQLRequest.Endpoint"/>
    public DesignInArgument<string> Endpoint { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.Query"/>
    public DesignInArgument<string> Query { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.OperationName"/>
    public DesignInArgument<string> OperationName { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.Variables"/>
    public DesignInArgument<Dictionary<string, object>> Variables { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.VariablesJson"/>
    public DesignInArgument<string> VariablesJson { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.AccessToken"/>
    public DesignInArgument<SecureString> AccessToken { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.Headers"/>
    public DesignInArgument<Dictionary<string, string>> Headers { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.TimeoutMs"/>
    public DesignInArgument<int> TimeoutMs { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.ConnectionPath"/>
    public DesignInArgument<string> ConnectionPath { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.MaxPages"/>
    public DesignInArgument<int> MaxPages { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.MaxItems"/>
    public DesignInArgument<int> MaxItems { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.DataJson"/>
    public DesignOutArgument<string> DataJson { get; set; } = new();

    /// <inheritdoc cref="SendGraphQLRequest.Truncated"/>
    public DesignOutArgument<bool> Truncated { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(Endpoint, 1, "Endpoint", SendGraphQLRequest.EndpointDescription, principal: true);
        Endpoint.IsRequired = true;
        HttpDesigner.Configure(Query, 2, "Query", SendGraphQLRequest.QueryDescription, principal: true);
        Query.IsRequired = true;
        HttpDesigner.Configure(OperationName, 3, "Operation name", SendGraphQLRequest.OperationNameDescription);
        HttpDesigner.Configure(Variables, 4, "Variables", SendGraphQLRequest.VariablesDescription, principal: true);
        HttpDesigner.Configure(VariablesJson, 5, "Variables JSON", SendGraphQLRequest.VariablesJsonDescription);
        HttpDesigner.Configure(AccessToken, 6, "Access token", SendGraphQLRequest.AccessTokenDescription);
        HttpDesigner.Configure(Headers, 7, "Headers", SendGraphQLRequest.HeadersDescription);
        HttpDesigner.Configure(TimeoutMs, 8, "Timeout in milliseconds", SendGraphQLRequest.TimeoutMsDescription);
        HttpDesigner.Configure(ConnectionPath, 9, "Connection path", SendGraphQLRequest.ConnectionPathDescription);
        HttpDesigner.Configure(MaxPages, 10, "Maximum pages", SendGraphQLRequest.MaxPagesDescription);
        HttpDesigner.Configure(MaxItems, 11, "Maximum items", SendGraphQLRequest.MaxItemsDescription);
        HttpDesigner.Configure(DataJson, 12, "Data JSON", SendGraphQLRequest.DataJsonDescription, principal: true);
        HttpDesigner.Configure(Truncated, 13, "Truncated", SendGraphQLRequest.TruncatedDescription);
    }
}
