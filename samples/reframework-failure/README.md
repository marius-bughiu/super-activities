# Save a failure snapshot in a REFramework Catch

[Main.xaml](Main.xaml) is a Visual Basic entry workflow. It raises a synthetic
transaction error, saves a local JSON snapshot in **Catch** and rethrows the
original exception. **The job is expected to fail.** Upload is off by default.

## Try the local snapshot

1. Create a test process in Studio with Visual Basic expressions. Add
   `M.Super.Diagnostics.Activities` directly and install `UiPath.System.Activities`
   for **Upload Storage File**. The workflow uses properties shared by
   versions 24.10.11 and 26.10.2. NuGet restores `M.Super.Extensions`.
2. Use the supplied **Main.xaml** as the entry point. **Super Initialize**
   runs first with **Run lifecycle** and **Activity faults** selected under
   **Additional events**.
3. Give the Robot account write access to a private local directory. Set
   `SUPER_FAILURE_SNAPSHOT=true` and set
   `SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY` to its absolute path in
   the Robot environment before starting the job.
4. Leave **in_UploadSnapshot** false and **in_BucketName** blank. Run once.
   Expect `InvalidOperationException` with the message
   `Synthetic transaction failure`. Check the directory for the JSON file.
   To inspect **snapshotSaved** and **snapshotPath**, break on the **If**
   after **Save Failure Snapshot**.

The sample passes only the caught exception. Leave **Variables** and
**Screenshot reference** empty unless you have approved specific values
or a screenshot file name. Keep the snapshot and its path out of logs.
Leave automatic argument capture off. If another extension enables it,
keep the default `Private:*` exclusion or add an equivalent rule for the
upload condition and activity. Their inputs include the path and bucket.

## Send a copy to an Orchestrator storage bucket

Review access and retention for both copies first. Give the Robot account
the permissions listed for [Upload Storage File](https://docs.uipath.com/activities/other/latest/workflow/upload-storage-file).
Set **in_UploadSnapshot** to `True` and **in_BucketName** to the name of
a bucket in the job's Orchestrator folder. The workflow uploads only when
**Saved** is true and the file path and bucket name are nonempty. The
destination is `failures/` followed by the local file name.

## Adapt an existing REFramework process

Keep a single **Super Initialize** at startup. Copy the inner **Try Catch**
from **Handle the transaction failure** into the transaction's exception
handler. Bind **Failure** to the existing caught exception. Add the two
workflow inputs if you keep the optional upload branch. A diagnostic
exception produces a fixed warning. The sample then uses **Rethrow** to
preserve the transaction failure. In an existing handler, retain its own
retry and transaction status logic after the inner **Try Catch**.
