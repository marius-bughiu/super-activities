# M.Super.Extensions.Core

## Initial release

- Send no trace headers and create no HTTP client spans. A trace listener in the same
  process does not record Super's own requests.

- Support bounded folder asset listings and queue checks for the Config activities.

- Read Orchestrator jobs and assets with a shared HTTP client on the Robot or in a .NET tool.
