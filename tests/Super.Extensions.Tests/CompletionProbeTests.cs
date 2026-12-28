using Super.ContractSample;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class CompletionProbeTests
{
    [Fact]
    public void SyntheticCompletionReachesTheProbeOnce()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, CompletionProbe.Run(output, error));
        Assert.Equal("Received 1 Completed event." + Environment.NewLine, output.ToString());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData()]
    [InlineData("Started")]
    [InlineData("Completed", "Completed")]
    public void UnexpectedDeliveryCannotReportSuccess(params string[] names)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var received = names.Select(name => new SinkEvent(name)).ToList();

        Assert.Equal(1, CompletionProbe.Report(received, output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("Expected exactly one Completed event.", error.ToString());
    }
}
