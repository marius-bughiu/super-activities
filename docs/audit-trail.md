# Keep a signed audit trail

`M.Super.Audit.Activities` can write the [security records](telemetry/security/1.2.0.md) of a job as a hash
chain. Every few records a key that the Robot cannot read signs the chain, and the signed part goes to storage
that nobody can change. `super audit verify` then finds a record that was changed, removed or reordered, and a
job that has no chain.

The trail is off until the operator of the machine turns it on. A project cannot turn it on, choose where it
goes or change its key. The trail never fails a job, and it delays the end of a workflow only up to a
[limit](#behavior-when-something-fails). Nothing here was tried against a live Azure tenant, AWS account or Robot.
See the [open checks](robot-compatibility.md#verify-the-audit-trail).

## What it proves

A valid chain proves that the holder of the signing key signed these records in this order and that none was
changed, removed or inserted since. With a [timestamp](#timestamps) it also proves that the signature existed at
that time. It does **not** prove these things:

- **That a record is true.** Code in the job runs with the rights of the job. It can write false records, skip Super,
  and ask the remote key to sign any digest while it runs. The key stays safe, but its signature then covers what
  that code wanted.
- **That unsigned records were not altered.** Until a checkpoint is signed, a local administrator or code under the
  Robot user can change or delete the local file. Short intervals make this window small. They do not close it.
- **That every job is there.** A job without a chain only shows up when you [compare with the
  job list](#find-jobs-without-a-chain).
- **That every chain of a job is there.** A chain names the one that its process started before it, and verify
  misses that one. Nothing names the last chain of a process. If somebody removes it as a whole and the job has another
  chain, verify finds that only when the other one ended with `suspended` or `released`.
- **The order between machines.** Each chain has an order of its own. The times come from the clock of the Robot.
- **That a project let everything in.** A project can leave out the package, **Super Initialize** or this extension in its
  allow-list, and then its jobs have no chain. Its activity map, rules, volume filters and
  capture level decide which steps are records. A broken value in its settings, for example for the outbound HTTP
  profile, can turn the trail off or stop the delivery. The operator can [set these for every
  process](security-events.md#keep-a-project-from-removing-events), with this extension in the allow-list. A variable for `Super.Extensions.OutboundHttp` fixes the network settings.
- **That a step had an effect.** The [limits](security-events.md#limits) of security events apply here too.

The rules on logging in [DORA's technical standards](https://eur-lex.europa.eu/eli/reg_del/2024/1774/oj)
(Article 12) and in the [EU AI Act](https://eur-lex.europa.eu/eli/reg/2024/1689/oj) (Articles 12 and 19) are a reason
to look at such a trail. This page is no legal advice, and the package makes no claim of compliance.

## Try it on one machine

This setup needs no cloud account. It is the **weaker mode**: the key is on the Robot, so any code under the
Robot user can sign with it, and the folder is not immutable.

1. Install `M.Super.Audit.Activities` directly in the process and put **Super Initialize** first. Under
   **Additional events** select **Run lifecycle** and **Activity faults**. If the project has an extension
   allow-list, add `Super.Audit.Activities.AuditTrailExtension`.
2. Put a certificate with a P-256 or RSA key into the personal store of the Robot user.
3. Create a folder for the trail that only the Robot user can write. Set these variables in the environment of the
   Robot and restart it, or use the [machine file](machine-configuration.md).

   ```text
   SUPER_AUDIT_TRAIL_ENABLED=true
   SUPER_AUDIT_TRAIL_DIRECTORY=C:\ProgramData\SuperActivities\audit
   SUPER_AUDIT_TRAIL_SIGNER=Certificate
   SUPER_AUDIT_TRAIL_KEY=0123456789ABCDEF0123456789ABCDEF01234567
   ```

4. Run the process, export the certificate without its private key as PEM and check the `sealed` folder.

   ```sh
   super audit verify C:\ProgramData\SuperActivities\audit\sealed --key certificate.pem
   ```

The [sample files](../samples/audit-trail/README.md) have complete settings for Azure and AWS.

## Settings

Add `Super.Audit.Trail.` to each name. In the environment, `Super.Audit.Trail.Azure.TenantId` is
`SUPER_AUDIT_TRAIL_AZURE_TENANT_ID`. All settings accept only the environment and the machine file. Anyone who can
set environment variables for the process in Orchestrator therefore counts as an operator.

| Name | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `false` | Turns the trail on |
| `Directory` | Required | Absolute local folder. Records wait here until they are delivered. |
| `MaxMegabytes` | 256 | Limit for waiting files, 1 to 10240. There can also be at most 10,000 of them. A full folder loses new records and leaves a [gap](#behavior-when-something-fails). |
| `CheckpointRecords` | 200 | Sign after this many records, 1 to 10000. A checkpoint also follows after 1 MiB. |
| `CheckpointSeconds` | 60 | Sign at the latest this long after the first unsigned record, 1 to 3600 |
| `FlushSeconds` | 5 | Longest wait at the end of a workflow, 1 to 60 |
| `CaptureInputs` | `false` | Adds [inputs as fingerprints](#inputs-and-personal-data) |
| `Signer` | Required | `KeyVault`, `Kms` or `Certificate` |
| `Key` | Required | Key Vault key identifier with its version, ARN of a KMS key, or thumbprint of a certificate |
| `Algorithm` | `ES256` | `ES256` for ECDSA with P-256 or `PS256` for RSA-PSS, both with SHA-256. A certificate decides this itself. |
| `MachineStore` | `false` | Look for certificates in the store of the machine |
| `TimestampUrl` | None | Address of an RFC 3161 time-stamping authority |
| `Azure.TenantId`, `Azure.ClientId` | None | Registered application. Without a tenant the trail uses the managed identity of the Azure VM, of App Service or of the server with Azure Arc. |
| `Azure.ClientSecret` | None | Secret of the application |
| `Azure.CertificateThumbprint` | None | Certificate of the application, instead of a secret |
| `Azure.CertificatePath`, `Azure.CertificatePassword` | None | The same as a PFX file |
| `Azure.Authority` | `https://login.microsoftonline.com` | Sign-in host of another Azure cloud |
| `Azure.ContainerUrl` | None | HTTPS address of a blob container |
| `Aws.AccessKeyId`, `Aws.SecretAccessKey`, `Aws.SessionToken` | None | Access key. Without one the trail uses the role of the EC2 instance. |
| `Aws.Bucket`, `Aws.Region`, `Aws.Prefix` | None | S3 bucket, its region and an optional folder |
| `Aws.RetentionDays` | Required with a bucket | Days for which S3 locks each object, 1 to 36500 |
| `LocalRetentionDays` | 30 | Age at which files in the `sealed` folder are deleted, 1 to 3650 |
| `EvidenceMegabytes`, `EvidenceSeconds` | 1024, 120 | Limits for [attached files](audit-evidence.md#settings) |

- **Secrets.** `Azure.ClientSecret`, `Azure.CertificatePassword`, `Aws.SecretAccessKey` and `Aws.SessionToken` come from
  the environment of the process. The **Credentials** input, Load Configuration and project settings cannot supply or
  replace them. A secret written into the machine file is ignored. A value such as `asset:AuditSecret` works only in a
  [custom host with its own asset provider](configuration.md). Super gets none from the UiPath Robot. A managed identity,
  a role or a certificate needs no such secret.
- **Destinations.** Set a container, a bucket or both. Without either, signed files go to `sealed` below the directory,
  with at most 10,000 files.
- **Network.** Every request uses the [outbound HTTP settings](outbound-http.md), so a proxy or CA file applies here
  too.
- **All robots.** A [signed policy](signed-policy.md#what-a-policy-can-set) can require the trail, forbid inputs, lower the
  checkpoint limits and raise the retention. A run without a working trail then reports a gap.
- **Mistakes.** One invalid setting turns the trail off for the run and logs `SUPER-D029`, without the value.

## Prepare the key and the storage

Create a separate identity for the Robots, for people who administer the key and for auditors. The identity of the
Robots needs the two permissions below and nothing else.

### Azure

| Resource | Permission | Not possible with it |
| --- | --- | --- |
| Key in Key Vault or Managed HSM | `Microsoft.KeyVault/vaults/keys/sign/action`, assigned on the key | Read, export, back up, change or delete the key |
| Blob container | `Microsoft.Storage/storageAccounts/blobServices/containers/blobs/add/action`, assigned on the container | Read, overwrite or delete a blob |

Use the custom roles of the sample, [sign](../samples/audit-trail/key-vault-role.json) and
[add](../samples/audit-trail/storage-role.json). The built-in role **Key Vault Crypto User** also
[allows](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles/security#key-vault-crypto-user)
backup, update, decryption and unwrapping, and **Storage Blob Data Contributor** allows deletion. Managed HSM has
[its own roles](https://learn.microsoft.com/en-us/azure/key-vault/managed-hsm/built-in-roles), so create one there
with only the sign action.

1. Create an EC key with the curve P-256 that allows only the operation `sign`. Give `Key` its full identifier with
   the version. After a rotation, change the setting and keep the old public key.
2. Create a container with a [time-based retention
   policy](https://learn.microsoft.com/en-us/azure/storage/blobs/immutable-container-level-worm-policies)
   and allow protected append writes for append blobs. Run a test job.
3. **Lock the policy.** An administrator can shorten or delete an unlocked policy, so it gives no protection against
   deletion by that person. A locked policy can only be extended, at most five times, and its append setting is
   fixed. Try the setup in a test container first, because you cannot undo this step.

The trail writes an append blob for each chain, `<chain ID>-0.jsonl`, and adds one block for each checkpoint. A long
chain continues in `<chain ID>-1.jsonl` at checkpoint 500, so that a blob stays below the 4 GiB that `super audit
verify` reads from one file. The retention time of a blob counts from its last block.

### AWS

| Resource | Permission | Not possible with it |
| --- | --- | --- |
| Asymmetric KMS key with the usage `SIGN_VERIFY` | `kms:Sign` | Read or export the key, change its policy or delete it |
| Bucket | `s3:PutObject` and `s3:PutObjectRetention` on the prefix | Read or delete an object, or shorten its retention |

Start from the sample policies for the [key](../samples/audit-trail/kms-key-policy.json) and the
[bucket](../samples/audit-trail/s3-writer-policy.json). The private half of a KMS key
[never leaves the service unencrypted](https://docs.aws.amazon.com/kms/latest/developerguide/symmetric-asymmetric.html).

1. Create a key with the specification `ECC_NIST_P256`. Use the ARN of the key, because an alias can move to another
   key.
2. Create a bucket with [Object Lock](https://docs.aws.amazon.com/AmazonS3/latest/userguide/object-lock.html), which
   turns on versioning.
3. Set `Aws.RetentionDays`. The trail locks each object in **compliance mode**. Until that date nobody can delete the
   version or shorten the time, not even the root user. Test with one day.

The trail writes one object for each checkpoint, `<prefix>/<chain ID>/00000001.jsonl`, and never replaces one.
`super audit verify` ignores a second identical copy, so a repeated request does no harm.

### Timestamps

`TimestampUrl` names an authority that follows [RFC 3161](https://www.rfc-editor.org/rfc/rfc3161). Each checkpoint then
has a token over its signature. This is the only time in the trail that does not depend on the Robot. The authority
receives a digest and nothing else. If it does not answer within half of `FlushSeconds`, and at most five seconds, the
checkpoint is sent without a token and `super audit verify --timestamp-ca` reports it. The trail then does not ask again
for 30 seconds, so more checkpoints can lack a token. An authority that refuses at once is asked again for the next checkpoint.

## What the chain holds

- The start of the chain with the job, the process, the machine and the [part](#which-chain-a-record-belongs-to) of
  the workflow.
- The [activities](security-events.md#what-is-recorded) that the forwarder also classifies, with the same
  [activity map](security-events.md#change-what-counts-as-an-event). M.Super.Siem.Activities is not needed for this.
  If it is installed, both write their own copy of an activity with different IDs.
- Business events from [**Send Security Event**](security-events.md#record-business-events) and
  [AI records](ai-audit-records.md) that the workflow reports. They also arrive while the forwarder is off. The project
  setting **Business properties** lists the properties that may be recorded. Such a record has the same `security.id`
  here and in the forwarder's files.
- [Evidence](audit-evidence.md) from **Seal Evidence** and **Attach Evidence File**. Other destinations do not get it.
- Problems with the operator's [signed policy](signed-policy.md#read-the-reports). Every record also names the policy.
- `ai.budget` and `ai.usage` with the [AI usage](ai-usage.md) of the run, if M.Super.Governance.Activities is installed.
- Each fault with the class of the exception and never its message, and the start and end of the run.
- The [job provenance](job-provenance.md): package hash, signer and the loaded assemblies with their SHA-256.

Telemetry is not in the chain. That is Track Event, `SuperCode.Track`, [custom spans](custom-spans.md) and
[run summaries](run-summary.md). **Send Splunk Event** and **Test Security Sink** leave no record there, and
[`super guard`](agent-guard.md#audit-records) keeps its decisions in files of its own.

**Run lifecycle** and **Activity faults** must be selected on **Super Initialize** for the start, the end and the
faults.
Without them the log has `SUPER-D010`, and only the last checkpoint says how the chain ended.

### Inputs and personal data

By default no input is recorded. With `CaptureInputs`, the [redaction policy](redaction-policy.md) decides:

- The policy needs the mode `hmac` and a key. Without a key there are no inputs in the trail.
- An input becomes a fingerprint, `[hmac:` plus 64 hexadecimal digits plus `]`. It is the HMAC-SHA-256 of the UTF-8 bytes
  of the whole original text, before any length limit or [detector](redaction-policy.md). Two equal values have the same
  fingerprint, so you can find a known customer number again without storing it. Anyone with the key can test a guess.
- Numbers, dates and other simple values use their invariant text. Lists, tables, secure strings and other objects have no
  fingerprint. Neither has a text that contains a credential of the run or a [secret of the workflow](secret-masking.md), a
  text with more than 1,000,000 characters or an input that a sensitive name hides.
- An input that an [activity rule](activity-rules.md) of the project lists is stored as readable, filtered text. This
  is the
  allow-list. As soon as the project has rules, inputs that no rule lists are left out.
- The asset name and folder of a credential or asset step are readable, as in security events. The value never is.

Immutable storage and the right to erasure conflict, because nobody can delete one record before its time. Keep
personal data out of labels, business properties, display names and allowed inputs. `user.name` and `host.name` are in
every record. Use
[pseudonyms](redaction-policy.md) and choose a retention time you can justify. Deleting the HMAC key makes
fingerprints useless for
tests of a guess. Envelope encryption with a key to destroy is the topic of [issue
#58](https://github.com/marius-bughiu/super-activities/issues/58).

### Which chain a record belongs to

There is one chain for each part of a workflow instance in one process. All chains of a job have the same `job.key`.

| Case | Chain |
| --- | --- |
| Parallel branches, Invoke Workflow File in the same process | The chain of the calling workflow, in the order in which Super saw the events |
| [Suspended job](workflow-attachment.md#segments) | One chain for each part. `run.segment` counts them and `workflow.instance.id` connects them. `super audit verify` reports a part that is missing before or after another one. |
| Isolated child workflow | A chain of its own if the child runs **Super Initialize**, with `audit.child_executor` set to `true` where the Robot reports it. Without it the child leaves nothing. |
| Several workflows of one job in one process | One chain for each. `audit.previous_chain_id` names the one that started before it. |
| **Super Initialize** in a workflow whose host already attached Super | The first chain ends with `released` and a second one continues |
| Coded workflow with the [adapter](coded-workflows.md) | A chain for each run |

`super audit verify` compares jobs and not workflows. If an isolated child wrote no chain but its parent did, nothing
is reported.

## Behavior when something fails

| Event | Result |
| --- | --- |
| The key or the storage does not answer | Signed or unsigned files wait in the directory. The run tries again every 30 seconds, also with files that an earlier run left. Its own files go first. At its end it waits up to `FlushSeconds` and logs `SUPER-D030`. A later run with the trail on this machine delivers the rest. |
| One of two destinations fails | The other one still gets every checkpoint. The files stay in the directory until both have them. |
| The process ends early | The next run adds a checkpoint with the end `abandoned` and signs it. Verify reports it, because nobody watched the file in between. |
| The operator permits [no run without the policy](signed-policy.md#cache-and-outages), and there is none | The job fails in **Super Initialize**. Its chain has the policy event and no end, and Verify reports `open`. |
| The disk is full, or the folder reached `MaxMegabytes` or 10,000 files | The job continues. The chain gets an `audit.gap` record with the number of lost records as soon as it can write again. Without another chance the chain has no end, or the job has no chain. |
| More events than the queue of 2,048 records can hold, or a record above 64 KiB | The same gap record, and `SUPER-D030` in the log |
| More than 64 checkpoints wait for a slow key or storage | The run sends 64 of them first and leaves the others in the directory, with `SUPER-D030` in the log. It tries these again every 30 seconds, and a later run delivers what is left. |
| Someone deletes local files before they were sent | The chain has a missing or no last part. If the files held a whole chain, the [limits above](#what-it-proves) apply. |

Verify reports all of these, except for a whole chain within those limits. Records are written to disk within about a second of the event and then flushed. The trail
never deletes a waiting file to make room, so check the directory on a machine that no longer runs jobs. One user
owns these files. Jobs of another user on the same machine need another directory.

## Verify a trail

Download the storage with the identity of an auditor, and the public key from the key service. Do not take the public
key from the Robot.

```sh
# Azure
az storage blob download-batch --auth-mode login --account-name samplestorage -s robot-audit -d trail
az keyvault key download --id https://sample-vault.vault.azure.net/keys/robot-audit/0123456789abcdef0123456789abcdef -e PEM -f key.pem

# AWS
aws s3 sync s3://sample-robot-audit/production trail
aws kms get-public-key --key-id 1234abcd-12ab-34cd-56ef-1234567890ab --output text --query PublicKey | base64 --decode > key.der
openssl ec -pubin -inform DER -in key.der -out key.pem

super audit verify trail --key key.pem
```

Repeat `--key` for each key that was in use. A key that you pass is trusted, whatever name the file gives for it.
`--timestamp-ca` requires a valid
timestamp on each checkpoint, from an authority below the CA certificates in that file. It does not check revocation.
`--json`
writes the same result for a program. The exit code is 0 for complete chains, 1 for a problem and 2 if the check could
not run.

The command reads each file at least twice and holds one signed part at a time in memory, so a trail can be much larger
than the memory of the machine. Check a finished download. If a file changes in the meantime, the command says so and
ends with exit code 2.

| Finding | Meaning |
| --- | --- |
| `changed` | The first record that does not fit, with its chain, position, file and line. If one of two records was changed and no trusted signature shows which, the message names both. Super judges nothing after it. |
| `missing` | Records are gone before this one, a part of a suspended workflow has no chain, or an earlier chain of the same process is not here |
| `unsigned` | No signed checkpoint covers the chain from this record on |
| `signature` | None of your keys made the signature, or it belongs to another checkpoint. Then the signature or a record since the last valid one was changed. |
| `timestamp` | A token is missing or invalid. Only with `--timestamp-ca`. |
| `gap` | The Robot itself reported lost records |
| `open` | The chain has no end. The job still runs, its process ended early or somebody removed the end. |
| `abandoned` | A later run signed what an ended process left on the disk |
| `no_chain` | A job ran and has no chain |
| `unknown_job` | A chain names a job that is not among the compared ones. This is a note. |
| `evidence_changed`, `evidence_missing`, `unknown_evidence` | An [attached file](audit-evidence.md#verify-the-evidence) is another one, is not here or has no record. The last one is a note. |

### Find jobs without a chain

Save the jobs of a folder and compare.

```sh
super jobs --deployment cloud --organization acme --tenant operations \
  --auth external --scope OR.Default --folder-path Finance > jobs.json
super audit verify trail --key key.pem --jobs jobs.json --from-job 120034
```

`super jobs` always lists the whole folder, so download the trail from the first compared job on. `--from-job` leaves out
jobs with a lower ID, such as those from before the trail was turned on. `--to-job` leaves out jobs with a higher ID, for
example those that started after the download. Take both IDs from the saved list. A range without any listed job is
an error.

`--orchestrator` does both in one step. Put the options of [`super jobs`](cli.md#list-orchestrator-jobs) after it, at
the end.
A list is refused if its count is not the number of its jobs or if it has a job twice, because a job that is missing
there would never be missed here. Pending jobs do not need a chain. A job that is still active gets a note instead of
a problem. This compares jobs only. A job with one chain counts as covered, whatever became of its [other
chains](#what-it-proves).
Take the list with an identity that cannot delete jobs, and as often as your Orchestrator retention requires.

## Formats

Other tools can check a trail with this section. The three building blocks are internal code of this repository, and
later features reuse them.

### Canonical JSON

Digests cover [RFC 8785](https://www.rfc-editor.org/rfc/rfc8785), the JSON Canonicalization Scheme, as UTF-8 without a
line break: no spaces, fields sorted by
their UTF-16 code units, the shortest escapes and the number format of ECMAScript. Super refuses a repeated field
name, half a surrogate pair, a number outside the range
of a double and more than 64 levels. The [code](../src/Shared/Chain/CanonicalJson.cs) is tested with the vectors of
the RFC. In a chain, each line in the file already has this form,
so verify hashes the bytes it reads and refuses a line in any other form.

### Records and checkpoints

A file has one JSON object per line. Each record is a [security record](telemetry/security/1.2.0.md#audit-chains) with
four more fields:

```text
audit.chain.id               GUID of the chain
audit.chain.sequence         0 for the first record, then one more for each
audit.chain.previous_sha256  SHA-256 of the canonical line before it, 64 lowercase hexadecimal digits, absent on the first one
audit.chain.checkpoint       the checkpoint that covers this record, such as checkpoint-0001
```

After the event `audit.checkpoint` follows a **signature line**. It is not a record of the chain. Its fields start
with `io.github.marius_bughiu.super.audit.signature.`:

| Field | Value |
| --- | --- |
| `algorithm` | `ES256` or `PS256` |
| `key_id` | Identifier of the key |
| `time` | UTC time on the Robot |
| `checkpoint_sha256` | Digest of the line before it, which covers every earlier record of the chain |
| `value` | Base64 signature over the SHA-256 of the canonical JSON of the four fields above. ES256 has the two 32-byte numbers r and s, PS256 a 32-byte salt. |
| `timestamp_token` | Optional base64 RFC 3161 token over the SHA-256 of the signature bytes |

### Local segments

A segment is an append-only file `super-audit-<UTC time>-<GUID>.jsonl` with complete lines.
[SegmentStore](../src/Super.Extensions/SegmentStore.cs) handles it for any producer:

- The writer keeps the file open until it is delivered and then deletes it. A file that nobody has open belongs to a
  process that ended, and the next run can take it over.
- Each append is flushed to the disk. A partial last line of a crashed process does not count and is overwritten by
  the next append.
- After the last line a file can have marks of `#` and 16 hexadecimal digits. Each is a digest of a destination that already
  has the segment. A later run sends it only to the others. Marks do not wait for the disk. After a power failure such a
  destination can get the segment again.
- Files are private to the current user, as described in the [file inventory](security/local-artifacts.md#audit-trail).
- A full store is an error for the writer. It counts its files after it created a new one and removes that one if there
  are too many. Processes that start one at the same moment can all be refused, but none deletes the file of another.

### Remote signers

[`IDigestSigner`](../src/Shared/Cloud/DigestSigners.cs) takes a SHA-256 digest and returns a signature, with a fixed
key ID and algorithm. The Key Vault signer calls
[Sign](https://learn.microsoft.com/en-us/rest/api/keyvault/keys/sign/sign) and the KMS signer calls
[Sign](https://docs.aws.amazon.com/kms/latest/APIReference/API_Sign.html) with
the message type `DIGEST`. Both check that the answer names the requested key. The private key never reaches the
Robot. AWS requests use
[Signature Version 4](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_sigv.html) from [one
file](../src/Shared/Cloud/AwsSignature.cs), tested with the vectors that AWS publishes. The algorithms are in the
[cryptography inventory](security/cryptography.md), and none of them conflicts with the Windows FIPS policy. That was
[not tried on such a machine](robot-compatibility.md#verify-the-audit-trail).
