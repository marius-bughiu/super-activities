# M.Super.Messaging.Activities

## Unreleased

- Add **Publish Message**, **Receive Messages**, **Acknowledge Message**, **Abandon Message**,
  **Dead-letter Message** and **Peek Messages**. They use the connection scope around them. An
  operation that the broker does not support fails before any network call.
- Add `BrokerConnection`, `BrokerSession` and `BrokerCapabilities` for the
  [broker packages](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md#add-another-broker).
- Reject **Persist** and UiPath's activities that suspend the job inside a connection scope, before it connects.
- Refuse further calls through a connection whose client does not stop a canceled call within 5 seconds.
- Send the current W3C trace context with each published message.
- Keep payloads and credentials out of Super's argument capture.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
