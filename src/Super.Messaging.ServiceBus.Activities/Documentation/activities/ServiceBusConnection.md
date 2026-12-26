## Placement

Put the messaging activities into **Body**. The scope closes the connection when Body ends, fails or is
canceled, and returns the open messages to the queue.

- **Connection string** comes from a shared access policy of the namespace, queue or topic. Give the policy only
  the **Send** or **Listen** right. Store the string as the password of a Credential asset and read it with
  **Get Credential**. A string with `EntityPath` works only with that queue or topic.
- **Use WebSockets** connects through port 443 if a firewall blocks port 5671.

**Source** of **Receive Messages** can be a queue such as `orders`, a subscription such as
`orders/Subscriptions/robots`, or either of them with `/$DeadLetterQueue` at the end.

## Long work

Service Bus locks a message for one minute by default. The scope renews the lock until you settle the message
or **Maximum processing time** has passed. Raise it if one batch takes longer than 30 minutes. Zero turns
renewal off. The renewal compares the end of the lock with the clock of the Robot, so keep that clock correct.

## Failures and cancellation

The scope connects when its first activity runs. That activity raises
`Super.Messaging.Activities.BrokerException`. Its `Code` helps to find the cause.

| Code | Check |
| --- | --- |
| `Unauthorized` | The policy, its key and its rights |
| `MessagingEntityNotFound` | The name of the queue, topic or subscription |
| `ServiceCommunicationProblem` | The network and the firewall. Try **Use WebSockets**. |
| `MessageLockLost` | The work took longer than the lock. The message is delivered again. |
| `InvalidOperation` | The queue or subscription requires sessions, which is not supported |

A job cannot be suspended inside the scope. Move **Wait for Job and Resume** and similar activities before or
after it. In the Main workflow of an Orchestration Process, use the scope inside a **No Persist Scope**.

After a killed job, a message comes back when its lock expires.

## Minimal XAML

Fill the variable with **Get Credential** or another protected source before the scope.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:bus="clr-namespace:Super.Messaging.ServiceBus.Activities;assembly=Super.Messaging.ServiceBus.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
  </Sequence.Variables>
  <bus:ServiceBusConnection DisplayName="Private: Service Bus Connection" ConnectionString="[connection]">
    <bus:ServiceBusConnection.Body>
      <ActivityAction>
        <Sequence DisplayName="Private: Receive and work" />
      </ActivityAction>
    </bus:ServiceBusConnection.Body>
  </bus:ServiceBusConnection>
</Sequence>
```
