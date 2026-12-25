# M.Super.Messaging.Activities

Activities to [publish, receive and settle messages](../messaging.md). They need one of the packages for a broker.

## Destinations

None on its own. The package has no network code. The connection comes from
[Kafka](M.Super.Messaging.Kafka.Activities.md), [RabbitMQ](M.Super.Messaging.RabbitMQ.Activities.md) or
[Service Bus](M.Super.Messaging.ServiceBus.Activities.md).

## Data

- **Publish Message** passes the body, key, IDs and headers of the step to the broker. It adds the header `traceparent`
  if the job has a trace. It holds the trace ID, a span ID and flags.
- It also adds `tracestate` if the trace has one. **This is text that another system or the caller of the job chose.** The activity copies
  it without a check or a filter, so nobody should put a secret or personal data into it. Set `traceparent` in **Headers** to
  send neither value of the job.
- **Receive Messages** and **Peek Messages** return messages to the workflow. This is text from outside.
- The package writes nothing to the Robot log. A `BrokerException` names the operation and the kind of failure, without the
  message, the address or the user.
- Super's [argument capture](../telemetry-capture.md) skips the connection scope and everything inside it.

## Local files

None.

## Secrets

None. The packages for the brokers take the credentials.

## Permissions

None beyond those of the job.

## Cryptography

None.

## When it fails

It fails closed. A broker that does not confirm raises an error, and the workflow decides what to do. A message that a job received
and did not acknowledge comes back, so a job can see it twice. `SUPER_DISABLED` does
[not turn it off](../configuration.md#start-with-the-two-operations-switches).
