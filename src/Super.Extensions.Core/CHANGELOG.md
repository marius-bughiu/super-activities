# M.Super.Extensions.Core

## Initial release

- Read a text asset without a Robot ID with `GetTextAssetAsync` and a file of a storage bucket with `ReadBucketFileAsync`.
  See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator.md#read-a-text-asset-or-a-bucket-file).

- Page through audit entries and jobs by time and replace the value of a text asset for the
  [Orchestrator forwarder](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md). These methods are internal.

- Send no trace headers and create no HTTP client spans. A trace listener in the same
  process does not record Super's own requests.

- Read folders, their accounts and the names of their assets for the access report of the CLI.

- Support bounded folder asset listings and queue checks for the Config activities.

- Read Orchestrator jobs and assets with a shared HTTP client on the Robot or in a .NET tool.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.Core.md)
  that lists the connections, data, local files, secrets and permissions of this package.
