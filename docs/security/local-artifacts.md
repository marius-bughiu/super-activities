# Local file inventory

## Flight recorder

The [Diagnostics package](../flight-recorder.md) writes only when recording
is enabled, **File** is a selected target and an unhandled fault, faulted
completion or explicit flush requests publication. Neither ordinary reads nor
the test profile create files. Other targets can have their own storage,
including Robot logs and the [Azure Monitor offline directory](../app-insights-exporter.md).

| Question | Operator guidance |
| --- | --- |
| Location | Specify `Super.Diagnostics.FlightRecorder.Directory` through the [machine file](../machine-configuration.md) or `SUPER_DIAGNOSTICS_FLIGHT_RECORDER_DIRECTORY`. There is no default. Use a dedicated absolute path on a local disk below the filesystem root. |
| Identity | The executor account creates, lists, renames and deletes files. Grant those permissions only on its own directory. Keep all parent directories under trusted control. Separate processes and tenants that need different access or retention. |
| Protection | Plaintext UTF-8. Provision encryption at rest and restrict readers. On Windows files inherit directory permissions. New Unix directories request mode 0700 and temporary files start with mode 0600. Existing directory permissions are unchanged. |
| Contents | One [versioned snapshot](../telemetry/flight-recorder/1.0.0.schema.json) per line, one line per file. Includes IDs, step and file names, states, timing and optionally filtered arguments. Treat as sensitive even with capture off. |
| Names | `super-flight-<UTC timestamp>-<32 lowercase hexadecimal digits>.jsonl`. A temporary file starting with `.super-flight-` is flushed and renamed within the directory. |
| Size | Up to MaxBytes plus one newline per file. The default is 256 KiB plus one byte. Allow room for the incoming file before cleanup. |
| Retention | After publishing a file, delete eligible files older than RetentionDays by timestamp in the name, then keep the newest up to MaxFiles including the current file. Defaults are seven days and ten files. No background cleanup runs. |

Avoid shares, mounted remote volumes, links and reparse points. The writer
rejects common network paths, Windows network drives and directory links.
A path check cannot prevent concurrent changes by another account that has
write access. Use one protected directory per writer. Concurrent writes in
one process are serialized. Separate processes and file-system errors can
leave extra files. A write or cleanup failure can produce `SUPER-D014` and
leave a completed snapshot on disk.

For a fixed expiry deadline, schedule operator cleanup even when no new
reports arrive. To retire a directory, stop the writers and review remaining
snapshots and temporary files, including those left after a crash. Remove
only the intended files and apply the same policy to backups and ticket
attachments. Disabling recording leaves existing files intact.
