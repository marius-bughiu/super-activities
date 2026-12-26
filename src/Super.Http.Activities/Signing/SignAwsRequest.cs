using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Creates the headers that sign an HTTP request to AWS with Signature Version 4.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Creates the headers that sign an HTTP request to AWS with Signature Version 4.")]
public sealed partial class SignAwsRequest : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Sign AWS Request";

    /// <summary>Creates a Sign AWS Request activity.</summary>
    public SignAwsRequest() => DisplayName = DefaultDisplayName;

    internal const string MethodDescription = "HTTP method of the request in capital letters. Defaults to GET.";

    /// <summary>HTTP method of the request in capital letters. Defaults to GET.</summary>
    [Description(MethodDescription)]
    public InArgument<string>? Method { get; set; } = new("GET");

    internal const string UrlDescription = "Complete HTTPS address with the query. Send the request to exactly this address.";

    /// <summary>Complete HTTPS address with the query. Send the request to exactly this address.</summary>
    [RequiredArgument]
    [Description(UrlDescription)]
    public InArgument<string> Url { get; set; } = new();

    internal const string RegionDescription = "AWS Region of the endpoint, such as eu-central-1.";

    /// <summary>AWS Region of the endpoint, such as eu-central-1.</summary>
    [RequiredArgument]
    [Description(RegionDescription)]
    public InArgument<string> Region { get; set; } = new();

    internal const string ServiceDescription = "Name of the service in signatures, such as execute-api, s3 or lambda.";

    /// <summary>Name of the service in signatures, such as execute-api, s3 or lambda.</summary>
    [RequiredArgument]
    [Description(ServiceDescription)]
    public InArgument<string> Service { get; set; } = new();

    internal const string AccessKeyIdDescription = "Access key ID that belongs to the secret access key.";

    /// <summary>Access key ID that belongs to the secret access key.</summary>
    [RequiredArgument]
    [Description(AccessKeyIdDescription)]
    public InArgument<string> AccessKeyId { get; set; } = new();

    internal const string SecretAccessKeyDescription = "Secret access key. Retrieve it from a credential store.";

    /// <summary>Secret access key. Retrieve it from a credential store.</summary>
    [RequiredArgument]
    [Description(SecretAccessKeyDescription)]
    public InArgument<SecureString> SecretAccessKey { get; set; } = new();

    internal const string SessionTokenDescription = "Session token of temporary credentials.";

    /// <summary>Session token of temporary credentials.</summary>
    [Description(SessionTokenDescription)]
    public InArgument<SecureString>? SessionToken { get; set; } = new();

    internal const string HeadersDescription = "Headers to sign. The request must send them unchanged, so leave out headers that the client can change.";

    /// <summary>Headers to sign. The request must send them unchanged, so leave out headers that the client can change.</summary>
    [Description(HeadersDescription)]
    public InArgument<Dictionary<string, string>>? Headers { get; set; } = new();

    internal const string BodyTextDescription = "Exact text of the request body. It is signed as UTF-8. Leave both body fields empty for a request without a body.";

    /// <summary>Exact text of the request body. It is signed as UTF-8. Leave both body fields empty for a request without a body.</summary>
    [Description(BodyTextDescription)]
    public InArgument<string>? BodyText { get; set; } = new();

    internal const string BodyBytesDescription = "Exact bytes of the request body. Use this or the body text.";

    /// <summary>Exact bytes of the request body. Use this or the body text.</summary>
    [Description(BodyBytesDescription)]
    public InArgument<byte[]>? BodyBytes { get; set; } = new();

    internal const string SignedHeadersDescription = "The given headers together with the new ones. Pass all of them to the request within five minutes.";

    /// <summary>The given headers together with the new ones. Pass all of them to the request within five minutes.</summary>
    [Description(SignedHeadersDescription)]
    public OutArgument<Dictionary<string, string>>? SignedHeaders { get; set; } = new();
}
