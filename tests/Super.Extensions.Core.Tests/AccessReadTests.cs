using System.Net;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

public sealed class AccessReadTests
{
    private static readonly FolderEntry Finance = new(71, "Finance/Invoices");

    [Fact]
    public async Task TheFolderListNeedsNoFolderAndFollowsEveryPage()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""{"@odata.count":2,"value":[{"Id":3,"FullyQualifiedName":"Finance"}]}""");
        wire.Enqueue("""{"@odata.count":2,"value":[{"Id":71,"FullyQualifiedName":"Finance/Invoices"}]}""");
        using var client = wire.Bind();
        Assert.Equal([new(3, "Finance"), Finance], await client.FoldersAsync(default));
        Assert.All(wire.Sent, request =>
        {
            Assert.Equal("GET", request.Method);
            Assert.Empty(request.Folders);
            Assert.EndsWith("/odata/Folders", request.Uri.AbsolutePath);
            Assert.EndsWith("$select=Id,FullyQualifiedName", request.Uri.AbsoluteUri);
        });
        Assert.Contains("$skip=1&", wire.Sent.Last().Uri.Query);
    }

    [Fact]
    public async Task AccountsComeWithTheirInheritedRoles()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""
            {"@odata.count":1,"value":[{"Id":9,"UserEntity":{"Id":5,"UserName":"invoice-robot","Type":"DirectoryRobot"},
            "Roles":[{"Id":1,"Name":"Automation User"},{"Id":2,"Name":"Auditor"}]}]}
            """);
        using var client = wire.Bind();
        var account = Assert.Single(await client.FolderAccountsAsync(Finance, default));
        Assert.Equal((5, "invoice-robot", "DirectoryRobot"), (account.Id, account.Name, account.Type));
        Assert.Equal(["Automation User", "Auditor"], account.Roles);
        var request = Assert.Single(wire.Sent);
        Assert.EndsWith("/odata/Folders/UiPath.Server.Configuration.OData.GetUsersForFolder(key=71,includeInherited=true)", request.Uri.AbsolutePath);
        Assert.EndsWith("$expand=UserEntity,Roles", request.Uri.AbsoluteUri);
        Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(request.Folders));
    }

    [Fact]
    public async Task AssetReadsNeverAskForAValue()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""
            {"@odata.count":4,"value":[
            {"Id":1,"Name":"Portal","ValueType":"Credential","ValueScope":"Global","HasDefaultValue":true},
            {"Id":2,"Name":"Own","ValueType":"Credential","ValueScope":"PerRobot","HasDefaultValue":false},
            {"Id":3,"Name":"Shared","ValueType":"Text","ValueScope":"PerRobot","HasDefaultValue":true},
            {"Id":4,"Name":"Old"}]}
            """);
        wire.Enqueue("""{"@odata.count":1,"value":[{"Id":2,"UserValues":[{"UserId":5},{"UserId":6}]}]}""");
        using var client = wire.Bind();
        var assets = await client.FolderAssetsAsync(Finance, default);
        Assert.Equal([new(1, "Portal", "Credential", false), new(2, "Own", "Credential", true), new(3, "Shared", "Text", false), new(4, "Old", null, false)], assets);
        var accounts = await client.AssetAccountsAsync(Finance, default);
        Assert.Equal([5, 6], Assert.Single(accounts).Value);
        Assert.EndsWith("$select=Id,Name,ValueType,ValueScope,HasDefaultValue", wire.Sent.First().Uri.AbsoluteUri);
        Assert.EndsWith("$select=Id&$expand=UserValues($select=UserId)&$filter=ValueScope%20eq%20%27PerRobot%27", wire.Sent.Last().Uri.AbsoluteUri);
        Assert.All(wire.Sent, request => Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(request.Folders)));
    }

    [Theory]
    [InlineData("""{"@odata.count":2,"value":[{"Id":3,"FullyQualifiedName":"Private"},{"Id":3,"FullyQualifiedName":"Private"}]}""", 200)]
    [InlineData("""{"@odata.count":1,"value":[{"Id":3,"FullyQualifiedName":""}]}""", 200)]
    [InlineData("""{"@odata.count":1,"value":[{"Id":0,"FullyQualifiedName":"Private"}]}""", 200)]
    [InlineData("""{"@odata.count":2,"value":[]}""", 200)]
    [InlineData("Private", 403)]
    public async Task AnUnclearAnswerIsAnErrorWithoutItsText(string body, int status)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(body, status);
        using var client = wire.Bind();
        var failure = await Assert.ThrowsAsync<OrchestratorException>(() => client.FoldersAsync(default));
        Assert.DoesNotContain("Private", failure.ToString());
        if (status == 403) Assert.Equal(HttpStatusCode.Forbidden, failure.StatusCode);
    }

    [Fact]
    public async Task ReadsWaitForTheRateLimitAndStopWhenCancelled()
    {
        using var wire = new OrchestratorFixture();
        wire.RateLimit("2");
        wire.Enqueue(Empty);
        using var client = wire.Bind();
        Assert.Empty(await client.FolderAccountsAsync(Finance, default));
        Assert.True(Assert.Single(wire.Waits) >= TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.FolderAssetsAsync(Finance, new(true)));
    }
}
