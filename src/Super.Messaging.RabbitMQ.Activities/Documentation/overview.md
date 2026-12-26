**RabbitMQ Connection** connects a workflow to RabbitMQ. The activities inside it come from
`M.Super.Messaging.Activities`, which is installed with this package.

1. Read the user name and password with **Get Credential**.
2. Set **Host** and **Virtual host**. TLS is on by default.
3. Put **Receive Messages** into the scope. Loop over the messages, do the work and use **Acknowledge
   Message** as the last step.

| Activity | With RabbitMQ |
| --- | --- |
| **Publish Message** | Sends to the **Exchange** of the scope with **Destination** as the routing key, and waits for the confirmation |
| **Receive Messages** | Reads a queue |
| **Acknowledge Message** | Removes the message from the queue |
| **Abandon Message** | Returns the message to the queue |
| **Dead-letter Message** | Sends a copy with the reason to the **Dead-letter exchange**, if you set one |
| **Peek Messages** | Not available. It stops with an error. |

TLS, Studio and a live Robot have not been checked yet. The
[messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md) covers
duplicates, long robot work, stop requests and error codes.
