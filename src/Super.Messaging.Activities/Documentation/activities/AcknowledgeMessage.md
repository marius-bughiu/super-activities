## Placement

Put **Acknowledge Message** after the last step that a message needs, in the same connection
scope as **Receive Messages**. After that the message counts as done, so first save the result
somewhere that outlives the job, such as an Orchestrator queue.

Kafka stores one position per partition. It moves only up to the first message that is still
open. If you acknowledge the first, second and fourth message, the third and the fourth are
delivered again in a later job.

## Failures and cancellation

- `System.InvalidOperationException` means that the message is already settled, was only peeked
  or came from another connection scope.
- `Super.Messaging.Activities.BrokerException` means that the broker refused. With the code
  `MessageLockLost`, `PartitionRevoked` or `406 PRECONDITION_FAILED`, the broker has taken the message
  back. Another job may already be working on it.
- `System.TimeoutException` means that there was no answer within the **Timeout** of the scope.

After a broker error or a timeout, you can try again while the scope is open. If the client of the
broker does not stop its first attempt, the scope refuses the second one. If the message stays open,
it is delivered again.

RabbitMQ sends no answer to an acknowledgement. If the connection breaks at that moment, the
activity can succeed although the message comes back. Use the `MessageId` to detect such a duplicate.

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
  <msg:AcknowledgeMessage DisplayName="Private: Acknowledge Message" Message="[message]" />
</Sequence>
```
