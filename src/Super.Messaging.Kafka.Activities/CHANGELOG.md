# M.Super.Messaging.Kafka.Activities

## Unreleased

- Add **Kafka Connection** with TLS and sign-in by Plain, SCRAM-SHA-256 or SCRAM-SHA-512. It uses
  Confluent.Kafka 2.16.0 with its [own OpenSSL](https://github.com/marius-bughiu/super-activities/blob/main/docs/kafka-client.md).
- Commit each partition only up to the last message without an open one before it.
- End a commit with the time limit of the scope. A cancellation does not wait for it.
- Keep the partitions during long work and give them up after **Maximum processing time**.
- Copy dead letters to a topic with the reason, and acknowledge the original after the copy is stored.
- Find the native library in the NuGet package folder if the workflow host does not.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.Kafka.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
