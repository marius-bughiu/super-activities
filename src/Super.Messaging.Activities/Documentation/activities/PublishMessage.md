## Placement

Put **Publish Message** into a connection scope, such as **Kafka Connection**. Set
**Destination** to a topic, a queue or a RabbitMQ routing key.

- **Body** sends a string as UTF-8 text and a byte array as it is. Any other value becomes JSON.
  To pass on a received message, use its `Text` or `Body.ToArray()`.
- **Message ID** can stay empty. The activity then creates a GUID. Set your own ID, such as an
  order number, if receivers must recognize duplicates.
- **Key** is the Kafka key or the Service Bus session ID. RabbitMQ has no key. Leave it empty
  there and use **Headers**.
- **Headers** can carry your own `traceparent`. Otherwise the activity adds the current trace, if
  there is one. It copies the `tracestate` of this trace as it is, so keep sensitive data out of it.

## Failures and cancellation

The activity ends when the broker has confirmed the message. If the broker refuses it, the
activity raises `Super.Messaging.Activities.BrokerException`. Its `Code` names the error. If there
is no answer within the **Timeout** of the scope, it raises `System.TimeoutException`. Kafka
usually raises a `BrokerException` just before that, because its `Code` can name the cause. Outside
a connection scope, the activity raises `System.InvalidOperationException`.

A message can still have arrived after an error, a timeout or a cancellation. Publish it again with
the same **Message ID**, so that the receiver can detect the duplicate.

## Minimal XAML

```xml
<msg:PublishMessage
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:msg="clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities"
    DisplayName="Private: Publish Message" Destination="orders" MessageId="order-1"
    Body="[CObj(&quot;Synthetic order&quot;)]" />
```
