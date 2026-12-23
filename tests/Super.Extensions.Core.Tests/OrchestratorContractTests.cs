using System.Net;
using System.Text;
using System.Text.Json;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

public sealed class OrchestratorContractTests
{
    [Fact]
    public void DeploymentRootsAreTenantSpecificAndDoNotLoadTheHost()
    {
        // Coverlet injects a reference to the .NET Standard facade.
        Assert.All(typeof(OrchestratorClient).Assembly.GetReferencedAssemblies(), reference =>
            Assert.True(reference.Name is "netstandard" or "Super.Extensions.Abstractions" ||
                reference.Name!.StartsWith("System.", StringComparison.Ordinal) &&
                !reference.Name.StartsWith("System.Activities", StringComparison.Ordinal), reference.Name));
        Assert.Equal("https://cloud.uipath.com/acme/ops/orchestrator_/", Deployment.BaseUrl.AbsoluteUri);
        Assert.Equal("https://cloud.uipath.com/acme/identity_/connect/token", Deployment.TokenEndpoint.AbsoluteUri);
        var gov = OrchestratorDeployment.Cloud("agency", "east", new Uri("https://govcloud.uipath.us/"));
        Assert.Equal("https://govcloud.uipath.us/agency/east/orchestrator_/", gov.BaseUrl.AbsoluteUri);
        var suite = OrchestratorDeployment.Suite(new Uri("https://suite.example:1443"), "one", "test lab");
        Assert.Equal("https://suite.example:1443/one/test%20lab/orchestrator_/", suite.BaseUrl.AbsoluteUri);
        Assert.Equal("https://suite.example:1443/one/identity_/connect/token", suite.TokenEndpoint.AbsoluteUri);
        var standalone = OrchestratorDeployment.Standalone(new Uri("https://orch.example"));
        Assert.Equal("https://orch.example/", standalone.BaseUrl.AbsoluteUri);
        Assert.Equal("https://orch.example/identity/connect/token", standalone.TokenEndpoint.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://orch.example")]
    [InlineData("https://x:y@orch.example")]
    [InlineData("https://orch.example/?a=1")]
    [InlineData("https://orch.example/#x")]
    [InlineData("local")]
    public void RejectsUnusableDestinationsBeforeReadingCredentials(string endpoint)
    {
        Assert.Throws<ArgumentException>(() =>
            OrchestratorDeployment.Standalone(new Uri(endpoint, UriKind.RelativeOrAbsolute)));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("%2f")]
    [InlineData("a?b")]
    [InlineData(" org")]
    [InlineData("")]
    [InlineData("a\tb")]
    public void OrganizationAndTenantAreSingleNames(string name)
    {
        Assert.Throws<ArgumentException>(() => OrchestratorDeployment.Cloud("org", name));
        Assert.Throws<ArgumentException>(() => OrchestratorDeployment.Cloud(name, "tenant"));
        Assert.Throws<ArgumentException>(() =>
            OrchestratorDeployment.Suite(new Uri("https://orch.example/somewhere"), "org", "tenant"));
    }

    [Theory]
    [InlineData("cloud", 125161)]
    [InlineData("standalone", 24681)]
    public async Task ReplaysDocumentedJobShapesWithoutFollowingRemoteLinks(string profile, int first)
    {
        var tenant = profile == "cloud" ? Deployment :
            OrchestratorDeployment.Standalone(new Uri("https://orch.example/robot/"));
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""{"access_token":"sample","expires_in":3600,"token_type":"Bearer"}""");
        foreach (var page in new[] { 1, 2 })
        {
            var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Contracts", $"{profile}-{page}.json"));
            wire.Enqueue(json.Replace("\"value\":", """ "@odata.nextLink":"https://unused.example/","value":"""));
        }
        using var client = wire.Bind("OR.Default", tenant: tenant);
        var list = await client.ListJobsAsync(Folder, 3);
        Assert.Equal(3, list.Count);
        Assert.Equal([first, first + 1L, first + 2L], list.Jobs.Select(job => job.Id));
        Assert.Equal(["Successful", "Running", "Pending"], list.Jobs.Select(job => job.State));
        Assert.Equal(Guid.Parse("6bc22550-4ec9-489b-a7be-f3dd4b26a4f0"), list.Jobs[0].Key);
        Assert.Equal(3, wire.Sent.Count);
        var post = wire.Sent.First();
        Assert.Equal("POST", post.Method);
        Assert.Equal(tenant.TokenEndpoint, post.Uri);
        Assert.Null(post.Bearer);
        Assert.Empty(post.Folders);
        Assert.Contains("grant_type=client_credentials", post.Content);
        Assert.Contains("client_id=app", post.Content);
        Assert.Contains("client_secret=" + WebUtility.UrlEncode(Secret), post.Content);
        Assert.Contains("scope=OR.Default", post.Content);
        foreach (var (req, offset) in wire.Sent.Skip(1).Zip(new[] { 0, 2 }))
        {
            Assert.Equal("GET", req.Method);
            Assert.Equal(tenant.BaseUrl.AbsoluteUri + $"odata/Jobs?$top=3&$skip={offset}&$count=true&$orderby=Id%20asc&$select=Id,Key,State",
                req.Uri.AbsoluteUri);
            Assert.Equal("Bearer sample", req.Bearer);
            Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(req.Folders));
        }
    }

    [Fact]
    public async Task FolderHeadersStayOnTheRequest()
    {
        using var wire = new OrchestratorFixture();
        using var client = wire.Bind();
        var key = Guid.NewGuid();
        foreach (var folder in new[] { OrchestratorFolder.ByKey(key), OrchestratorFolder.ByPath("Lab/A"),
            OrchestratorFolder.ByPath("Lab/注文", true), Folder })
        {
            wire.Enqueue(Empty);
            var result = await client.ListJobsAsync(folder);
            Assert.Empty(result.Jobs);
            Assert.Equal(0, result.Count);
        }
        Assert.Equal(["X-UIPATH-FolderKey=" + key, "X-UIPATH-FolderPath=Lab/A",
            "X-UIPATH-FolderPath-Encoded=" + Convert.ToBase64String(Encoding.Unicode.GetBytes("Lab/注文")),
            "X-UIPATH-OrganizationUnitId=71"], wire.Sent.Select(r => Assert.Single(r.Folders)));
        Assert.All(wire.Sent, r => Assert.Equal("Bearer " + Personal, r.Bearer));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrchestratorFolder.ById(0));
        Assert.Throws<ArgumentException>(() => OrchestratorFolder.ByKey(default));
        Assert.Throws<ArgumentException>(() => OrchestratorFolder.ByPath("注文"));
        Assert.Throws<ArgumentException>(() => OrchestratorFolder.ByPath("header\r\nx:y", true));
        Assert.Throws<ArgumentException>(() => OrchestratorFolder.ByPath("  "));
    }

    [Fact]
    public async Task RejectsInvalidInputBeforeSending()
    {
        using var wire = new OrchestratorFixture();
        using var client = wire.Bind();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListJobsAsync(Folder, 101));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListJobsAsync(Folder, 0));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ListJobsAsync(null!));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetRobotAssetAsync(Folder, -1, "name"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetRobotAssetAsync(Folder, 3, "a\nb"));
        client.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ListJobsAsync(Folder));
        Assert.Empty(wire.Sent);
    }

    private const string Item = """{"Id":1,"Key":"6908dc70-51ac-48e8-90c9-30fe24a4e7e8","State":"Running"}""";
    private const string Two = """{"@odata.count":2,"value":[""" + Item + "]}";

    [Theory]
    [InlineData(Two, Two)] // repeated page
    [InlineData(Two, Empty)] // count changed
    [InlineData(Two, """{"@odata.count":2,"value":[]}""")]
    [InlineData("""{"@odata.count":0,"value":[""" + Item + "]}")]
    [InlineData("""{"@odata.count":2,"value":[""" + Item + "," + Item + "]}")]
    [InlineData("""{"@odata.count":1,"value":[{}]}""")]
    [InlineData("""{"@odata.count":-1,"value":[]}""")]
    [InlineData("""{"value":[]}""")]
    [InlineData("invalid")]
    public async Task BadOrInconsistentPagesFailWithoutReturningPartialData(string first, string? next = null)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(first);
        if (next != null) wire.Enqueue(next);
        using var client = wire.Bind();
        await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder, 1));
        Assert.Equal(next == null ? 1 : 2, wire.Sent.Count);
    }

    [Fact]
    public async Task UnknownJobStatesDoNotEchoArbitraryServerContent()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Two.Replace("count\":2", "count\":1").Replace("Running", Personal));
        using var client = wire.Bind();
        Assert.Equal("Unknown", Assert.Single((await client.ListJobsAsync(Folder)).Jobs).State);
    }

    [Theory]
    [InlineData("Text", "\"StringValue\":\"asset-marker\"", "asset-marker")]
    [InlineData("Bool", "\"BoolValue\":true", "true")]
    [InlineData("Bool", "\"BoolValue\":false", "false")]
    [InlineData("Integer", "\"IntValue\":-78", "-78")]
    public async Task EscapesODataAndReturnsOnlyTypedAssetValues(string type, string field, string expected)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue($$"""{"Name":"Jim's ?#&","ValueType":"{{type}}",{{field}}}""");
        using var client = wire.Bind();
        var asset = await client.GetRobotAssetAsync(Folder, 193, "Jim's ?#&");
        Assert.Equal(expected, asset.Value);
        Assert.Equal("{}", JsonSerializer.Serialize(asset));
        Assert.DoesNotContain("asset-marker", asset.ToString());
        var get = Assert.Single(wire.Sent);
        Assert.EndsWith("odata/Assets/UiPath.Server.Configuration.OData.GetRobotAssetByRobotId(" +
            "robotId=193,assetName='Jim%27%27s%20%3F%23%26')", get.Uri.AbsoluteUri);
        Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(get.Folders));
    }

    [Theory]
    [InlineData("""{"Name":"Other","ValueType":"Text","StringValue":"fixture"}""")]
    [InlineData("""{"Name":"Test","ValueType":"Credential","CredentialUsername":"fixture"}""")]
    [InlineData("""{"Name":"Test","ValueType":"Text","StringValue":null}""")]
    [InlineData("""{"Name":"Test","ValueType":"Integer","IntValue":"fixture"}""")]
    public async Task RejectsCredentialsAndUnmatchedOrMalformedAssets(string json)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(json);
        using var client = wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => client.GetRobotAssetAsync(Folder, 1, "Test"));
        Assert.DoesNotContain("fixture", error.ToString());
    }
}
