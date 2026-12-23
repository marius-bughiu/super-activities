using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class ResourceKeyTests
{
    // Jobs with different versions of this package meet on the same server. Another key would let both in.
    [Theory]
    [InlineData("lock", "finance/ledger", "super:lock:bddcff67b0d414873650dfd4713b66b4dde0a175b07530bd9facb1ed36ddadd7")]
    [InlineData("instance", "Invoices", "super:instance:b80355750958f901b4ddf92d95e005a4d0ac812f369de3a9a1602ce4c57c6524")]
    [InlineData("semaphore", "Müller", "super:semaphore:a78429899bb825ce667d25d92e2cde488f8a7d6871bb2be7365601cad6b0a8f2")]
    // The key "INV-1/post" for all jobs, for one queue item and for one job.
    [InlineData("step", "global:0::INV-1/post", "super:step:17e536763a69a65ec556270fbc2fa712fe43d10bda89bc197e7b19f6dcf16742")]
    [InlineData("step", "queue_item:13:Invoices/4711:INV-1/post", "super:step:0c5d26f0172a1f0af84f746fe8ca81580535b78d5903c027a7615d66c75e2e36")]
    [InlineData("step", "job:32:0b9d7e0c7d0f4c5e9a380f4b7a3c1d52:INV-1/post", "super:step:04c84cbfd0ac1df143bcd5cbe8f67568eb55057ca227b48d23c0195f22e40011")]
    public void FormatNeverChanges(string primitive, string name, string key)
    {
        Assert.Equal(key, ResourceKey.Create(primitive, name));
        Assert.Equal(key.Split(':')[2][..12], ResourceKey.Short(key));
    }

    [Fact]
    public async Task RunOnceNamesItsStepByScopeOwnerAndKey()
    {
        var server = new TestServer();
        foreach (var scope in Enum.GetValues<KeyScope>())
            await new Job(Make.Ready(new RunOnce { Key = "INV-1/post", KeyScope = scope, QueueItem = "Invoices/4711", Body = Make.Body() }),
                server, Robot.Create().Runtime).Start().Succeeds();
        Assert.Equal(new[] { "global:0::INV-1/post", "queue_item:13:Invoices/4711:INV-1/post", "job:32:0b9d7e0c7d0f4c5e9a380f4b7a3c1d52:INV-1/post" }
            .Select(name => ResourceKey.Create("step", name)), server.Records.Keys);
    }
}
