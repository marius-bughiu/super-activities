![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Messaging.ServiceBus.Activities

**Service Bus Connection** connects a UiPath workflow to Azure Service Bus. Inside it, publish
messages or receive them in small batches. Service Bus locks each message until the workflow
acknowledges it, and the scope renews the lock during long work. If the job fails first, the message
is delivered again.

## Receive a first batch

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency. Install this package in a Windows or cross-platform project.
   Super Initialize is not needed.
2. In the Azure portal, create a shared access policy with only the **Listen** right for the queue. Store
   its connection string as the password of an Orchestrator Credential asset.
3. Read the asset with **Get Credential** and bind the password to **Connection string** of **Service Bus
   Connection**.
4. Put **Receive Messages** into the scope and set **Source** to the queue. For a subscription, use
   `orders/Subscriptions/robots`.
5. Loop over the messages. Do the work, then use **Acknowledge Message** as the last step.

## What to know first

- All messaging activities are available. **Dead-letter Message** stores your reason in the message. **Peek
  Messages** looks at messages without taking them. Use `orders/$DeadLetterQueue` as **Source** to read dead letters.
- The scope renews locks for up to **Maximum processing time**, which is 30 minutes by default.
- Service Bus moves a message to the dead-letter queue after 10 deliveries by default.
- Sign-in with Microsoft Entra ID and receiving from queues that require sessions are not available yet.

The [messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md)
covers duplicates, stop requests, error codes and what stays out of the logs.

The package uses [Azure.Messaging.ServiceBus 7.20.1](https://www.nuget.org/packages/Azure.Messaging.ServiceBus/7.20.1).
The guide explains [why it is not the newest version](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md#packages-and-versions).
The automated tests replace the Azure client. A real namespace, Studio and a live Robot have not been
checked yet.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.ServiceBus.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
