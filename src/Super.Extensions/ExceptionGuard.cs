using System.Reflection;
using System.Runtime.ExceptionServices;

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
    /// <summary>
    /// True for an exception that means the process itself is failing, also when reflection wrapped it in
    /// a <see cref="TargetInvocationException"/>.
    /// </summary>
    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or ThreadAbortException
        || (exception is TargetInvocationException { InnerException: { } inner } && IsFatal(inner));

    /// <summary>
    /// Rethrows a fatal exception as itself, unwrapping any <see cref="TargetInvocationException"/> around
    /// it, and returns for every other exception. Call it first in a catch block that contains the
    /// failures of a reflective call.
    /// </summary>
    public static void ThrowIfFatal(Exception exception)
    {
        var current = exception;
        while (current is TargetInvocationException { InnerException: { } inner })
        {
            current = inner;
        }

        if (IsFatal(current))
        {
            ExceptionDispatchInfo.Capture(current).Throw();
        }
    }

    /// <summary>The exception a reflective call actually threw: the innermost <see cref="TargetInvocationException"/> cause.</summary>
    public static Exception Unwrap(Exception exception)
    {
        var current = exception;
        while (current is TargetInvocationException { InnerException: { } inner })
        {
            current = inner;
        }
        return current;
    }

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
