Use these activities in UiPath test cases together with UiPath.Testing.Activities. Each one returns its
result. Pass it to UiPath's **Verify Expression** to report it.

Put **Super Initialize** first in each test case. The rule SUPER-001 reports an Error without it.

**Diff Data Tables** and **Verify Snapshot** work without further setup. **Inject Fault** needs a
**Super Scope** and the project setting **Super Extensions > Test profile**, which is off by default. **Check Activity
Runs** reads the output of **Get Flight Recorder** from M.Super.Diagnostics.Activities.

Turn the test profile off before you publish a production process. Each run with it logs a warning with
code `SUPER-D023`.

The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/testing-activities.md)
covers the comparison rules, the update of snapshots and the protection of production Robots.
