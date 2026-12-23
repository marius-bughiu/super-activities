using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class ResourceKeyTests
{
    // Jobs with different versions of this package meet on the same server. Another key would let both in.
    [Theory]
    [InlineData("lock", "finance/ledger", "super:lock:bddcff67b0d414873650dfd4713b66b4dde0a175b07530bd9facb1ed36ddadd7")]
    [InlineData("instance", "Invoices", "super:instance:b80355750958f901b4ddf92d95e005a4d0ac812f369de3a9a1602ce4c57c6524")]
    [InlineData("semaphore", "Müller", "super:semaphore:a78429899bb825ce667d25d92e2cde488f8a7d6871bb2be7365601cad6b0a8f2")]
    public void FormatNeverChanges(string primitive, string name, string key)
    {
        Assert.Equal(key, ResourceKey.Create(primitive, name));
        Assert.Equal(key.Split(':')[2][..12], ResourceKey.Short(key));
    }
}
