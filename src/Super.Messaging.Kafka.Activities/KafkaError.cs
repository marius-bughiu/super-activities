using System.Text.RegularExpressions;
using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>Keeps error codes. The client's texts name brokers and its exceptions carry the message.</summary>
internal static class KafkaError
{
    // For example: No such configuration property: "group.idd"
    private static readonly Regex Setting = new("property:? \"([a-z0-9._]+)\"", RegexOptions.CultureInvariant);

    internal static BrokerException Wrap(string action, Error error, string? connectionError = null) => error.Code switch
    {
        // Without an answer, the code of the call does not say why. The trouble with the connection does.
        ErrorCode.Local_MsgTimedOut or ErrorCode.Local_TimedOut or ErrorCode.Local_WaitCoord or ErrorCode.Local_Transport =>
            new($"Kafka could not {action} in time.", connectionError ?? error.Code.ToString()),
        // The client remembers a missing topic under a name of its own.
        ErrorCode.Local_UnknownTopic => new($"Kafka could not {action}.", nameof(ErrorCode.UnknownTopicOrPart)),
        var code => new($"Kafka could not {action}.", code.ToString())
    };

    internal static BrokerException TimedOut(string action, string? connectionError) =>
        Wrap(action, new Error(ErrorCode.Local_TimedOut), connectionError);

    /// <summary>Remembers why the client cannot connect. It reports that on the side and keeps trying.</summary>
    internal static string Connection(string? current, Error error) => error.Code switch
    {
        // Both only say that there is no connection, and which one comes first can vary. A problem with TLS, the name
        // or the sign-in explains more, even if a host has several addresses and only one of them reports it.
        ErrorCode.Local_Transport or ErrorCode.Local_AllBrokersDown => current ?? nameof(ErrorCode.Local_Transport),
        var code => code.ToString()
    };

    internal static T Build<T>(Func<T> build)
    {
        try { return build(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KafkaException)
        {
            var setting = Setting.Match(ex.Message);
            throw new BrokerException("Kafka rejected a client setting. Check the names and values in Client settings.",
                setting.Success ? setting.Groups[1].Value : "InvalidConfiguration");
        }
    }
}
