**Kafka Connection** connects a workflow to Apache Kafka. The activities inside it come from
`M.Super.Messaging.Activities`, which is installed with this package.

1. Read the user name and password with **Get Credential**.
2. Set **Bootstrap servers**, **Authentication** and a **Group ID** that only this process uses.
3. Put **Receive Messages** into the scope. Loop over the messages, do the work and use **Acknowledge
   Message** as the last step.

| Activity | With Kafka |
| --- | --- |
| **Publish Message** | Waits until all replicas that are in sync have the message |
| **Receive Messages** | Needs a **Group ID** |
| **Acknowledge Message** | Moves the position of the partition up to the first open message |
| **Dead-letter Message** | Copies the message to another topic and adds the reason as a header |
| **Abandon Message** and **Peek Messages** | Not available. They stop with an error. |

The client uses a native library for Windows x64 and x86, Linux x64 and ARM64, and macOS. Loading it
in Studio or on a live Robot has not been checked yet. The library contains its own OpenSSL, which
operating system updates do not reach. See the
[decision record](https://github.com/marius-bughiu/super-activities/blob/main/docs/kafka-client.md).

The [messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md) covers
duplicates, long robot work, stop requests and error codes.
