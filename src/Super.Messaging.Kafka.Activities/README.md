![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Messaging.Kafka.Activities

**Kafka Connection** connects a UiPath workflow to Apache Kafka. Inside it, publish messages
or receive them in small batches. A message counts as done only after the workflow
acknowledges it. If the job fails first, the next job receives it again.

## Receive a first batch

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency. Install this package in a Windows or cross-platform project.
   Super Initialize is not needed.
2. Read the user name and password with **Get Credential**. Bind them to **Kafka
   Connection** and choose the **Authentication** of your cluster. TLS is on by default.
3. Set **Bootstrap servers**, such as `broker-1.example.org:9093`, and a **Group ID** that only
   this process uses.
4. Put **Receive Messages** into the scope and set **Source** to the topic.
5. Loop over the messages. Do the work, then use **Acknowledge Message** as the last step.

The [dispatcher sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/messaging-dispatcher)
adds one Orchestrator queue item per message.

## What to know first

- Kafka stores one position per partition. It moves only up to the first message that is still
  open, so later messages can come again. Use `MessageId` to detect duplicates.
- **Dead-letter Message** copies a message to another topic with the reason in a header. Kafka
  cannot return a single message or peek, so **Abandon Message** and **Peek Messages** stop with an
  error.
- While your workflow works on a batch, the scope keeps its partitions for up to **Maximum
  processing time**, which is 30 minutes by default.
- The first receive joins the consumer group, which takes a few seconds.

The [messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md)
covers stop requests, error codes, older brokers and what stays out of the logs.

## The native library

The Kafka client, [Confluent.Kafka](https://www.nuget.org/packages/Confluent.Kafka/2.16.0), needs a native
library. NuGet downloads 43 MB for it, which take about 110 MB on disk. There are builds for Windows
x64 and x86, Linux x64 and ARM64, and macOS. Windows on ARM is not supported.

The library contains its own OpenSSL. Updates of the operating system do not reach it, and it does
not follow the Windows FIPS policy. Read the
[decision record](https://github.com/marius-bughiu/super-activities/blob/main/docs/kafka-client.md) before you
use the package in a regulated environment.

The automated tests run on Windows and Linux with a simulated cluster. Loading the library in Studio or
on a live Robot has not been checked yet.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.Kafka.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
