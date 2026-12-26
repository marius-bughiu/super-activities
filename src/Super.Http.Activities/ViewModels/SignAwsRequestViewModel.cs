using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SignAwsRequest"/>.</summary>
public sealed class SignAwsRequestViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SignAwsRequestViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SignAwsRequest.Method"/>
    public DesignInArgument<string> Method { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.Url"/>
    public DesignInArgument<string> Url { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.Region"/>
    public DesignInArgument<string> Region { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.Service"/>
    public DesignInArgument<string> Service { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.AccessKeyId"/>
    public DesignInArgument<string> AccessKeyId { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.SecretAccessKey"/>
    public DesignInArgument<SecureString> SecretAccessKey { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.SessionToken"/>
    public DesignInArgument<SecureString> SessionToken { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.Headers"/>
    public DesignInArgument<Dictionary<string, string>> Headers { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.BodyText"/>
    public DesignInArgument<string> BodyText { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.BodyBytes"/>
    public DesignInArgument<byte[]> BodyBytes { get; set; } = new();

    /// <inheritdoc cref="SignAwsRequest.SignedHeaders"/>
    public DesignOutArgument<Dictionary<string, string>> SignedHeaders { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(Method, 1, "Method", SignAwsRequest.MethodDescription, principal: true);
        HttpDesigner.Configure(Url, 2, "URL", SignAwsRequest.UrlDescription, principal: true);
        Url.IsRequired = true;
        HttpDesigner.Configure(Region, 3, "Region", SignAwsRequest.RegionDescription, principal: true);
        Region.IsRequired = true;
        HttpDesigner.Configure(Service, 4, "Service", SignAwsRequest.ServiceDescription, principal: true);
        Service.IsRequired = true;
        HttpDesigner.Configure(AccessKeyId, 5, "Access key ID", SignAwsRequest.AccessKeyIdDescription, principal: true);
        AccessKeyId.IsRequired = true;
        HttpDesigner.Configure(SecretAccessKey, 6, "Secret access key", SignAwsRequest.SecretAccessKeyDescription, principal: true);
        SecretAccessKey.IsRequired = true;
        HttpDesigner.Configure(SessionToken, 7, "Session token", SignAwsRequest.SessionTokenDescription);
        HttpDesigner.Configure(Headers, 8, "Headers", SignAwsRequest.HeadersDescription);
        HttpDesigner.Configure(BodyText, 9, "Body text", SignAwsRequest.BodyTextDescription);
        HttpDesigner.Configure(BodyBytes, 10, "Body bytes", SignAwsRequest.BodyBytesDescription);
        HttpDesigner.Configure(SignedHeaders, 11, "Signed headers", SignAwsRequest.SignedHeadersDescription, principal: true);
    }
}
