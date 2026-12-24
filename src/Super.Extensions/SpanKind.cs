namespace Super.Extensions;

/// <summary>What a span describes, as defined by the OpenTelemetry trace API.</summary>
public enum SpanKind
{
    /// <summary>Work inside the job. The default.</summary>
    Internal = 0,
    /// <summary>Handles a request from another system.</summary>
    Server = 1,
    /// <summary>Waits for the answer of another system, such as a web service.</summary>
    Client = 2,
    /// <summary>Hands work to another system without waiting for its result, such as adding a queue item.</summary>
    Producer = 3,
    /// <summary>Processes work that a producer handed over.</summary>
    Consumer = 4,
}
