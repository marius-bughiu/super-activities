using System.Text.Json;
using Super.Extensions;
using Xunit;

namespace Super.Siem.Activities.Tests;

public sealed class PinnedActivityTests
{
    // tools/siem reads the same file and checks each type in the pinned UiPath archives.
    [Fact]
    public void EveryDefaultClassificationNamesATypeInAPinnedPackage()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(SecurityTestData.Root, "packages.json")));
        var pinned = manifest.RootElement.EnumerateArray()
            .SelectMany(item => item.GetProperty("types"u8).EnumerateObject())
            .ToLookup(type => type.Name, type => type.Value.GetString(), StringComparer.Ordinal);

        Assert.All(pinned, type => Assert.All(type, kind => Assert.Equal(kind, SecurityActivityMap.Default.Classify(type.Key))));
        Assert.All(SecurityActivityMap.Defaults, type => Assert.Contains(type.Value, pinned[type.Key]));
        // Steps of a connector all share this type. Only a rule can say what one of them does.
        Assert.Equal([null], pinned["UiPath.IntegrationService.Activities.Runtime.Activities.ConnectorActivity"]);
    }

    [Theory]
    [InlineData("UiPath.Core.Activities.GetRobotCredential", "credential.read")]
    [InlineData("UiPath.Core.Activities.GetRobotAsset", "asset.read")]
    [InlineData("UiPath.Core.Activities.GetSecret", "secret.read")]
    [InlineData("UiPath.Web.Activities.HttpClient", "http.request")]
    [InlineData("UiPath.Web.Activities.Http.NetHttpRequest", "http.request")]
    [InlineData("UiPath.Core.Activities.WriteTextFile", "file.write")]
    [InlineData("UiPath.Core.Activities.MoveFile", "file.move")]
    [InlineData("UiPath.Core.Activities.Delete", "file.delete")]
    [InlineData("UiPath.Core.Activities.StartProcess", "process.start")]
    [InlineData("UiPath.Core.Activities.InvokeCode", "code.invoke")]
    [InlineData("UiPath.Core.Activities.InvokePowerShell`1", "powershell.invoke")]
    [InlineData("UiPath.Python.Activities.RunScript", "python.invoke")]
    [InlineData("UiPath.Mail.SMTP.Activities.SendMail", "mail.send")]
    [InlineData("UiPath.Database.Activities.ExecuteQuery", "database.execute")]
    [InlineData("UiPath.UIAutomationNext.Activities.NApplicationCard", "ui.target")]
    [InlineData("UiPath.MLServices.Activities.MLSkills", "ai.invoke")]
    public void EachActionOfTheIssueHasADefault(string type, string kind) =>
        Assert.Equal(kind, SecurityActivityMap.Default.Classify(type));
}
