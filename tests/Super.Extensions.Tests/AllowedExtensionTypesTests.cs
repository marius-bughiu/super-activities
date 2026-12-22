using System.Diagnostics;
using System.Reflection;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class AllowedExtensionTypesTests
{
    [Fact]
    public void MissingOrBlankSettingLeavesDeclaredTypesUnrestricted()
    {
        Assert.Null(SuperExtensionsSettings.ReadAllowedExtensionTypes(null));
        Assert.Null(SuperExtensionsSettings.ReadAllowedExtensionTypes(new DictionarySettingsReader(new())));
        Assert.Null(Read(string.Empty));
        Assert.Null(Read("  \t\r\n"));
    }

    [Fact]
    public void NamesAreTrimmedAndMatchedExactlyWithCase()
    {
        var allowed = Read(" Example.First , Example.Second ; Example.First ");
        Assert.NotNull(allowed);
        Assert.True(allowed.SetEquals(["Example.First", "Example.Second"]));
        Assert.False(allowed.Contains("Example.first"));
        Assert.False(allowed.Contains("First"));
    }

    [Theory]
    [InlineData(" ; , ")]
    [InlineData("[]")]
    [InlineData("*")]
    [InlineData("Example.*")]
    public void NonblankInputNeverFallsBackToAllowingAll(string configured)
    {
        var allowed = Read(configured);
        Assert.NotNull(allowed);
        Assert.False(allowed.Contains("Example.First"));
    }

    [Fact]
    public void UnreadableSettingBlocksAllTypesAndLogsOneWarningWithoutExceptionText()
    {
        var previous = SuperRuntime.Host;
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        try
        {
            SuperRuntime.Host = runtime;
            var allowed = SuperExtensionsSettings.ReadAllowedExtensionTypes(new UnreadableSettings());
            Assert.NotNull(allowed);
            Assert.Empty(allowed);
            var warning = Assert.Single(((RecordingExecutorRuntime)runtime).Entries);
            Assert.Equal(TraceEventType.Warning, warning.Level);
            Assert.Contains("Allowed extension types", warning.Message);
            Assert.DoesNotContain("sensitive settings", warning.Message);
        }
        finally
        {
            SuperRuntime.Host = previous;
        }
    }

    private static IReadOnlySet<string>? Read(string text) =>
        SuperExtensionsSettings.ReadAllowedExtensionTypes(new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = text,
        }));

    private sealed class UnreadableSettings : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value) => throw new InvalidOperationException("sensitive settings");
    }
}
