namespace Super.Coordination.Activities;

/// <summary>Another job kept the resource for the whole wait. The body did not run.</summary>
public sealed class LockNotAcquiredException : Exception
{
    internal LockNotAcquiredException(string message) : base(message) { }
}

/// <summary>
/// The job lost its hold before the body ended, and another job may have entered. Steps that finished before
/// this exception are not undone.
/// </summary>
public sealed class LeaseLostException : Exception
{
    internal LeaseLostException(string message) : base(message) { }
}

/// <summary>
/// The coordination server could not be reached or refused the request. The message holds an error code and
/// never the connection string, endpoint, user name or the driver's own text.
/// </summary>
public sealed class CoordinationStoreException : Exception
{
    internal CoordinationStoreException(string message) : base(message) { }
}
