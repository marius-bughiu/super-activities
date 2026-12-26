# Keep evidence of a control

A robot that reconciles accounts or prepares an approval is part of a control. An auditor later asks what the robot
checked, what it decided and which document it produced. Two activities in `M.Super.Audit.Activities` put that into the
signed [audit trail](audit-trail.md) of the job:

- **Seal Evidence** records keyed hashes of named inputs and outputs. The record never has a value.
- **Attach Evidence File** stores a copy of a file next to the trail and records its SHA-256.

`super audit verify` checks the records with the rest of the chain and compares each stored file with its record.

Both activities need an audit trail that the operator of the machine turned on. Without one they record nothing, set
their result to False and write `SUPER-D058` to the log. Nothing here was tried against a live Azure tenant, AWS account or
Robot. See the [open checks](robot-compatibility.md#verify-evidence).

## Set it up

1. Turn on the [audit trail](audit-trail.md#try-it-on-one-machine) on the machine.
2. For **Seal Evidence**, set a [redaction policy](redaction-policy.md) with the mode `hmac` and its key.
3. Start the workflow with **Super Initialize**. Add **Seal Evidence** after the decision and **Attach Evidence File**
   after the step that writes the report.
4. Run the job, download the storage and [verify it](#verify-the-evidence).

Turn on **Require record** if the job must not go on without evidence. The step then fails with
`InvalidOperationException`. It is off by default, as a problem of the trail never fails a job.

## Common controls

| Control | Seal Evidence | Attach Evidence File |
| --- | --- | --- |
| Reconciliation | Both totals and the number of rows as inputs, the difference and the result as outputs | The list of differences |
| Approval | Request number and amount as inputs, the decision and the approver's ID as outputs | The signed form or the message with the approval |
| Entry into a system without an interface | The values that the robot typed | A screenshot of the confirmation |
| Periodic access review | Number of accounts and the date of the export | The export |

Use the same **Control ID** as in your own list of controls. Then one search in the records finds each run of a control.
These activities make no claim of compliance with a law or a standard.

## Keyed hashes

A plain hash of an amount, a date or a yes takes only a few guesses. **Seal Evidence** therefore uses the
HMAC-SHA-256 of the [redaction policy](redaction-policy.md), in the same form as **Hash for Join** in
[M.Super.DataProtection.Activities](data-protection.md). To check a claimed value later, hash it with the same key and compare.

- Whoever has the key can test guesses. Keep it away from readers of the trail.
- Two equal values have the same hash with the same key. A reader without the key sees that two answers are equal, but not which
  answer it is.
- Numbers, dates and other simple values use their invariant text. A decimal keeps its trailing zeros, so 5 and 5.0 are different.
- Nothing and an empty text have the same hash.
- A list, a table, a secure string or another object has no hash. Convert it to text first, for example to JSON. A text that contains a
  credential of the run or a [secret of the workflow](secret-masking.md), a text with more than 1,000,000 characters and a value with a
  [sensitive name](telemetry-capture.md) such as `Password` have no hash either.

A value without a hash is `null` in the record, and `hash_state` is `partial`. Without a key it is `no_key`. **Sealed** is then False and
the log has `SUPER-D058`. The record is still there, so an auditor sees that the control ran without proof of its values.

An activity takes up to 25 inputs and 25 outputs. A name starts with a letter and has up to 64 letters, digits, hyphens and
underscores.

## Files

**Attach Evidence File** works in this order:

1. It copies the file to the folder `evidence` in the directory of the trail and calculates the SHA-256 on the way. The file is read
   in parts, so its size does not matter for the memory. The original stays where it is.
2. It adds a record with the digest, the size and the name to the chain and waits until the local folder of the trail has it.
3. It sends the copy to each container and bucket of the trail, or to the folder `sealed`. Then it deletes the copy.

No other run can open the copy during these steps, so a file is never sent before its record.

The stored file is called `super-evidence-<UTC time>-<32 digits>.bin`. The digits are the random ID of the evidence. Super
never replaces a file that is already there.

| Storage | How the file arrives |
| --- | --- |
| Azure container | One block blob with the header `If-None-Match: *`. The retention policy of the container protects it. |
| S3 bucket | One object, locked in compliance mode for `Aws.RetentionDays`, with its SHA-256 as checksum |
| Folder | A file in `sealed`, which is deleted `LocalRetentionDays` after it arrived there. This folder is not immutable. |

The [permissions](audit-trail.md#prepare-the-key-and-the-storage) of the trail are enough. The storage gets the type
`application/octet-stream`. **Content type** is only a part of the record.

A file can have up to 4 GiB. Orchestrator storage buckets are not supported.

### Settings

Only the operator can set them, in the same places as the [other settings](audit-trail.md#settings) of the trail.

| Name | Default | Meaning |
| --- | --- | --- |
| `Super.Audit.Trail.EvidenceMegabytes` | 1024 | Limit for the files that wait in `evidence`, 1 to 102400. A file above it is not attached. There can also be at most 10,000 of them. |
| `Super.Audit.Trail.EvidenceSeconds` | 120 | Longest time that a step waits for the storage, 1 to 3600. Two destinations get half of it each. A later run that sends the file has more time. |

A file of 4 GiB needs `EvidenceMegabytes` of at least 4096. The limit for a request in the [network
settings](outbound-http.md) does not apply to these uploads.

### When something fails

| Event | Result |
| --- | --- |
| The file does not exist, cannot be read or is larger than 4 GiB. On Windows also if another program writes to it. | The step fails with an exception. This is a mistake of the workflow. |
| The trail is off | **Attached** is False. The step does not open the file. |
| The disk or a local folder is full, or the trail loses the record | **Attached** is False, nothing is stored, and the log has `SUPER-D058` |
| The trail does not confirm the record within `FlushSeconds` | **Attached** is False and the log has `SUPER-D058`. The copy waits, because the record can still come. |
| The storage refuses the file or does not answer in time | **Attached** is True and the log has `SUPER-D059`. The copy waits. The next run with the trail on this machine sends it. |
| The job is canceled during the upload | The record is in the chain and the copy waits |
| The process ends between the copy and the record | The next run sends the file. No record names it, and verify writes a note. |

A run sends waiting files in the background from the moment its chain starts, and its end does not wait for them. It stops after three
files that the storage did not take. Each file starts from its beginning again. For each destination it has `EvidenceSeconds` and one more
second for every 125 kB. If another program has a file open, the run tries again for up to `EvidenceSeconds`.

A large file can need more time than a short job has. If every job on the machine is shorter than the upload, raise `EvidenceSeconds`
so that the step itself waits long enough. Look at the folder from time to time.

## Personal data

Storage with a retention period keeps what it gets. Nobody can delete one screenshot from it before its time, also if a
person asks for that.

- Attach only what the control needs. Redact a report before you attach it.
- Choose a retention time that you can justify, or use a separate machine with its own container for such processes.
- **Label**, **Control ID** and the file name are readable text in the record. They pass the redaction policy, but keep personal data out of them.
- An encrypted file whose key you can destroy is a way out. Encrypt it before the step.

## Verify the evidence

Download the storage as for the [trail](audit-trail.md#verify-a-trail) and run the same command.

```sh
super audit verify trail --key key.pem
```

It looks for the files below the folder, in any subfolder. If you pass one `.jsonl` file, it looks next to that file.
It needs no connection.

| Finding | Meaning |
| --- | --- |
| `evidence_changed` | A file is not the one that its record describes. If there are several copies, each one is checked. |
| `evidence_missing` | The file is not here. Somebody removed it or did not download it, or it still waits on the Robot. |
| `unknown_evidence` | No checked record names this file. This is a note. |

If a chain has a bad record, only the records up to the last valid signature before it count. The files of all later records
are unknown, because the digest in a changed record says nothing about the file. The same applies to an end without a signature. `--skip-evidence`
leaves out the files, for an auditor who may only see the records. The result then says how many were not checked.

A valid result proves that the file is the one the Robot recorded in that job. It does not prove that its
content is true. The [limits of the trail](audit-trail.md#what-it-proves) apply here too.

The [record format](telemetry/security/1.2.0.md#evidence) describes each field.
