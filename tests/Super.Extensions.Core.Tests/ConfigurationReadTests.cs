using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

public sealed class ConfigurationReadTests
{
    [Fact]
    public async Task PagedFolderReadsEscapeThePrefixAndNeverSelectValues()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""{"@odata.count":2,"value":[{"Id":2,"Name":"Dev's#&Rate"}]}""");
        wire.Enqueue("""{"@odata.count":2,"value":[{"Id":3,"Name":"Dev's#&Ready"}]}""");
        using var client = wire.Bind();
        var rows = await client.AssetNamesAsync(Folder, "Dev's#&", default);
        Assert.Equal(["Dev's#&Rate", "Dev's#&Ready"], rows);
        Assert.Equal(2, wire.Sent.Count);
        Assert.All(wire.Sent, request =>
        {
            Assert.Equal("GET", request.Method);
            Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(request.Folders));
            Assert.Contains("$select=Id,Name&$filter=startswith%28Name%2C%27Dev%27%27s%23%26%27%29",
                request.Uri.AbsoluteUri);
        });
        Assert.Contains("$skip=1", wire.Sent.Last().Uri.Query);
    }

    [Fact]
    public async Task QueueCheckIsExactAndScopedToOneFolder()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""{"@odata.count":1,"value":[{"Id":2,"Name":"Team's Orders"}]}""");
        wire.Enqueue(Empty);
        using var client = wire.Bind();
        Assert.True(await client.QueueExistsAsync(Folder, "Team's Orders", default));
        Assert.False(await client.QueueExistsAsync(Folder, "Private", default));
        Assert.EndsWith("$filter=Name%20eq%20%27Team%27%27s%20Orders%27", wire.Sent.First().Uri.AbsoluteUri);
        Assert.All(wire.Sent, request =>
        {
            Assert.EndsWith("/odata/QueueDefinitions", request.Uri.AbsolutePath);
            Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(request.Folders));
        });
        await Assert.ThrowsAsync<ArgumentException>(() => client.QueueExistsAsync(Folder, "bad\nname", default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AssetNamesAsync(Folder, "", default));
    }

    [Theory]
    [InlineData(true, """{"@odata.count":1,"value":[{"Id":7,"Name":"Other"}]}""")]
    [InlineData(true, """{"@odata.count":2,"value":[{"Id":7,"Name":"Private"},{"Id":8,"Name":"Private"}]}""")]
    [InlineData(false, """{"@odata.count":1,"value":[{"Id":7,"Name":"Other"}]}""")]
    [InlineData(false, """{"@odata.count":1,"value":[{"Id":7,"Name":"Private"}]}""")]
    [InlineData(false, """{"@odata.count":257,"value":[{"Id":7,"Name":"Private.One"}]}""")]
    [InlineData(false, """{"@odata.count":2,"value":[{"Id":7,"Name":"Private.A"},{"Id":8,"Name":"Private.a"}]}""")]
    public async Task UnexpectedResultsFailWithoutLeakingNames(bool queue, string response)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(response);
        using var client = wire.Bind();
        var failure = await Assert.ThrowsAsync<OrchestratorException>(async () =>
        {
            if (queue) await client.QueueExistsAsync(Folder, "Private", default);
            else await client.AssetNamesAsync(Folder, "Private", default);
        });
        Assert.DoesNotContain("Private", failure.ToString());
    }
}
