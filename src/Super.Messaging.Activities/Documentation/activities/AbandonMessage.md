## Placement

Use **Abandon Message** when a message should be tried again, for example because an application
is not available. Put it into the same connection scope as **Receive Messages**.

The message can come back at once, even in the next batch of the same job. Wait before you
receive again, or end the job.

| Broker | What happens after many attempts |
| --- | --- |
| Azure Service Bus | The queue moves the message to its dead-letter queue. The default is 10 deliveries. |
| RabbitMQ quorum queue | The queue drops the message after 20 failed deliveries by default, or moves it to its own dead-letter exchange if it has one |
| RabbitMQ classic queue | There is no limit. The message comes back every time. |
| Kafka | The activity is not available. Leave the message open to receive it again in a later job. |

## Failures and cancellation

With Kafka, the activity raises `System.NotSupportedException` before it contacts the broker.
`System.InvalidOperationException` means that the message is already settled, was only peeked or
came from another connection scope. `Super.Messaging.Activities.BrokerException` means that the
broker refused. You can try again while the scope is open.

## Minimal XAML

In a **For Each**, bind **Message** to the current item instead of the variable.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:msg="clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="msg:BrokerMessage" Name="message" />
  </Sequence.Variables>
  <msg:AbandonMessage DisplayName="Private: Abandon Message" Message="[message]" />
</Sequence>
```
