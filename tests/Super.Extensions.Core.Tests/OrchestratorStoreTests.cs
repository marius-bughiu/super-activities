using System.Net;
using System.Text;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

/// <summary>Text assets for all Robots and files in storage buckets.</summary>
public sealed class OrchestratorStoreTests
{
    private const string Signature = "sig=signed-address-marker";
    private const string Bucket = """{"@odata.count":1,"value":[{"Id":12,"Name":"Jim's"}]}""";
    private static string Asset(string fields) => $$$"""{"@odata.count":1,"value":[{"Id":4,"Name":"Central",{{{fields}}}}]}""";
    private static string Link(string address, string rest = "") => $$"""{"Uri":"{{address}}","Verb":"GET"{{rest}}}""";

    [Fact]
    public async Task ReadsAGlobalTextAssetByItsName()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Asset(""" "ValueType":"Text","ValueScope":"Global","StringValue":"asset-marker" """));
        using var client = wire.Bind();
        Assert.Equal("asset-marker", (await client.GetTextAssetAsync(Folder, "Central")).Value);
        var get = Assert.Single(wire.Sent);
        Assert.Contains("odata/Assets?", get.Uri.AbsoluteUri);
        Assert.Contains("Name eq 'Central'", Uri.UnescapeDataString(get.Uri.Query));
        Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(get.Folders));
    }

    [Theory]
    [InlineData(""" "ValueType":"Text","ValueScope":"PerRobot","StringValue":"asset-marker" """)]
    [InlineData(""" "ValueType":"Credential","ValueScope":"Global","StringValue":"asset-marker" """)]
    [InlineData(""" "ValueType":"Text","ValueScope":"Global","StringValue":null """)]
    [InlineData(null)]
    public async Task RejectsEveryOtherAsset(string? fields)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(fields == null ? Empty : Asset(fields));
        using var client = wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => client.GetTextAssetAsync(Folder, "Central"));
        Assert.DoesNotContain("asset-marker", error.ToString());
    }

    [Fact]
    public async Task ReadsABucketFileFromItsStoreWithoutTheToken()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Bucket);
        wire.Enqueue(Link("https://store.example/x?" + Signature,
            ""","Headers":{"Keys":["x-ms-version","Authorization","Host"],"Values":["1","Bearer other","evil.example"]}"""));
        wire.Enqueue("contents");
        using var client = wire.Bind();
        Assert.Equal("contents", Encoding.UTF8.GetString(await client.ReadBucketFileAsync(Folder, "Jim's", "a b/c&d.json")));
        var sent = wire.Sent.ToArray();
        Assert.Contains("Name eq 'Jim''s'", Uri.UnescapeDataString(sent[0].Uri.Query));
        Assert.EndsWith("odata/Buckets(12)/UiPath.Server.Configuration.OData.GetReadUri?path=a%20b%2Fc%26d.json", sent[1].Uri.AbsoluteUri);
        Assert.Equal("https://store.example/x?" + Signature, sent[2].Uri.AbsoluteUri);
        Assert.Null(sent[2].Bearer);
        Assert.Empty(sent[2].Folders);
    }

    [Theory]
    [InlineData("https://cloud.uipath.com/acme/ops/orchestrator_/blob", true)]
    [InlineData("https://store.example/blob", false)]
    public async Task OnlyOrchestratorItselfGetsTheToken(string address, bool allowed)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Bucket);
        wire.Enqueue(Link(address, ""","RequiresAuth":true"""));
        wire.Enqueue("contents");
        using var client = wire.Bind();
        var read = client.ReadBucketFileAsync(Folder, "Jim's", "file");
        if (allowed)
        {
            await read;
            Assert.Equal("Bearer " + Personal, wire.Sent.Last().Bearer);
            return;
        }
        await Assert.ThrowsAsync<OrchestratorException>(() => read);
        Assert.Equal(2, wire.Sent.Count);
    }

    [Theory]
    [InlineData("http://store.example/x?" + Signature, "")]
    [InlineData("https://user:word@store.example/x?" + Signature, "")]
    [InlineData("/relative?" + Signature, "")]
    [InlineData("https://store.example/x?" + Signature, ""","Verb":"PUT" """)]
    [InlineData("https://store.example/x?" + Signature, ""","Headers":{"Keys":"a"}""")]
    public async Task AnUnexpectedAddressIsNeverRequestedOrRepeated(string address, string rest)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Bucket);
        wire.Enqueue(Link(address, rest));
        using var client = wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file"));
        Assert.DoesNotContain("signed-address-marker", error.ToString());
        Assert.Equal(2, wire.Sent.Count);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(302)]
    [InlineData(0)]
    public async Task AFailedDownloadNamesOnlyTheStatus(int status)
    {
        using var wire = new OrchestratorFixture();
        wire.Reply = (request, _) => status == 0 && request.Uri.Host == "store.example"
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException(request.Uri.AbsoluteUri))
            : Task.FromResult(request.Uri.Host == "store.example" ? Json(Signature, status)
                : Json(request.Uri.AbsoluteUri.Contains("GetReadUri") ? Link("https://store.example/x?" + Signature) : Bucket));
        using var client = wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file"));
        Assert.Equal(status == 0 ? null : (HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("signed-address-marker", error.ToString());
        Assert.Equal(3, wire.Sent.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCallersLimitAppliesWithAndWithoutALength(bool declared)
    {
        using var wire = new OrchestratorFixture();
        for (int limit = 7; limit <= 8; limit++)
        {
            wire.Enqueue(Bucket);
            wire.Enqueue(Link("https://store.example/x"));
            var file = Json("contents");
            if (!declared) file.Content = new StreamContent(new Endless(8));
            wire.Responses.Enqueue(file);
        }
        using var client = wire.Bind();
        Assert.Contains("larger", (await Assert.ThrowsAsync<OrchestratorException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file", 7))).Message);
        Assert.Equal(8, (await client.ReadBucketFileAsync(Folder, "Jim's", "file", 8)).Length);
    }

    [Fact]
    public async Task MissingBucketsInvalidInputAndCancellation()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Empty);
        using var client = wire.Bind();
        Assert.Contains("bucket", (await Assert.ThrowsAsync<OrchestratorException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file"))).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReadBucketFileAsync(Folder, "Jim's", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "a\nb"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file", 0));
        Assert.Single(wire.Sent);
        using var stop = new CancellationTokenSource();
        wire.Reply = async (request, token) =>
        {
            if (request.Uri.Host != "store.example")
                return Json(request.Uri.AbsoluteUri.Contains("GetReadUri") ? Link("https://store.example/x") : Bucket);
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadBucketFileAsync(Folder, "Jim's", "file", cancellationToken: stop.Token));
    }

    // A body whose length nobody knows.
    private sealed class Endless(int length) : MemoryStream(new byte[length])
    {
        public override bool CanSeek => false;
    }
}
