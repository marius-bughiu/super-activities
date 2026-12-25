**Service Bus Connection** connects a workflow to Azure Service Bus. The activities inside it come from
`M.Super.Messaging.Activities`, which is installed with this package.

1. Create a shared access policy with only the **Listen** or **Send** right. Store its connection string as the
   password of an Orchestrator Credential asset.
2. Read the asset with **Get Credential** and bind the password to **Connection string**.
3. Put **Receive Messages** into the scope. Loop over the messages, do the work and use **Acknowledge
   Message** as the last step.

| Activity | With Service Bus |
| --- | --- |
| **Publish Message** | Sends to a queue or topic. **Key** becomes the session ID. |
| **Receive Messages** | Locks the messages of a queue or subscription. The scope renews the locks. |
| **Acknowledge Message** | Completes the message |
| **Abandon Message** | Returns the message to the queue |
| **Dead-letter Message** | Moves the message to the dead-letter queue with your reason |
| **Peek Messages** | Reads messages without locking them |

Sign-in with Microsoft Entra ID and receiving from queues that require sessions are not available yet. A real
namespace, Studio and a live Robot have not been checked. The
[messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md) covers
duplicates, long robot work, stop requests and error codes.
