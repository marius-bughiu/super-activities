![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Extensions.Core

Read Orchestrator job and asset data from a .NET application without loading a
workflow engine. The client shares the [outbound HTTP profile](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md)
used by Super's Robot integrations. See the [Orchestrator guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator.md)
for deployment profiles, credentials, folder selection and paging.

Use `OrchestratorClient.WithExternalApplication` with a trusted deployment,
an `IConfigurationResolver` and an authorized scope. Read a complete job listing
with `ListJobsAsync` or one text, integer or Boolean asset with
`GetRobotAssetAsync`. `GetTextAssetAsync` reads a text asset with one value for all robots
and `ReadBucketFileAsync` a file from a storage bucket. Dispose the client after outstanding reads complete.
For the Robot's own credentials use `SuperExtensions.OrchestratorForRunAsync`
from [M.Super.Extensions](https://github.com/marius-bughiu/super-activities/tree/main/src/Super.Extensions).

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.Core.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
