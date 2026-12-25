using System.Runtime.InteropServices;
using Super.Extensions;
using Super.Shared;
using UiPath.Robot.Activities.Api;

namespace Super.Http.Activities;

internal static class DeviceAuthorization
{
    internal static bool Allowed(IExecutorRuntime? runtime, bool interactive)
    {
        try
        {
            // An unattended Robot can also have an interactive desktop.
            // Require both a positive license and a local user launch.
            return interactive && runtime != null &&
                runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformation) &&
                runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV2) &&
                runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV3) &&
                runtime.RunningJobInformation is { LicenseType: "Attended", InitiatedBy: "Assistant" or "Studio" or "StudioX" or "StudioPro" };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    internal static void Prompt(Uri verification, string code, int seconds)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive || seconds <= 0)
            throw OAuthFailure.Attended();
        // Never start a browser or render the provider's free-form instructions.
        const string title = "Sign in for this UiPath workflow";
        string text = "Continue only if you started this workflow and recognize the sign-in site.\n\n" +
            verification.AbsoluteUri + "\n\nEnter this code on the site: " + code +
            "\n\nDo not share this code. Select OK after signing in.";
        const uint currentSession = 0xffffffff, okCancel = 1;
        bool shown = WTSSendMessageW(IntPtr.Zero, currentSession, title, title.Length * 2, text, text.Length * 2,
            okCancel, seconds, out uint response, true);
        CheckResponse(shown, response);
    }

    // The dialog can close by itself while the user is still signing in. Keep
    // polling until the code expires. Only an explicit Cancel declines.
    internal static void CheckResponse(bool shown, uint response)
    {
        const uint ok = 1, timeout = 32000;
        if (!shown) throw OAuthFailure.Attended();
        if (response is not (ok or timeout)) throw OAuthFailure.Provider("access_denied");
    }

    [DllImport("Wtsapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool WTSSendMessageW(IntPtr server, uint session, string title, int titleBytes,
        string message, int messageBytes, uint style, int timeout, out uint response, bool wait);
}
