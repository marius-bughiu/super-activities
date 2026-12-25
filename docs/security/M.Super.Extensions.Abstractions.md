# M.Super.Extensions.Abstractions

The interfaces and data types that other packages use to write an [observer or a sink](../extension-contracts.md).
Its only behavior is `RedactionDetectors`, which finds [known kinds of secrets](../redaction-policy.md) in a text inside the job.

## Destinations

None. The package has no network code.

## Data

None on its own. An observer receives activity names, states and times from
[M.Super.Extensions](M.Super.Extensions.md#data). It gets argument values only if it asks for them and only
after filtering.

## Local files

None.

## Secrets

None. `IConfigurationResolver` is the interface through which a package asks for a setting. The values come from
the framework.

## Permissions

None beyond those of the job.

## Cryptography

None.

## When it fails

Nothing here can fail a job. The framework [isolates errors](M.Super.Extensions.md#when-it-fails) in the
packages that use these interfaces.
