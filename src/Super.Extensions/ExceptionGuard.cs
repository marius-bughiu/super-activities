namespace Super.Extensions;

/// <summary>
/// Classifies the exceptions that mean the process itself is failing (out of memory, stack overflow,
/// corrupted state, thread abort).
/// </summary>
/// <remarks>
/// Outside the tracking path these propagate as usual: Super's catch blocks filter them out. Inside
/// <c>TrackingParticipant.Track</c> nothing may propagate, because CoreWF aborts the workflow instance
/// for an ordinary exception and never completes the tracking flush for one it considers fatal, which
/// hangs the run with nothing logged. So the dispatcher contains these too and disables the extension
/// that threw at once. A stack overflow can't be caught in .NET and still ends the process.
/// </remarks>
internal static class ExceptionGuard
{
    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or ThreadAbortException;

    /// <summary>The exception's message, or a placeholder when the (virtual) Message getter itself throws.</summary>
    public static string SafeMessage(Exception exception)
    {
        try
        {
            return exception.Message ?? string.Empty;
        }
        catch (Exception ex) when (!IsFatal(ex))
        {
            return "(message unavailable)";
        }
    }
}
