using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>The rules of a circuit without a server.</summary>
public sealed class CircuitTests
{
    private const long Now = 1_800_000_000_000;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private static readonly CircuitRules Rules = new(3, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(20));

    private static Circuit Opened => Circuit.Closed.Fail(null, Rules with { Threshold = 1 }, Now)!;

    [Fact]
    public void OpensWhenEnoughFailuresFallIntoTheWindow()
    {
        var circuit = Circuit.Closed.Fail(null, Rules, Now)!.Fail(null, Rules, Now + 30_000)!;
        Assert.Equal([Now, Now + 30_000], circuit.Failures);
        // The first failure is exactly as old as the window and no longer counts.
        circuit = circuit.Fail(null, Rules, Now + 60_000)!;
        Assert.Equal((CircuitState.Closed, 2), (circuit.GetState(Now + 60_000), circuit.Failures.Length));
        circuit = circuit.Fail(null, Rules, Now + 60_001)!;
        Assert.Equal((CircuitState.Open, 0), (circuit.GetState(Now + 60_001), circuit.Failures.Length));
        Assert.Equal(TimeSpan.FromSeconds(20), circuit.GetRetryAfter(Now + 60_001));
        // Bodies that started before cannot make the break longer.
        Assert.Null(circuit.Fail(null, Rules, Now + 61_000));
    }

    [Fact]
    public void AdmitsOneTestAfterTheBreak()
    {
        Assert.Null(Circuit.Closed.Test("a", Lease, Now));
        Assert.Null(Opened.Test("a", Lease, Now + 19_999));
        Assert.Equal(CircuitState.HalfOpen, Opened.GetState(Now + 20_000));
        Assert.Equal(TimeSpan.Zero, Opened.GetRetryAfter(Now + 20_000));
        var testing = Opened.Test("a", Lease, Now + 20_000)!;
        Assert.Equal(Lease, testing.GetRetryAfter(Now + 20_000));
        Assert.Null(testing.Test("b", Lease, Now + 49_999));
        testing = testing.Renew("a", Lease, Now + 40_000)!;
        Assert.Null(testing.Test("b", Lease, Now + 69_999));

        // The first job did not renew its test in time. Its late result no longer counts.
        var second = testing.Test("b", Lease, Now + 70_000)!;
        Assert.Null(second.Renew("a", Lease, Now + 70_001));
        Assert.Null(second.Succeed("a"));
        Assert.Null(second.Release("a"));
        Assert.Null(second.Fail("a", Rules, Now + 70_001));
        Assert.Equal(Circuit.Closed, second.Succeed("b"));
        Assert.Equal(TimeSpan.Zero, second.Release("b")!.GetRetryAfter(Now + 70_001));
        Assert.Equal(TimeSpan.FromSeconds(20), second.Fail("b", Rules, Now + 70_001)!.GetRetryAfter(Now + 70_001));
    }

    [Fact]
    public void SurvivesTheWayToTheServerAndBack()
    {
        foreach (var circuit in new[] { Circuit.Closed, Opened, Opened.Test("a", Lease, Now + 20_000)!, Circuit.Closed.Fail(null, Rules, Now)!.Fail(null, Rules, Now + 1)! })
        {
            var (now, owner, read) = Circuit.Read($"{Now}|owner|{circuit}");
            Assert.Equal((Now, "owner", $"{circuit}"), (now, owner, $"{read}"));
        }
        // Jobs with other versions of this package read the same text.
        Assert.Equal($"{Now + 20_000}|a|{Now + 50_000}|", $"{Opened.Test("a", Lease, Now + 20_000)}");
        Assert.Equal((Now, "", $"{Circuit.Closed}"), Circuit.Read($"{Now}") is var (time, nobody, none) ? (time, nobody, $"{none}") : default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1|owner|2")]
    [InlineData("1|owner|a||0|")]
    [InlineData("1|owner|0||0|secret-value")]
    [InlineData("1|owner|0||0||1")]
    public void RefusesTextFromAnotherProgram(string? text) =>
        Assert.DoesNotContain("secret-value", Assert.Throws<CoordinationStoreException>(() => Circuit.Read(text)).ToString());

    [Fact]
    public void StaysOnTheServerWhileItMatters()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), Circuit.Closed.Fail(null, Rules, Now)!.GetRetention(Rules.Window, Now));
        Assert.Equal(TimeSpan.FromSeconds(20) + TimeSpan.FromDays(1), Opened.GetRetention(Rules.Window, Now));
        Assert.Equal(Lease + TimeSpan.FromDays(1), Opened.Test("a", Lease, Now + 20_000)!.GetRetention(default, Now + 20_000));
    }
}
