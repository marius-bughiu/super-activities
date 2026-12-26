# M.Super.Audit.Activities

This package records which process package and which DLLs ran in a job. Installing it and running **Super
Initialize** starts the collection. **Write AI Audit Record** adds a record about a model call. The operator can also turn on
a [signed audit trail](../audit-trail.md). It is off by default.

## Destinations

Records about the package and AI calls go to the sinks in the project, such as
[Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages). Without a sink they do not leave the job.

The audit trail connects only after the operator sets `SUPER_AUDIT_TRAIL_ENABLED=true`, and only to the services in the
operator's settings:

| Destination | When | What is sent |
| --- | --- | --- |
| The key in Azure Key Vault or Managed HSM, such as `https://<name>.vault.azure.net` | The signer is `KeyVault` | A SHA-256 digest |
| AWS KMS in the region of the key | The signer is `Kms` | A SHA-256 digest |
| Your Azure blob container | `Azure.ContainerUrl` is set | The records and the files of **Attach Evidence File** |
| Your S3 bucket | `Aws.Bucket` is set | The same |
| `https://login.microsoftonline.com`, or the host in `Azure.Authority` | The trail has a tenant and an application | Tenant ID, client ID and a client secret or a signed assertion. The scope for a container names `https://storage.azure.com`, which gets no request. |
| `http://169.254.169.254`, the metadata address of the virtual machine, or for Azure the address in `IDENTITY_ENDPOINT` | There is no tenant for Azure, or no access key for AWS | A request for a token or for the keys of the role. App Service also expects the key in `IDENTITY_HEADER`. With the agent of Azure Arc, which sets `IMDS_ENDPOINT`, the address must be on the same computer, and Super reads a key file of the agent. |
| The time-stamping authority in `TimestampUrl` | The setting has an address | A SHA-256 digest and a random number |

These requests use the [network settings](../outbound-http.md). None goes to a service of the Super project.

## Data

| Record | Fields |
| --- | --- |
| `job.provenance`, once at the start | Job, workflow and trace IDs, process name and version, **machine name**, operating system, versions of .NET, Robot, workflow engine and Super, and the package ID, version, SHA-256, signature state and signer fingerprint |
| `job.provenance.assembly`, once per DLL | Name, version, public key token and SHA-256 |
| `job.provenance.drift`, on a difference from the expected list | Counts of added, removed and changed DLLs |

The [guide](../job-provenance.md#read-the-records) shows the format. **Get Job Provenance** returns the same data to the
workflow. The records leave out the account name, project paths and the text of the expected list.

- An [AI record](../ai-audit-records.md) has the model, tokens, times and the outcome. It has keyed hashes of the prompt and
  the answer only if a redaction key is set, and the texts only if the project turns on **AI text previews**.
- The audit trail has the [security records](../telemetry/security/1.2.0.md) of the job, with **machine name** and **user name** in each one.
  Inputs are left out. With `SUPER_AUDIT_TRAIL_CAPTURE_INPUTS=true` they are [fingerprints](../audit-trail.md#inputs-and-personal-data).
- **Seal Evidence** adds keyed hashes of its values to the trail and never the values. **Attach Evidence File** stores an unchanged copy of
  a file that the workflow names, with its name, size and SHA-256 in the trail. See [evidence](../audit-evidence.md).
- Storage that nobody can change also keeps personal data that nobody can delete before the end of the retention. Decide about
  the retention first.

## Local files

The audit trail keeps `super-audit-*.jsonl` in a folder of the operator until every destination has the records. Without a container
or bucket the signed files stay in `sealed` below it. See [audit trail](local-artifacts.md#audit-trail).

**Attach Evidence File** keeps a copy of the file in `evidence` below the folder until every destination has it. See
[evidence files](local-artifacts.md#evidence-files).

Without the trail the package writes no file. It reads the DLLs of the job, the `project.json` of the extracted project and the `.nupkg` file next to it.

## Secrets

Only the audit trail has some. They come from the environment. Super ignores them in projects, inputs and the machine file:

- `SUPER_AUDIT_TRAIL_AZURE_CLIENT_SECRET` and `SUPER_AUDIT_TRAIL_AZURE_CERTIFICATE_PASSWORD`
- `SUPER_AUDIT_TRAIL_AWS_SECRET_ACCESS_KEY` and `SUPER_AUDIT_TRAIL_AWS_SESSION_TOKEN`

With a managed identity or the role of a virtual machine you need none of them. The private key of the chain stays in the key
service. With the signer `Certificate` it is on the Robot, where code of the job can use it.

## Permissions

- Read access to the project folder and the package folder, which the job needs anyway.
- **Attach Evidence File** reads the file that the workflow names.
- For the trail, the account that runs the job creates, appends to and deletes files in the folder.
- In Azure, only [sign with the key and add blobs](../audit-trail.md#azure). In AWS, only
  [sign, put an object and set its retention](../audit-trail.md#aws). The Robot then cannot change or delete what it stored.

## Cryptography

SHA-256 for the digests. A CMS parser reads who signed the package but **does not check the signature**. The state
`signed-unverified` says so. The [Robot's own check](host-hardening.md#super-h006) does that job.

The audit trail links its records with SHA-256 and signs them with ECDSA or RSA, in the key service or with a certificate on the
Robot. An SHA-1 thumbprint only finds a certificate in its store. PKCS#12 opens a certificate file for Azure. HMAC-SHA-256 signs
requests to AWS and makes the fingerprints of inputs and of sealed values. Each attached file has an SHA-256. A CMS parser checks the answer of the time-stamping authority, which gets
Random numbers as a nonce. See the [inventory](cryptography.md#inventory).

## When it fails

It fails open. The job continues, and a file that cannot be read has no digest. **Get Job Provenance** raises an error if
the collector is not active. A record can get lost on its way to a sink, so a missing record proves nothing.

The audit trail also fails open. If a setting is wrong, it is off for the run with the code `SUPER-D029`. If a service cannot be
reached, the records wait on disk for the next job. If the disk is full, the chain has a record of the gap. The end of a workflow
waits up to five seconds. **Attach Evidence File** waits up to two minutes for the storage by default. If it cannot be reached, the
file waits on disk. The step fails only if its file cannot be opened or is too large, a text is not valid or **Require record** is on. **Code in the job can write false records and ask the key service to sign them.** Read
[what the trail proves](../audit-trail.md#what-it-proves).
