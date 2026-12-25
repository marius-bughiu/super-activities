using System.Text.Json;
using Super.Extensions;
using Super.Shared;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class AuditTrailSampleTests
{
    private static JsonElement Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", name))).RootElement;

    [Theory]
    [InlineData("settings-azure.json", typeof(KeyVaultSigner), typeof(AzureBlobStore))]
    [InlineData("settings-aws.json", typeof(KmsSigner), typeof(S3Store))]
    public void TheMachineSettingsTurnTheTrailOn(string name, Type signer, Type store)
    {
        var settings = Read(name).EnumerateObject().ToDictionary(item => item.Name, item => item.Value.ToString());
        // Each sample is for one operating system. Only the folder differs here.
        settings[AuditTrailSettings.Prefix + "Directory"] = Path.Combine(TrailJob.TemporaryFolder().FullName, "audit");
        var result = AuditTrailSettings.Read(new RunConfiguration(environment: _ => null, machine: () => settings));
        Assert.True(result.Enabled);
        Assert.IsType(signer, result.Signer);
        Assert.IsType(store, Assert.Single(result.Stores));
    }

    [Fact]
    public void ARobotCanSignAndAddAndNothingElse()
    {
        static string[] Texts(JsonElement value) => value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Select(item => item.GetString()!)] : [value.GetString()!];
        Assert.Equal(["Microsoft.KeyVault/vaults/keys/sign/action"], Texts(Read("key-vault-role.json").GetProperty("DataActions")));
        Assert.Equal(["Microsoft.Storage/storageAccounts/blobServices/containers/blobs/add/action"], Texts(Read("storage-role.json").GetProperty("DataActions")));
        Assert.All(new[] { "key-vault-role.json", "storage-role.json" }, name => Assert.Empty(Texts(Read(name).GetProperty("Actions"))));
        var statements = Read("kms-key-policy.json").GetProperty("Statement").EnumerateArray().ToArray();
        Assert.Equal(["kms:Sign"], Texts(statements[0].GetProperty("Action")));
        Assert.All(statements[1..], statement =>
        {
            Assert.DoesNotContain("robot", statement.GetProperty("Principal").GetProperty("AWS").GetString());
            Assert.DoesNotContain(Texts(statement.GetProperty("Action")), action => action is "kms:Sign" or "kms:*");
        });
        Assert.Equal(["s3:PutObject", "s3:PutObjectRetention"], Texts(Assert.Single(Read("s3-writer-policy.json").GetProperty("Statement").EnumerateArray()).GetProperty("Action")));
    }
}
