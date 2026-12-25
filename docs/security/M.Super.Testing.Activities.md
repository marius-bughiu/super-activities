# M.Super.Testing.Activities

Activities for [tests of an automation](../testing-activities.md): snapshots, table comparison, checks of the steps that ran, and
faults on purpose. In a normal run **Inject Fault** does nothing and no step changes a snapshot. Turn the
[test profile](#when-it-fails) off on production robots.

## Destinations

None. The package has no network code.

## Data

- A comparison returns the differences to the workflow, with values from the file and from the job. They can contain personal data.
  The activities do not log them, but a workflow or a failed test step can.
- **Check Activity Runs** reads the recording of the [Diagnostics package](M.Super.Diagnostics.Activities.md#data) in memory.

## Local files

**Verify Snapshot** reads files in the folder `Snapshots` of the project. It writes them only if the project setting **Update snapshots** is on
and Studio started the run or a test host runs it without a Robot. The log then has `SUPER-D024`. The folder must be inside the project and cannot be
a link. Snapshots belong into source control, so use only synthetic data. See [output of a workflow](local-artifacts.md#output-of-a-workflow).

## Secrets

None.

## Permissions

Read access to the project, and write access to `Snapshots` while you record.

## Cryptography

None.

## When it fails

A failed check raises an error unless the author asks for the result only. An incomplete recording never passes.

**Inject Fault** throws an exception on purpose. It works only if **Project Settings** turn on the **Test profile**. Each run with the
profile logs the warning `SUPER-D023`, and each fault `SUPER-D025`. Set `SUPER_EXTENSIONS_TEST_PROFILE=false` on production robots.
The environment, the [machine file](../machine-configuration.md) and a [signed policy](../signed-policy.md) can turn the
profile off but not on.
