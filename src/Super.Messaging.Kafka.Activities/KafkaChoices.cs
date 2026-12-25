namespace Super.Messaging.Kafka.Activities;

/// <summary>How the client signs in to Kafka.</summary>
public enum KafkaAuthentication
{
    /// <summary>No user name. Also for client certificates and other methods set through client settings.</summary>
    None,
    /// <summary>SASL PLAIN, which many hosted services use for API keys. It needs TLS to protect the password.</summary>
    Plain,
    /// <summary>SASL SCRAM with SHA-256.</summary>
    ScramSha256,
    /// <summary>SASL SCRAM with SHA-512.</summary>
    ScramSha512
}

/// <summary>Where a consumer group starts in a partition for which it has no committed offset.</summary>
public enum KafkaStartPosition
{
    /// <summary>The oldest message that Kafka still keeps.</summary>
    Earliest,
    /// <summary>Only messages that arrive after the group has joined for the first time.</summary>
    Latest
}
