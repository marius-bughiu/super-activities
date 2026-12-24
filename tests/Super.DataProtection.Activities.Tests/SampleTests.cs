using System.Activities;
using System.Activities.XamlIntegration;
using System.Security.Cryptography;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

/// <summary>Runs the files in samples/data-protection.</summary>
public sealed class SampleTests
{
    private static readonly Lazy<Activity> Protect = new(() => Load("ProtectCustomer"));
    private static readonly Lazy<Activity> Restore = new(() => Load("RestoreEmail"));

    private static Activity Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Sample", name + ".xaml");
        var settings = new ActivityXamlServicesSettings { CompileExpressions = true };
        try { return ActivityXamlServices.Load(path, settings); }
        // The Visual Basic compiler occasionally fails on ARM64 before any workflow runs.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return ActivityXamlServices.Load(path, settings); }
    }

    private static IDictionary<string, object> Run(Activity workflow, Dictionary<string, object> inputs) =>
        WorkflowInvoker.Invoke(workflow, inputs, TimeSpan.FromSeconds(30));

    [Fact]
    public void AnotherWorkflowRestoresTheEmailAddress()
    {
        var protectedRecord = Run(Protect.Value, new()
        {
            ["in_Email"] = " Ana@example.org ", ["in_Note"] = "Paid with 4111 1111 1111 1111. CUSTOMER-123456 asked for a copy to ana@example.org.",
            ["in_TokenKey"] = Make.Secret(Make.Key), ["in_JoinKey"] = Make.Secret(Make.OtherKey)
        });
        Assert.Equal("Paid with 411111******1111. [redacted] asked for a copy to [redacted].", protectedRecord["out_Note"]);
        Assert.Equal("a***@example.org", protectedRecord["out_EmailForDisplay"]);
        Assert.Equal(Make.Hash("ana@example.org", Make.OtherKey), protectedRecord["out_JoinKey"]);
        var token = Assert.IsType<string>(protectedRecord["out_EmailToken"]);
        Assert.StartsWith("sdt1.customers-2026.", token);
        Assert.DoesNotContain("ana@", string.Join("|", protectedRecord.Values), StringComparison.OrdinalIgnoreCase);

        Assert.Equal("ana@example.org", Run(Restore.Value, new()
        {
            ["in_EmailToken"] = token, ["in_TokenKey"] = Make.Secret(Make.Key)
        })["out_Email"]);
        Assert.Throws<CryptographicException>(() => Run(Restore.Value, new()
        {
            ["in_EmailToken"] = token, ["in_TokenKey"] = Make.Secret(Make.OtherKey)
        }));
    }
}
