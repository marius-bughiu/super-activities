![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Testing.Activities

Checks for UiPath test cases that UiPath.Testing.Activities does not have. Works on Windows and cross-platform projects.

Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) in Studio and install this
package next to UiPath.Testing.Activities. NuGet restores M.Super.Extensions and M.Super.Json.Activities.

## Find a wrong value

1. Add **Diff Data Tables**. Set **Expected** and **Actual** to the two tables.
2. Set **Key columns** to the columns that identify a row, for example `{"OrderId"}`.
3. Pass **Are equal** to UiPath's **Verify Expression**.
4. Put **Super Initialize** first in the test case. The rule SUPER-001 of M.Super.Extensions reports an Error without it.

**Differences** has one row for each wrong cell with the key of the row and the name of the column.

The [sample test cases](https://github.com/marius-bughiu/super-activities/tree/main/samples/test-cases) also
compare an invoice with a snapshot and test a retry.

| Activity | Use |
| --- | --- |
| Diff Data Tables | Compare tables by key, with tolerances and ignored columns |
| Verify Snapshot | Compare text or JSON with a golden file in the project |
| Inject Fault | Throw an exception inside a Super Scope in test runs |
| Check Activity Runs | Check how often and in which order steps ran |

## Know the limits

- **Inject Fault** and the recording need the project setting **Test profile**. It is off by default. Turn it off before you
  publish a production process. The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/testing-activities.md#turn-on-the-test-profile)
  explains how to block it on production Robots.
- **Check Activity Runs** reads the output of **Get Flight Recorder**. Install M.Super.Diagnostics.Activities for it.
- Differences can contain personal data. The activities never log them, but a test report stores the message that
  you give to Verify Expression.
- The activities return a result. Direct reporting to Test Manager is unverified.

Runs in Studio, Test Manager and on a licensed Robot are [still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-testing-activities).

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
cover all packages of this family.

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Testing.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Testing.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Testing.Activities.dll` against the release workflow and commit.
