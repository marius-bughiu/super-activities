using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ActivityIdentityTests
{
    [Fact]
    public void MatchesIdRefWhenTheHostLoadsDesignerMetadata()
    {
        // Make the optional designer assembly available before parsing the ignorable namespace.
        Assert.Null(WorkflowViewState.GetIdRef(new WriteLine()));
        using var xaml = new StringReader("""
            <Activity x:Class="Example"
                xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
                mc:Ignorable="sap2010">
              <Sequence>
                <WriteLine sap2010:WorkflowViewState.IdRef="WriteLine_23" Text="first"/>
                <WriteLine Text="second"/>
              </Sequence>
            </Activity>
            """);
        var root = ActivityXamlServices.Load(xaml);
        var sequence = Assert.IsType<Sequence>(Assert.Single(WorkflowInspectionServices.GetActivities(root)));
        var activity = sequence.Activities[0];
        Assert.Equal("WriteLine_23", WorkflowViewState.GetIdRef(activity));
        Assert.Equal("WriteLine_23", ActivityIdentity.IdRef(activity));
        var rules = ActivityRules.Parse("""[{"idRef":"WriteLine_23","milestone":"Ready"}]""");
        Assert.Equal("Ready", rules.For(activity).Milestone);
        Assert.Null(rules.For(sequence.Activities[1]).Milestone);
    }
}
