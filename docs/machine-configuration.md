# Machine settings for Super Extensions

Use the machine file for defaults shared by jobs on a Robot. A process or job
environment variable takes precedence over the same file setting. A missing file
leaves this source empty. Existing files must pass the permission and JSON checks
before the resolver uses any setting.

| Host | Fixed location |
| --- | --- |
| Windows | `SuperActivities\settings.json` in the system CommonApplicationData folder, usually `C:\ProgramData\SuperActivities\settings.json` |
| Linux | `/etc/super-activities/settings.json` |
| Other platforms | The machine file provider is inactive. |

Use a UTF-8 JSON object up to 64 KiB. Each logical setting appears once,
ignoring case. Keys start with an ASCII letter and contain up to 160 letters,
digits, periods, underscores or hyphens. Values can be strings, booleans or
signed 64-bit integers.
Use references for sensitive values. Keep passwords and credentials out of
this file and out of project settings.

```json
{
  "Super.Extensions.FailureThreshold": 5,
  "Super.AppInsights.InstrumentationKey": "asset:Monitoring",
  "Super.AppInsights.CaptureArguments": false,
  "SUPER_DISABLED_EXTENSIONS": "Example.Diagnostics.Observer"
}
```

The example assumes the run supplies the `Monitoring` asset. To disable Super
for this machine, set `"SUPER_DISABLED": true`. Test with a fresh job after
changing the file. A permissions, read or parse failure follows the configured
attach failure policy. Diagnostics omit file contents and paths.

Two settings work only in this file. `Super.Extensions.CaptureLevelLimit` caps how much Super
records and `Super.Extensions.CaptureLevelRequired` demands a level for every run.
See [capture levels](capture-level.md#set-a-limit-for-a-machine).

`Super.Governance.AiBudgetLimit` works here and in the environment. The lower limit counts, so a variable
cannot raise the one in this file. See [AI budgets](ai-usage.md#budgets-of-an-operator).

Name a [signed policy](signed-policy.md#settings-of-the-operator) here too. If this file has any `Super.Policy.` key,
Super ignores the variables for the policy.

## Permission checks

An administrator should create the directory and file with their final
permissions, including read access for the Robot identity. Keep both on local
storage and avoid links, reparse points and writable parent directories.
Validate the file with the same account used for unattended execution.

**Windows** requires ownership by SYSTEM, the local Administrators group or
TrustedInstaller. Grant the Robot read and traverse permissions. Restrict changes
to the directory and file to those trusted owners. Check inherited grants too.
Super rejects grants to other identities allowing writes, deletion, ownership or
permission changes. Ancestors may allow users to create entries and to write the
attributes of the folder, as `C:\ProgramData` [usually does](https://learn.microsoft.com/en-us/answers/questions/4328564/default-group-permissions-for-programdata-folder).
They must protect existing entries against replacement. A new folder inherits
these grants, so turn off inherited permissions on `SuperActivities`. A deny entry
does not override a broad grant in this conservative check. See Microsoft's
[file access rights](https://learn.microsoft.com/en-us/windows/win32/fileio/file-access-rights-constants)
and [access control list documentation](https://learn.microsoft.com/en-us/windows/win32/secauthz/dacls-and-aces).

**Create the folder on every Windows machine, also if you do not use the file.** Otherwise a standard user can create it with a
`settings.json` first. Super refuses that file, and then no extension attaches for any job on the machine. The
[hardening checklist](security/host-hardening.md#super-h010) has the commands and what to do with an existing folder.

**Linux** requires root ownership of the file and every ancestor. Group and
other write bits must be clear, including the [POSIX ACL mask](https://man7.org/linux/man-pages/man5/acl.5.html).
For example, use mode `0750` for the product directory and `0640` for a regular
file, with a group that includes the Robot account. The file must have exactly
one hard link. The reader needs [statx](https://man7.org/linux/man-pages/man2/statx.2.html)
to verify ownership and mode, including on the open descriptor.
