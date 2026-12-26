namespace Super.Messaging.Activities;

/// <summary>
/// Headers for a dead-letter copy when the broker has no field for a reason. The Kafka and RabbitMQ
/// providers use them.
/// </summary>
public static class DeadLetterHeaders
{
    /// <summary>Why the message was moved aside.</summary>
    public const string Reason = "dead-letter-reason";
    /// <summary>Optional detail for the person who investigates.</summary>
    public const string Description = "dead-letter-description";
    /// <summary>Where the message was received.</summary>
    public const string Source = "dead-letter-source";
}
