namespace Super.Coordination.Activities;

/// <summary>Whether a circuit lets work through.</summary>
public enum CircuitState
{
    /// <summary>Every body runs.</summary>
    Closed,

    /// <summary>No body runs until the break ends.</summary>
    Open,

    /// <summary>The break is over. One job at a time may test whether the dependency works again.</summary>
    HalfOpen
}
