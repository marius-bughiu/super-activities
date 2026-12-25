## Placement

Put **Peek Messages** into **Service Bus Connection** to look at messages without taking them.
Kafka and RabbitMQ do not support it.

Add `/$DeadLetterQueue` to **Source** to look at dead letters, as in `orders/$DeadLetterQueue`. The
reason is in the headers `DeadLetterReason` and `DeadLetterErrorDescription`.

- Another peek in the same scope continues after the last message.
- The result can contain messages that another job has locked, and messages that are scheduled for
  later.
- You cannot settle a peeked message. Use **Receive Messages** for that.

## Failures and cancellation

With Kafka and RabbitMQ, the activity raises `System.NotSupportedException` before it contacts the
broker. The error names the alternative. A broker error raises
`Super.Messaging.Activities.BrokerException`. Canceling has no effect on the messages.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:msg="clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="msg:BrokerMessage[]" Name="messages" />
  </Sequence.Variables>
  <msg:PeekMessages DisplayName="Private: Peek Messages" Source="orders/$DeadLetterQueue"
        MaxMessages="10" Messages="[messages]" />
</Sequence>
```
