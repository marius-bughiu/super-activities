using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Xunit;
using Xunit.Abstractions;

namespace Super.Extensions.Core.Tests;

// Every other test can pass with the policy off. The Windows FIPS policy job sets
// SUPER_TEST_FIPS, so that this test fails if its own process runs without the policy.
public sealed class FipsPolicyTests(ITestOutputHelper output)
{
    [Fact]
    public void WindowsReportsThePolicyThatTheJobTurnedOn()
    {
        if (!OperatingSystem.IsWindows()) return;

        Assert.Equal(0, BCryptGetFipsAlgorithmMode(out byte enabled));
        output.WriteLine($"FIPS policy on: {enabled != 0}. {RuntimeInformation.OSDescription}. {RuntimeInformation.FrameworkDescription}.");
        if (Environment.GetEnvironmentVariable("SUPER_TEST_FIPS") == "1") Assert.NotEqual(0, enabled);
    }

    // .NET ignores the policy. If this changes, review what docs/security/cryptography.md says.
    [Fact]
    public void DotNetReportsNoPolicy() => Assert.False(CryptoConfig.AllowOnlyFipsAlgorithms);

    [DllImport("bcrypt.dll")]
    private static extern int BCryptGetFipsAlgorithmMode(out byte enabled);
}
