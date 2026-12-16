namespace Super.Extensions;

/// <summary>
/// Decides which exceptions Super may contain. Everything an extension or the dispatcher throws is
/// contained so it cannot abort a workflow, except the process-level failures listed here.
/// </summary>
internal static class ExceptionGuard
{
    /// <summary>
    /// True for exceptions that mean the process itself is failing (out of memory, stack overflow,
    /// corrupted state, thread abort). These are never swallowed.
    /// </summary>
    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or ThreadAbortException;
}
