using System.Net;
using System.Text;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Identity;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class IdentityTests
{
    private const string Pair = "InstrumentationKey=00000000-0000-0000-0000-000000000000";
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string Client = "22222222-2222-2222-2222-222222222222";

    [Fact]
    public void ConnectionStringModeRetainsCustomProxyWithoutReadingCredentials()
    {
        var settings = new AppInsightsSettings();
        const string connection = Pair + ";IngestionEndpoint=https://proxy.example/monitor/";
        Assert.Equal(connection, AppInsightsIdentity.NormalizeAudience(settings, connection));
        Assert.Null(AppInsightsIdentity.Create(settings, connection, _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Client)]
    public void ManagedIdentityAllowsSystemOrUserAssignedClient(string? client)
    {
        var settings = new AppInsightsSettings { Authentication = " ManagedIdentity ", ClientId = client };
        Assert.IsType<ManagedIdentityCredential>(AppInsightsIdentity.Create(settings, Pair));
    }

    [Fact]
    public async Task ServicePrincipalUsesTheSuppliedTransportForTokenRequests()
    {
        var settings = new AppInsightsSettings { Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client };
        var handler = new TokenEndpoint();
        using var transport = new HttpClientTransport(handler);
        var credential = AppInsightsIdentity.Create(settings, Pair, _ => "synthetic-secret", transport)!;
        using var timeout = new CancellationTokenSource(WorkflowTestHost.Timeout);
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://monitor.azure.com/.default"]), timeout.Token);

        Assert.Equal("synthetic-token", token.Token);
        Assert.Contains(handler.Requests, uri => uri.Host == "login.microsoftonline.com" &&
            uri.AbsolutePath == $"/{Tenant}/oauth2/v2.0/token");
    }

    // The Secrets section of docs/security/M.Super.AppInsights.Activities.md lists these variables.
    [Theory]
    [InlineData("ServicePrincipal", "AZURE_AUTHORITY_HOST", "https://login.example/", "login.microsoftonline.com")]
    [InlineData("ServicePrincipal", "AZURE_REGIONAL_AUTHORITY_NAME", "westeurope", "westeurope.login.microsoft.com")]
    [InlineData("ServicePrincipal", "MSAL_FORCE_REGION", "westeurope", "westeurope.login.microsoft.com")]
    [InlineData("ManagedIdentity", "AZURE_AUTHORITY_HOST", null, "login.microsoftonline.com")]
    [InlineData("ManagedIdentity", "AZURE_AUTHORITY_HOST", "https://login.example/", "login.example")]
    public async Task OnlyTheTokenOfAManagedIdentityCanLeaveMicrosoftsHosts(string mode, string variable, string? value,
        string host)
    {
        var file = Path.GetTempFileName();
        var variables = new Dictionary<string, string?> { [variable] = value };
        if (mode == "ManagedIdentity")
        {
            // With these two, the SDK signs in with the token in the file instead of asking the metadata address.
            variables["AZURE_FEDERATED_TOKEN_FILE"] = file;
            variables["AZURE_TENANT_ID"] = Tenant;
        }
        var previous = variables.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var handler = new TokenEndpoint();
        try
        {
            File.WriteAllText(file, "synthetic-federated-token");
            foreach (var (name, text) in variables) Environment.SetEnvironmentVariable(name, text);
            var settings = new AppInsightsSettings { Authentication = mode, TenantId = Tenant, ClientId = Client };
            using var transport = new HttpClientTransport(handler);
            var credential = AppInsightsIdentity.Create(settings, Pair, _ => "synthetic-secret", transport)!;
            using var timeout = new CancellationTokenSource(WorkflowTestHost.Timeout);
            await credential.GetTokenAsync(new TokenRequestContext(["https://monitor.azure.com/.default"]), timeout.Token);
        }
        finally
        {
            foreach (var (name, text) in previous) Environment.SetEnvironmentVariable(name, text);
            File.Delete(file);
        }

        var (uri, body) = Assert.Single(handler.Posts);
        Assert.Equal($"https://{host}/{Tenant}/oauth2/v2.0/token", uri.AbsoluteUri);
        Assert.Contains($"client_id={Client}", body);
        Assert.Contains(mode == "ManagedIdentity" ? "client_assertion=synthetic-federated-token" : "client_secret=synthetic-secret", body);
    }

    [Fact]
    public async Task TokenResponseReadTimesOutBeforeTheCallerCancels()
    {
        var settings = new AppInsightsSettings { Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client };
        using var body = new StalledTokenBody();
        using var transport = new AzureProfileTransport(new HttpClient(new TokenEndpoint { FirstBody = body })
        {
            Timeout = TimeSpan.FromMilliseconds(500)
        });
        var credential = AppInsightsIdentity.Create(settings, Pair, _ => "synthetic-secret", transport)!;
        using var caller = new CancellationTokenSource(WorkflowTestHost.Timeout);
        var request = credential.GetTokenAsync(new TokenRequestContext(["https://monitor.azure.com/.default"]),
            caller.Token).AsTask();
        try
        {
            await body.ReadCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(caller.IsCancellationRequested);
        }
        finally
        {
            // Stop the SDK's independent retry loop once the first read has timed out.
            await caller.CancelAsync();
            await Record.ExceptionAsync(() => request);
        }
    }

    private sealed class StalledTokenBody : MemoryStream
    {
        internal TaskCompletionSource ReadCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanSeek => false;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(WaitForCancellation(cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WaitForCancellation(cancellationToken);

        private async Task<int> WaitForCancellation(CancellationToken token)
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException)
            {
                ReadCanceled.TrySetResult();
                throw;
            }
            return 0;
        }
    }

    // Intercept the Azure.Identity pipeline itself, separately from ingestion.
    private sealed class TokenEndpoint : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];
        internal List<(Uri Uri, string Body)> Posts { get; } = [];
        internal Stream? FirstBody { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (request.Content != null)
                Posts.Add((request.RequestUri!, await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = Requests.Count == 1 && FirstBody != null ? new StreamContent(FirstBody) : new StringContent(
                    """{"access_token":"synthetic-token","token_type":"Bearer","expires_in":3600}""",
                    Encoding.UTF8, "application/json"),
            };
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(";IngestionEndpoint=https://eastus-8.in.applicationinsights.azure.com/", "")]
    [InlineData(";IngestionEndpoint=https://dc.services.visualstudio.com/;LiveEndpoint=https://rt.services.visualstudio.com/", "")]
    [InlineData(";IngestionEndpoint=https://dc.applicationinsights.microsoft.com/;LiveEndpoint=https://rt.applicationinsights.microsoft.com/", "")]
    [InlineData(";IngestionEndpoint=https://dc.applicationinsights.azure.com/", "")]
    [InlineData(";EndpointSuffix=applicationinsights.us", ";AADAudience=https://monitor.azure.us")]
    [InlineData(";EndpointSuffix=applicationinsights.azure.cn;Location=chinaeast2", ";AADAudience=https://monitor.azure.cn")]
    [InlineData(";IngestionEndpoint=https://usgovvirginia.in.applicationinsights.us/", ";AADAudience=https://monitor.azure.us")]
    [InlineData(";IngestionEndpoint=https://chinaeast2.in.applicationinsights.azure.cn/;LiveEndpoint=https://live.applicationinsights.azure.cn", ";AADAudience=https://monitor.azure.cn")]
    [InlineData(";EndpointSuffix=applicationinsights.us;AADAudience=https://monitor.azure.us/", "")]
    [InlineData(";ENDPOINTSUFFIX=APPLICATIONINSIGHTS.AZURE.CN;aadaudience=https://monitor.azure.cn", "")]
    [InlineData(";AADAudience=https://monitor.azure.com", "")]
    [InlineData(";LiveEndpoint=https://eastus.livediagnostics.monitor.azure.com/;AADAudience=https://monitor.azure.com/", "")]
    public void ServicePrincipalUsesTheResourceCloudAndPreservesExplicitAudience(string fields, string added)
    {
        var settings = new AppInsightsSettings { Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client };
        string normalized = AppInsightsIdentity.NormalizeAudience(settings, Pair + fields);
        Assert.Equal(Pair + fields + added, normalized);
        Assert.Equal(normalized, AppInsightsIdentity.NormalizeAudience(settings, normalized));

        // Construct a credential with a synthetic value. The SDK is never asked to acquire a token.
        var credential = AppInsightsIdentity.Create(settings, normalized, variable =>
        {
            Assert.Equal("SUPER_APPINSIGHTS_CLIENT_SECRET", variable);
            return Guid.NewGuid().ToString();
        });
        Assert.IsType<ClientSecretCredential>(credential);
    }

    [Theory]
    [InlineData("invalid-setting", Tenant, Client, "Authentication")]
    [InlineData("", Tenant, Client, "Authentication")]
    [InlineData("ServicePrincipal", "invalid-setting", Client, "Tenant ID")]
    [InlineData("ServicePrincipal", Tenant, null, "Client ID")]
    [InlineData("ManagedIdentity", null, "invalid-setting", "Client ID")]
    [InlineData("ManagedIdentity", null, "00000000-0000-0000-0000-000000000000", "Client ID")]
    public void InvalidModeOrIdentifiersFailBeforeReadingSecrets(string mode, string? tenant, string? client, string setting)
    {
        var settings = new AppInsightsSettings { Authentication = mode, TenantId = tenant, ClientId = client };
        var error = Assert.Throws<AppInsightsIdentityException>(() =>
            AppInsightsIdentity.Create(settings, Pair, _ => throw new InvalidOperationException()));
        Assert.Contains(setting, error.Message);
        Assert.DoesNotContain("invalid-setting", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void MissingSecretNamesTheRequiredEnvironmentVariable(string? missing)
    {
        var settings = new AppInsightsSettings { Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client };
        var error = Assert.Throws<AppInsightsIdentityException>(() => AppInsightsIdentity.Create(settings, Pair, _ => missing));
        Assert.Contains("SUPER_APPINSIGHTS_CLIENT_SECRET", error.Message);
        Assert.DoesNotContain(Client, error.Message);
        Assert.DoesNotContain(Tenant, error.Message);
    }

    [Theory]
    [InlineData("IngestionEndpoint=https://private.example/")]
    [InlineData("IngestionEndpoint=https://eastus.in.applicationinsights.azure.com.private.example/")]
    [InlineData("IngestionEndpoint=http://dc.applicationinsights.azure.com/")]
    [InlineData("IngestionEndpoint=https://dc.applicationinsights.azure.com:7443/")]
    [InlineData("IngestionEndpoint=https://dc.applicationinsights.azure.com/private")]
    [InlineData("EndpointSuffix=private.example")]
    [InlineData("EndpointSuffix=applicationinsights.us;IngestionEndpoint=https://dc.applicationinsights.azure.com/")]
    [InlineData("EndpointSuffix=applicationinsights.us;AADAudience=https://monitor.azure.com")]
    [InlineData("AADAudience=https://monitor.azure.com.private.example/")]
    [InlineData("LiveEndpoint=https://private.example/")]
    [InlineData("EndpointSuffix=applicationinsights.us;LiveEndpoint=https://rt.services.visualstudio.com/")]
    [InlineData("SnapshotEndpoint=https://snapshot.monitor.azure.cn/")]
    [InlineData("EndpointSuffix=applicationinsights.us;endpointsuffix=private.example")]
    public void RejectsUntrustedOrMismatchedDestinationsBeforeCreatingAnyCredential(string fields)
    {
        var settings = new AppInsightsSettings { Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client };
        var connection = Pair + ";" + fields;
        var error = Assert.Throws<AppInsightsIdentityException>(() => AppInsightsIdentity.NormalizeAudience(settings, connection));
        Assert.DoesNotContain("private", error.Message);
        Assert.DoesNotContain(Pair, error.Message);
        Assert.Throws<AppInsightsIdentityException>(() =>
            AppInsightsIdentity.Create(settings, connection, _ => throw new InvalidOperationException()));
    }
}
