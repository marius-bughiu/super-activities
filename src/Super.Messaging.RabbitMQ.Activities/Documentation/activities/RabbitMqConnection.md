## Placement

Put the messaging activities into **Body**. The scope connects when it starts and closes the connection
when Body ends, fails or is canceled. Open messages then return to the queue.

- **Host** is the DNS name of the broker. It must match the server certificate, and the operating system must
  trust that certificate. Leave **Port** empty for 5671, or 5672 without TLS.
- **Virtual host** is `/` if you leave it empty.
- Get **Username** and **Password** from **Get Credential**. RabbitMQ allows the user `guest` only on the
  broker's own machine by default.
- **Exchange** is used by **Publish Message**. Leave it empty to send straight to a queue. **Destination** is then
  the name of the queue.
- **Dead-letter exchange** turns on **Dead-letter Message**. The exchange must exist. Bind a queue that accepts the
  original routing keys, for example with a fanout exchange.

## Failures and cancellation

A refused connection raises `Super.Messaging.Activities.BrokerException`. Its `Code` helps to find the cause.

| Code | Check |
| --- | --- |
| `ACCESS_REFUSED` | User and password |
| `530 NOT_ALLOWED` | The virtual host and the user's rights to it. The first activity in Body reports this. |
| `404 NOT_FOUND` | The name of the queue or exchange |
| `406 PRECONDITION_FAILED` | How long the message was open. The broker takes it back after 30 minutes by default. From **Publish Message**, it means that the message is larger than the broker allows. |
| `NO_ROUTE` | No queue is bound for this routing key. The message was not stored. |
| `TLS` | The certificate of the broker, and whether the port uses TLS |

The scope does not reconnect. After a lost connection, the next activity fails and the broker delivers the open
messages again.

A job cannot be suspended inside the scope. Move **Wait for Job and Resume** and similar activities before or
after it. In the Main workflow of an Orchestration Process, use the scope inside a **No Persist Scope**.

## Minimal XAML

Fill the variable with **Get Credential** or another protected source before the scope.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:rabbit="clr-namespace:Super.Messaging.RabbitMQ.Activities;assembly=Super.Messaging.RabbitMQ.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="password" />
  </Sequence.Variables>
  <rabbit:RabbitMqConnection DisplayName="Private: RabbitMQ Connection" Host="broker.example.org"
      Username="orders-robot" Password="[password]">
    <rabbit:RabbitMqConnection.Body>
      <ActivityAction>
        <Sequence DisplayName="Private: Receive and work" />
      </ActivityAction>
    </rabbit:RabbitMqConnection.Body>
  </rabbit:RabbitMqConnection>
</Sequence>
```
