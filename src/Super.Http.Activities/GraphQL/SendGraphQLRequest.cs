using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Sends a GraphQL operation over HTTPS and returns JSON, optionally collecting nodes from a Relay connection.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Sends a GraphQL operation over HTTPS and returns JSON, optionally collecting nodes from a Relay connection.")]
public sealed partial class SendGraphQLRequest : AsyncCodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Send GraphQL Request";

    /// <summary>Creates a Send GraphQL Request activity.</summary>
    public SendGraphQLRequest() => DisplayName = DefaultDisplayName;

    internal const string EndpointDescription = "Trusted HTTPS address of the GraphQL service, without a query string, user information or fragment.";

    /// <summary>Trusted HTTPS address of the GraphQL service, without a query string, user information or fragment.</summary>
    [RequiredArgument]
    [Description(EndpointDescription)]
    public InArgument<string> Endpoint { get; set; } = new();

    internal const string QueryDescription = "GraphQL document as text. Use variables for values that change between requests.";

    /// <summary>GraphQL document as text. Use variables for values that change between requests.</summary>
    [RequiredArgument]
    [Description(QueryDescription)]
    public InArgument<string> Query { get; set; } = new();

    internal const string OperationNameDescription = "Name of the operation to run when the document contains several operations.";

    /// <summary>Name of the operation to run when the document contains several operations.</summary>
    [Description(OperationNameDescription)]
    public InArgument<string>? OperationName { get; set; } = new();

    internal const string VariablesDescription = "Variable names without the dollar sign and their JSON-compatible values. Use this or Variables JSON.";

    /// <summary>Variable names without the dollar sign and their JSON-compatible values. Use this or Variables JSON.</summary>
    [Description(VariablesDescription)]
    public InArgument<Dictionary<string, object>>? Variables { get; set; } = new();

    internal const string VariablesJsonDescription = "A JSON object of variable names and values. Leave empty when using Variables.";

    /// <summary>A JSON object of variable names and values. Leave empty when using Variables.</summary>
    [Description(VariablesJsonDescription)]
    public InArgument<string>? VariablesJson { get; set; } = new();

    internal const string AccessTokenDescription = "Bearer token from Get OAuth Token or a credential store, without the Bearer prefix. Omit the Authorization header when set.";

    /// <summary>Bearer token from Get OAuth Token or a credential store, without the Bearer prefix. Omit the Authorization header when set.</summary>
    [Description(AccessTokenDescription)]
    public InArgument<SecureString>? AccessToken { get; set; } = new();

    internal const string HeadersDescription = "Additional HTTP request headers. Leave routing, connection and content headers to the activity.";

    /// <summary>Additional HTTP request headers. Leave routing, connection and content headers to the activity.</summary>
    [Description(HeadersDescription)]
    public InArgument<Dictionary<string, string>>? Headers { get; set; } = new();

    internal const string TimeoutMsDescription = "Time limit per page, including the response body, from 1 to 600000 ms. Leave empty to use the outbound HTTP request timeout.";

    /// <summary>Time limit per page, including the response body, from 1 to 600000 ms. Leave empty to use the outbound HTTP request timeout.</summary>
    [Description(TimeoutMsDescription)]
    public InArgument<int>? TimeoutMs { get; set; } = new();

    internal const string ConnectionPathDescription = "To collect nodes, enter dot-separated GraphQL field names or aliases under data, such as viewer.orders. Select nodes and pageInfo and use $after for the cursor. Leave empty for a single request.";

    /// <summary>To collect nodes, enter dot-separated GraphQL field names or aliases under data, such as viewer.orders. Select nodes and pageInfo and use $after for the cursor. Leave empty for a single request.</summary>
    [Description(ConnectionPathDescription)]
    public InArgument<string>? ConnectionPath { get; set; } = new();

    internal const string MaxPagesDescription = "Stop after this many pages when collecting nodes. Choose 1 to 100. Defaults to 10.";

    /// <summary>Stop after this many pages when collecting nodes. Choose 1 to 100. Defaults to 10.</summary>
    [Description(MaxPagesDescription)]
    public InArgument<int>? MaxPages { get; set; } = new(10);

    internal const string MaxItemsDescription = "Return at most this many nodes across all pages. Choose 1 to 100000. Defaults to 1000.";

    /// <summary>Return at most this many nodes across all pages. Choose 1 to 100000. Defaults to 1000.</summary>
    [Description(MaxItemsDescription)]
    public InArgument<int>? MaxItems { get; set; } = new(1000);

    internal const string DataJsonDescription = "The data value as JSON, or an array of nodes when a connection path is set.";

    /// <summary>The data value as JSON, or an array of nodes when a connection path is set.</summary>
    [Description(DataJsonDescription)]
    public OutArgument<string>? DataJson { get; set; } = new();

    internal const string TruncatedDescription = "True if a page or item limit left more nodes or pages to read.";

    /// <summary>True if a page or item limit left more nodes or pages to read.</summary>
    [Description(TruncatedDescription)]
    public OutArgument<bool>? Truncated { get; set; } = new();
}
