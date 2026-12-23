using System.ComponentModel;
using System.Windows.Markup;

namespace Super.Extensions;

[DisplayName(DefaultDisplayName)]
[Description("Runs steps in order. Registered interceptors check each direct child before it starts. Without interceptors, no policy checks run.")]
[ContentProperty(nameof(Activities))]
public sealed partial class SuperScope
{
    private const string DefaultDisplayName = "Super Scope";
    internal const string ActivitiesDescription = "Steps to run in order. Interceptors check each direct child before it starts. " +
        "Use a nested Super Scope to check steps inside another container.";
}
