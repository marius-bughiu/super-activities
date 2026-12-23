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
    /// True for an exception that means the process itself is failing, also when the runtime wrapped it in
    /// a <see cref="TargetInvocationException"/> or a <see cref="TypeInitializationException"/>.
    /// </summary>
    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or ThreadAbortException
        || (IsWrapper(exception) && exception.InnerException is { } inner && IsFatal(inner));

    /// <summary>
    /// Exceptions the runtime wraps around the one that was actually thrown: by a reflective call, or by a
    /// static constructor.
    /// </summary>
    private static bool IsWrapper(Exception exception)
        => exception is TargetInvocationException or TypeInitializationException;

    /// <summary>
    /// Rethrows a fatal exception as itself, unwrapping any <see cref="TargetInvocationException"/> or
    /// <see cref="TypeInitializationException"/> around it, and returns for every other exception. Call it first in a catch block that contains the
    /// failures of a reflective call.
    /// </summary>
    public static void ThrowIfFatal(Exception exception)
    {
        var current = exception;
        while (IsWrapper(current) && current.InnerException is { } inner)
        {
            current = inner;
        }

        if (IsFatal(current))
        {
            ExceptionDispatchInfo.Capture(current).Throw();
        }
    }

    /// <summary>
    /// The exception that was actually thrown: the innermost cause inside any <see cref="TargetInvocationException"/>
    /// or <see cref="TypeInitializationException"/>.
    /// </summary>
    public static Exception Unwrap(Exception exception)
    {
        var current = exception;
        while (IsWrapper(current) && current.InnerException is { } inner)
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
