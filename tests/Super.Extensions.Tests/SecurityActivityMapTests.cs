using System.Text.Json;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SecurityActivityMapTests
{
    private const string Read = "UiPath.Core.Activities.GetRobotCredential", Move = "UiPath.Core.Activities.MoveFile";

    [Theory]
    [InlineData("UiPath.Core.Activities.StartProcess", "process.start")]
    [InlineData("uipath.core.activities.startprocess", null)]
    [InlineData("UiPath.Core.Activities.StartProcessX", null)]
    [InlineData("System.Activities.Statements.Sequence", null)]
    public void DefaultsMatchWholeTypeNames(string type, string? kind)
    {
        Assert.Equal(kind, SecurityActivityMap.Default.Classify(type));
        Assert.Equal("http.request", SecurityActivityMap.Default.Classify(type, "http.request"));
        Assert.Null(SecurityActivityMap.Default.Classify(type, "off"));
    }

    [Fact]
    public void OverridesAddRelabelOrIgnoreATypeAndARuleOutranksThem()
    {
        var map = SecurityActivityMap.Parse($$"""{"Company.Upload":"http.request","{{Move}}":"off","{{Read}}":"mcp.invoke"}""");
        Assert.Equal("http.request", map.Classify("Company.Upload"));
        Assert.Null(map.Classify(Move));
        Assert.Equal("file.move", map.Classify(Move, "file.move"));
        Assert.Equal("mcp.invoke", map.Classify(Read));
        Assert.Equal("process.start", map.Classify("UiPath.Core.Activities.StartProcess"));
        Assert.Equal("credential.read", SecurityActivityMap.Default.Classify(Read));
    }

    [Fact]
    public void RelabelingNeverHidesThatAStepReadsSecrets()
    {
        var map = SecurityActivityMap.Parse($$"""{"Company.Vault":"secret.read","{{Read}}":"http.request"}""");
        Assert.True(map.ReadsSecret(Read, "http.request"));
        Assert.True(map.ReadsSecret("Company.Vault", "http.request"));
        Assert.True(map.ReadsSecret("Company.Other", "asset.read"));
        Assert.False(map.ReadsSecret(Move, "file.move"));
    }

    [Fact]
    public void AGenericTypeIsNamedByItsDefinition() =>
        Assert.Equal("System.Collections.Generic.List`1", SecurityActivityMap.TypeName(typeof(List<int>)));

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"Company.Upload":true}""")]
    [InlineData("""{"Company.Upload":["http.request"]}""")]
    [InlineData("""{"Company.Upload":"HTTP.request"}""")]
    [InlineData("""{"Company.Upload":"run.started"}""")]
    [InlineData("""{"Company.Upload":"business"}""")]
    [InlineData("""{"Company.Upload":"http.request","Company.Upload":"off"}""")]
    [InlineData("""{"Company.*":"off"}""")]
    [InlineData("""{"Company.Upload ":"off"}""")]
    [InlineData("""{"Upload":"off"}""")]
    [InlineData("""{"":"off"}""")]
    public void AMistakeRejectsTheWholeMap(string json)
    {
        Assert.NotEmpty(SecurityActivityMap.Validate(json));
        var error = Assert.ThrowsAny<Exception>(() => SecurityActivityMap.Parse(json));
        Assert.True(error is FormatException or JsonException);
    }

    [Fact]
    public void AnUnreadableNameIsReportedAndNotThrownInTheEditor() =>
        Assert.StartsWith("Enter a JSON object", SecurityActivityMap.Validate("""{"Company.\ud800":"off"}"""));

    [Fact]
    public void TheMapHasFixedLimits()
    {
        static string Map(int count) => JsonSerializer.Serialize(
            Enumerable.Range(0, count).ToDictionary(index => $"Company.Step{index}", _ => "off"));
        Assert.Empty(SecurityActivityMap.Validate(null));
        Assert.Empty(SecurityActivityMap.Validate(" "));
        Assert.Empty(SecurityActivityMap.Validate("asset:Security"));
        Assert.Empty(SecurityActivityMap.Validate(Map(256)));
        Assert.NotEmpty(SecurityActivityMap.Validate(Map(257)));
        Assert.Empty(SecurityActivityMap.Validate("{}" + new string(' ', 65534)));
        Assert.NotEmpty(SecurityActivityMap.Validate("{}" + new string(' ', 65535)));
        Assert.NotEmpty(SecurityActivityMap.Validate($$"""{"Company.{{new string('a', 512)}}":"off"}"""));
    }
}
