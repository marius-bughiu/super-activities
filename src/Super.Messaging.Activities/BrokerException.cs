using System.Runtime.Serialization;

namespace Super.Messaging.Activities;

/// <summary>
/// A broker operation failed. The message is safe for Robot logs. Providers must leave out payloads,
/// credentials and client exceptions, which can contain both.
/// </summary>
[Serializable]
public sealed class BrokerException : Exception
{
    /// <summary>Creates a failure with an optional broker or client error code.</summary>
    public BrokerException(string message, string? code = null)
        : base(code == null ? message : $"{message} Code: {code}.") => Code = code;

    /// <summary>The error name reported by the broker or its client library. Null if there is none.</summary>
    public string? Code { get; }

    // CoreWF persists the exception itself when a Catch handler reaches a bookmark.
    private BrokerException(SerializationInfo info, StreamingContext context) : base(info, context) =>
        Code = info.GetString(nameof(Code));

    /// <summary>Preserves the error code when a host persists a Catch handler.</summary>
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(Code), Code);
    }
}
