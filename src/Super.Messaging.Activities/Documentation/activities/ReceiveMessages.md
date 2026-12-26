## Placement

Put **Receive Messages** into a connection scope. Bind **Messages** to a variable of type
`Super.Messaging.Activities.BrokerMessage[]` and add a **For Each** with the item type
`Super.Messaging.Activities.BrokerMessage`.

The activity waits up to **Maximum wait** for a first message. It returns soon after messages
arrive and does not wait to fill the batch. An empty array means that nothing arrived in time.

| Read | To get |
| --- | --- |
| `message.Text` | The body as text |
| `message.Body.ToArray()` | The body as bytes |
| `message.ReadJson()` | The body as a `Newtonsoft.Json.Linq.JToken` |
| `message.MessageId` | The ID for duplicate checks. With RabbitMQ and Service Bus, it is empty if the publisher set none. |
| `message.Headers("name")` | A header in a Visual Basic project. Use `message.Headers["name"]` in C#. |
| `message.DeliveryCount` | The number of deliveries. It is empty if the broker does not count them. |

Settle each message in the same scope with **Acknowledge Message**, **Abandon Message** or
**Dead-letter Message**. A message that is still open when the scope ends is delivered again.

Take only as many messages as the job can finish in time. The broker gives a message to another
robot if the job takes too long. The limit depends on the broker.

## Failures and cancellation

A canceled activity leaves the messages with the broker. A broker error raises
`Super.Messaging.Activities.BrokerException`. If the broker does not answer within **Maximum wait**
plus the **Timeout** of the scope, the activity raises `System.TimeoutException`.

The first receive from Kafka also joins the consumer group, which takes a few seconds. That time
counts towards **Timeout**, not towards **Maximum wait**.

Activities in parallel branches of one scope take turns. A waiting receive delays the others.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:msg="clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="msg:BrokerMessage[]" Name="messages" />
  </Sequence.Variables>
  <msg:ReceiveMessages DisplayName="Private: Receive Messages" Source="orders" MaxMessages="10"
        MaxWait="00:00:10" Messages="[messages]" />
</Sequence>
```
