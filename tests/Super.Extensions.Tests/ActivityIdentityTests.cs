using System.Activities.Statements;
using System.Xaml;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityIdentityTests
{
    [Fact]
    public void IgnoresUnrelatedIdRefAttachmentsAndMatchingDisplayNames()
    {
        var activity = new WriteLine { DisplayName = "WriteLine_23" };
        AttachablePropertyServices.SetProperty(activity,
            new AttachableMemberIdentifier(typeof(ActivityIdentityTests), "IdRef"), "WriteLine_23");
        Assert.Null(ActivityIdentity.IdRef(activity));
        var rules = ActivityRules.Parse("""[{"idRef":"WriteLine_23","milestone":"Ready"}]""");
        Assert.Null(rules.For(activity).Milestone);
    }
}
