# Robot host hardening checklist

Super runs inside the Robot's job process. It is only as safe as the machine around it. Go through this
list for each machine that runs Robots with Super packages.

Each item has a fixed ID. An ID keeps its meaning and is never used again for something else. The planned
self-check in [#98](https://github.com/marius-bughiu/super-activities/issues/98) will use the same IDs.

The steps follow the documentation of UiPath and Microsoft from December 2026. They have **not been tried
on a licensed Robot** yet. See the [open checks](../robot-compatibility.md#verify-the-security-review-pack).
Try them on one test Robot first. A wrong signature setting stops every job.

| ID | Item | Applies to |
| --- | --- | --- |
| [SUPER-H001](#super-h001) | Run a supported Robot version | All |
| [SUPER-H002](#super-h002) | Run jobs without administrator rights | All |
| [SUPER-H003](#super-h003) | Protect the installation folder of the Robot | Windows |
| [SUPER-H004](#super-h004) | Protect the package folder | All |
| [SUPER-H005](#super-h005) | Protect project folders | Machines with Studio or projects on a share |
| [SUPER-H006](#super-h006) | Require signed packages | All |
| [SUPER-H007](#super-h007) | Name the signers that you trust | All |
| [SUPER-H008](#super-h008) | Install packages again after a change | All |
| [SUPER-H009](#super-h009) | Allow only approved package feeds | All |
| [SUPER-H010](#super-h010) | Protect Super's machine settings file | Windows, and Linux if you use the file |
| [SUPER-H011](#super-h011) | Control the environment variables | All |
| [SUPER-H012](#super-h012) | Stop the extra traffic of the Azure SDK | App Insights |
| [SUPER-H013](#super-h013) | Protect the folders for reports and security events | Diagnostics, Siem and Audit |
| [SUPER-H014](#super-h014) | Protect the profile of the Robot account | App Insights, Http, Governance, CodingAgents and a signed policy |
| [SUPER-H015](#super-h015) | Allow only known outbound connections | All |

## Robot and account

### SUPER-H001

**Run a supported Robot version.**

- **Why:** An old version may no longer get security fixes.
- **Check:** Compare the version with [UiPath's lifecycle page](https://docs.uipath.com/overview/other/latest/overview/product-lifecycle).
  On 2026-12-23 version 2025.10 had mainstream support until 2027-10-30 and 2026.10 until 2028-11-12. Version
  2024.10 left mainstream support on 2026-10-21 and has extended support until 2027-10-21.
- **Change:** Upgrade before mainstream support ends.

### SUPER-H002

**Run jobs without administrator rights.**

- **Why:** All code in a job has the rights of its account. An administrator can undo every other item here.
- **Check:** The account is not a member of the local Administrators group, directly or through another group.
- **Change:** Use a separate standard account for each Robot. If one process needs more rights, give it its own
  Robot and write down the reason.

### SUPER-H003

**Protect the installation folder of the Robot.** It contains the Robot, `NuGet.config` and `UiPath.config`.

- **Why:** Whoever can change these files can run other code or turn off the signature checks.
- **Check:** Only administrators, SYSTEM and TrustedInstaller can write. The usual folders are:

  | Version | Folder |
  | --- | --- |
  | 2024.10 and 2025.10 | `%ProgramFiles%\UiPath\Studio` |
  | 2026.10 for the machine | `%ProgramFiles%\UiPathPlatform\Robot\<version>` |
  | 2026.10 for one user | `%LocalAppData%\Programs\UiPathPlatform\Robot\<version>` |

- **Change:** Install unattended Robots for the machine. In an installation for one user, that user can change
  every file.

## Packages

### SUPER-H004

**Protect the package folder.**

- **Why:** NuGet checks a package only when it unpacks it. Nobody checks the unpacked DLLs again before a job loads them.
- **Check:** Read `packagesInstallationFolder` in `UiPath.config`. The default is `%userprofile%\.nuget\packages`.
  In Service Mode only administrators, SYSTEM and the account that installs packages can write.
- **Change:** In Service Mode use a local folder outside user profiles. Give the job accounts
  [Read and execute](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/setting-up-package-folders-and-network-paths-unattended).
  UiPath documents this right. Keeping everyone else from writing is our own advice.
- **What remains:** In User Mode the job account needs to write here, so one job can change the packages of the next.
  To notice a change, compare [Get Job Provenance](../job-provenance.md) with your [package report](../project-sbom.md).

### SUPER-H005

**Protect project folders.** Published processes run from the package folder. A project in Studio or on a share
runs from its own folder.

- **Why:** `project.json` decides which packages and extensions a job loads. A changed workflow runs with all rights
  of the job.
- **Check:** Only the developers of the project can write. The Robot account can read.
- **Change:** Run published processes on production Robots. Remove other accounts from the folder permissions.

### SUPER-H006

**Require signed packages.**

- **Why:** Without this setting the Robot also installs unsigned packages.
- **Check:** `signatureValidationMode` in the Robot's `NuGet.config` is `require`.
- **Change on 2026.10:** Turn on [**Enforce signed execution**](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/package-signature-verification)
  in the installer, or pass `ENFORCE_SIGNED_EXECUTION="true"`. Do not only edit the file. Without this choice each update
  sets the mode back to `accept` and removes the list of signers. Check both again after an update.
- **Change on 2024.10 and 2025.10:** Install with
  [`ENFORCE_SIGNED_EXECUTION=1`](https://docs.uipath.com/robot/standalone/2025.10/admin-guide/package-signature-verification) or edit the file.

On Linux and macOS NuGet can skip these checks without a message. The .NET SDK
[checks signatures by default](https://learn.microsoft.com/en-us/dotnet/core/tools/nuget-signed-package-verification) on Linux
from version 8, and not on macOS. Set `DOTNET_NUGET_SIGNATURE_VERIFICATION=true` to turn the checks on. Whether the Linux
Robot follows this variable is not verified.

### SUPER-H007

**Name the signers that you trust.** `require` accepts nothing until `trustedSigners` has an entry.

- **Why:** A signature alone proves only that somebody signed.
- **Check:** The list contains the signers below and no others.
- **Change:** Start with [NuGet.example.config](NuGet.example.config) and compare each fingerprint with its source.

  | Entry | Needed for | Source of the fingerprints |
  | --- | --- | --- |
  | Repository `nuget.org` | Super packages and most other public packages | [NuGet.org's list](https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json) |
  | Author `UiPath` | Packages that UiPath makes | [UiPath's page](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/package-signature-verification) |
  | Repository `UiPathRepository` | Packages of others that UiPath hosts | The same page |
  | Your own certificate as an author | Your processes and libraries | Your certificate |

- **Sign your own packages first.** With `require`, NuGet rejects every package without a trusted signature. That should
  include your processes. UiPath describes signing [in Studio](https://docs.uipath.com/studio/standalone/2023.10/user-guide/signing-packages)
  and [with the CLI](https://docs.uipath.com/cicd-integrations/standalone/2025.10/user-guide/signing-project-packages).
- **Super packages** have [no author signature](../package-signing.md). NuGet.org signs them for the owner
  `marius.bughiu`. You can add `<owners>` to the `nuget.org` entry, but then you must list the owners of all other
  packages from NuGet.org too.
- **Keep expired certificates.** Older packages are still signed with them. Look at the lists again before
  **May 2027** for NuGet.org and **December 2027** for UiPath, when the current certificates expire.

With the .NET SDK, `dotnet nuget trust sync nuget.org --configfile <file>` fetches NuGet.org's current list.

[A test](../../tools/release-checks/test_security_pack.py) restores a Super package and its UiPath dependency with this
example. It also checks that the restore fails without the entry for `nuget.org`, and without the two entries for UiPath. CI
runs the test with the .NET 10 SDK on Windows and Linux.

### SUPER-H008

**Install packages again after a change** to SUPER-H006 or SUPER-H007.

- **Why:** The Robot keeps using packages that it unpacked before, without a check.
- **Check:** No package folder is older than the change.
- **Change:** Stop the jobs and restart the Robot Service. Delete the packages in the folder from SUPER-H004, and on
  2024.10 and 2025.10 also in `%ProgramFiles%\UiPath\Studio\Packages`. Then restart Studio and Assistant.

### SUPER-H009

**Allow only approved package feeds.**

- **Why:** NuGet can take a package with the same name from any feed in the list.
- **Check:** `<packageSources>` starts with `<clear />` and names only your feeds. In User Mode the Robot also reads
  `%AppData%\NuGet\NuGet.config` of the user.
- **Change:** Remove the other feeds. Keep the entry `Local`, and on 2026.10 also `Executors`. To ignore all web feeds in
  the file, set [`skipHttpConfigurationSources`](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/configuring-activity-feeds)
  to `true` in `UiPath.config`. Feeds from Orchestrator still work. Restart the Robot Service.
- **On build machines** also use [package source mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping),
  which ties each package name to one feed. This repository's [nuget.config](../../nuget.config) is an example. Whether the
  Robot follows it is not verified.

## Super settings

### SUPER-H010

**Protect Super's machine settings file.** It is `%ProgramData%\SuperActivities\settings.json` or
`/etc/super-activities/settings.json`.

- **Why:** The file sets the choices of the operator for every job on the machine, such as security events and the folders for
  reports. Only an administrator should be able to create or change it.
- **What can go wrong on Windows:** By default every user can create a folder in `%ProgramData%`. If a standard user creates
  `SuperActivities` with a `settings.json` before you do, Super refuses this file, because its owner is not an administrator.
  The user cannot change a setting this way. But **no extension attaches for any job on this machine**, so telemetry, security events and
  the audit trail are missing, and a [signed policy](../signed-policy.md) does not apply. Jobs continue unless the **project** has
  **Fail the job if Super can't attach** on. The variable `SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE` and the fail mode of a policy do not
  help here, because Super then trusts no setting of the machine.
- **Check:** On Windows the folder `%ProgramData%\SuperActivities` exists, **even if you do not use the file**. Its owner is
  Administrators or SYSTEM, and only they can write. The Robot accounts can read. `icacls` shows the permissions, and
  `Get-Acl` also shows the owner.
- **Change:** Create the folder as an administrator before the first person or job signs in. Turn off inherited permissions, because a new
  folder in `%ProgramData%` usually lets every user add files. Give Administrators and SYSTEM **Full control** and the Robot accounts
  **Read & execute**. An administrator can do this with these commands. Replace `<Robot account>` by the account or a group.

  ```bat
  mkdir "%ProgramData%\SuperActivities"
  icacls "%ProgramData%\SuperActivities" /setowner *S-1-5-32-544
  icacls "%ProgramData%\SuperActivities" /inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F "<Robot account>:(OI)(CI)RX"
  ```

  Follow the [permission rules](../machine-configuration.md#permission-checks) for the file, and do not put a secret in it.
- **If the folder already exists with another owner:** Do not add your file to it. Find out who created it. Then rename or delete the
  folder as an administrator and create it again as above.
- **Notice it:** Alert on `Cannot read trusted machine configuration` in the Robot log. Every run with **Super Initialize** logs it
  as a warning with the code `SUPER-D004`.

The commands and the default permissions come from Microsoft's documentation and Super's code. They have not been run on Windows.

### SUPER-H011

**Control the environment variables** of the job process.

- **Why:** They win over every other source of a setting. Some of them move telemetry or sign-in requests to another
  address. Others make .NET load more code into the job, such as
  [`DOTNET_STARTUP_HOOKS`](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables#dotnet_startup_hooks) and
  [`CORECLR_PROFILER_PATH`](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/debugging-profiling#profiler-location).
  The right to edit the variables of a process in Orchestrator gives the same power.
- **Check:** List the **names** that start with `SUPER_`, `OTEL_`, `APPLICATIONINSIGHTS_`, `AZURE_`, `IDENTITY_`, `MSI_`, `MSAL_`, `NUGET_`,
  `UIPATH_`, `DOTNET_`, `COMPlus_` or `CORECLR_`, or end with `_PROXY`. Compare them with your own baseline. Leave the values
  out of the report, because some are secrets. The exception is `DOTNET_NUGET_SIGNATURE_VERIFICATION`. On Linux and macOS it must
  be `true`, as in [SUPER-H006](#super-h006). The list leaves out variables of the operating system, such as `PATH` and `LD_PRELOAD`.
- **Change:** Set them for the machine, not for the user. Limit who can edit variables in Orchestrator. To take
  choices away from projects, see [the example for security events](../security-events.md#keep-a-project-from-removing-events).

### SUPER-H012

**Stop the extra traffic of the Azure SDK** if you use App Insights.

- **Why:** The SDK sends [usage statistics](M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds) to
  Microsoft. They contain your instrumentation key and the machine name.
- **Check:** Both variables below are set for the job process.
- **Change:** Set them for the machine and restart the Robot Service.

  ```text
  APPLICATIONINSIGHTS_STATSBEAT_DISABLED=true
  APPLICATIONINSIGHTS_SDKSTATS_DISABLED=true
  ```

## Files and network

### SUPER-H013

**Protect the folders for reports and security events.** You choose them for the
[Diagnostics](M.Super.Diagnostics.Activities.md#local-files), [Siem](M.Super.Siem.Activities.md#local-files) and
[Audit](M.Super.Audit.Activities.md#local-files) packages.

- **Why:** The files are plain text and can contain error messages, user names and machine names. On Windows they get the
  permissions of the folder.
- **Check:** Administrators and SYSTEM have full control, the job account can write and delete, and the log collector can
  read. Nobody else is in the list. The folder is on a local, encrypted disk.
- **Change:** Create the folder before the first job. Turn off inherited permissions and add only these accounts. Use a
  folder for each group of Robots that must not read each other's data.

### SUPER-H014

**Protect the profile of the Robot account.** It can hold [unsent events](local-artifacts.md#application-insights-offline-events)
and the [token cache](local-artifacts.md#oauth-token-cache). The copy of a [signed policy](local-artifacts.md#signed-policy), the
[AI usage](local-artifacts.md#ai-usage-of-a-process) and the [conversations of a coding agent](M.Super.CodingAgents.Activities.md#local-files)
with **Keep sessions** are also there.

- **Why:** Any program under this account can read both, even though the token cache is encrypted.
- **Check:** No person signs in with this account for other work. The profile is not a roaming profile and is not copied to a share.
- **Change:** Use one account per Robot. Leave **Allow offline storage** and **Use Windows disk cache** off unless you need them.

### SUPER-H015

**Allow only known outbound connections.**

- **Why:** A firewall also stops destinations that a workflow or a changed setting chooses.
- **Check:** The rules for the job account match the **Destinations** of the [packages](README.md#packages) that you use, plus what your
  own workflows need.
- **Change:** Start with your Orchestrator, your package feeds and the exact ingestion host in your connection string. Add the
  sign-in host if you use one. If you block the hosts of the SDK's usage statistics, first make sure that your own resource does
  not use the same host. Decide about the [certificate requests](README.md#data-flow) of Windows and .NET too. If the requests go
  through a [proxy](M.Super.Extensions.Core.md#proxy), the firewall sees only the proxy. Set the rules there as well.
