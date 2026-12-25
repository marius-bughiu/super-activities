## Placement

Use **Dead-letter Message** for a message that can never succeed, such as an order without a
customer. Put it into the same connection scope as **Receive Messages**. The message leaves the
queue and waits for a person.

Set **Reason** to a short fixed name, such as `InvalidOrder`. Add detail in **Description** if it
helps. Both are stored with the message, so leave out personal data.

| Broker | Where the message goes | Before you use it |
| --- | --- | --- |
| Azure Service Bus | The dead-letter queue of the queue or subscription | Nothing |
| Kafka | The **Dead-letter topic** of the scope, or the source topic with `.dead-letter` | Create the topic if the cluster does not create topics itself |
| RabbitMQ | The **Dead-letter exchange** of the scope | Bind a queue that accepts the original routing key |

Service Bus stores the reason in its own fields. Kafka and RabbitMQ have none. There the activity
sends a copy with the headers `dead-letter-reason`, `dead-letter-description` and
`dead-letter-source`, and then acknowledges the original.

## Failures and cancellation

If the copy cannot be stored, the original stays open and the activity raises
`Super.Messaging.Activities.BrokerException`. The code `NO_ROUTE` means that no RabbitMQ queue
accepts the routing key. `UnknownTopicOrPart` means that the Kafka topic does not exist. If the job
ends between the copy and the acknowledgment, the message is delivered again and you can get a
second copy.

RabbitMQ without a dead-letter exchange raises `System.NotSupportedException` before anything is
sent. `System.InvalidOperationException` means that the message is already settled, was only peeked
or came from another connection scope.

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
  <msg:DeadLetterMessage DisplayName="Private: Dead-letter Message" Message="[message]"
        Reason="InvalidOrder" />
</Sequence>
```
