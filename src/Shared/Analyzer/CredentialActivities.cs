using UiPath.Studio.Analyzer.Models;

namespace Super.Shared;

internal static class CredentialActivities
{
    // Type names from UiPath.System.Activities 24.10 to 26.12 and UiPath.Credentials.Activities 2.1
    // and 4.0. The analyzer model has no other sign that an activity handles a credential.
    internal static bool IsCredential(IActivityModel activity) => AnalyzerModels.TypeName(activity) is
        "UiPath.Core.Activities.GetRobotCredential" or "UiPath.Core.Activities.SetCredential" or
        "UiPath.Core.Activities.GetSecret" or "UiPath.Core.Activities.SetSecret" or
        "UiPath.Credentials.Activities.GetCredential" or "UiPath.Credentials.Activities.GetSecureCredential" or
        "UiPath.Credentials.Activities.RequestCredential" or
        "UiPath.Credentials.Activities.AddCredential" or "UiPath.Credentials.Activities.DeleteCredential" or
        "UiPath.Activities.System.GetUsernamePasswordX" or "UiPath.System.GetUsernamePasswordX";

    // Studio adds the prefix to the name of an activity that is marked Private.
    internal static bool IsPrivate(IActivityModel activity) =>
        AnalyzerModels.LiteralBoolean(activity, "Private") == true ||
        activity.DisplayName?.StartsWith("Private:", StringComparison.OrdinalIgnoreCase) == true;
}
