# M.Super.Config.Activities

This package loads settings from a workbook, JSON or YAML file and can add values from Orchestrator assets.

## Destinations

None by default. If a step sets a folder and a **Scope**, it reads from the Orchestrator address that the Robot supplies.
The [Core page](M.Super.Extensions.Core.md#destinations) describes the requests. It asks for asset names that start with a
prefix, for up to 256 asset values and for the names of up to 256 queues.

## Data

The values stay in the job, and the package sends no telemetry. The Robot log and the error messages can name a setting and the
kind of source, without the value. After a workflow reads a value, it can write it to any log.

[Feature flags](../feature-flags.md) are decided inside the job. The rules can use the process, the job ID, the computer name, the labels
of **Super Initialize** and the attributes of the step, but not the user name. The log gets the key, the variant, the reason and
the kind of source of a flag, and none of these attributes.

## Local files

It writes none. It reads the files that the step names. A workbook can have up to 2 MiB, JSON and YAML up to 256 KiB.
A file with feature flags can have up to 256 KiB.

## Secrets

Do not keep a secret in the file, because anyone who can read the project can read it. Write `asset:Name` instead and supply
the value in **Credentials**, for example from **Get Credential**. The [guide](../configuration-activities.md#keep-credentials-out-of-files)
lists the names that Super treats as secret and refuses as plain text. Super never downloads a credential asset itself.

## Permissions

- Read access to the files.
- For Orchestrator, the scope in the step, and read access to the assets and queues of that folder.

## Cryptography

None in this package. Rollouts of feature flags use MurmurHash3 to divide values into shares. It protects nothing. Orchestrator requests use the TLS connections of
[M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography).

## When it fails

It fails closed. **Load Configuration** raises an error and applies no value if a file, asset, queue or type is wrong, or if
`SUPER_DISABLED=true`. It rejects workbooks with formulas or links to other files.

Feature flags are different. If a flag or its source cannot be used, the job continues with the default value of the step and the log
gets a warning. Anyone who can change the file, asset or variable with the flags can choose which steps run. Protect it like the process
itself, and do not use a flag to grant access.
