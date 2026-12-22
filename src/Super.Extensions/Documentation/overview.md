**Super Initialize** connects workflow tracking to extensions in the project's
direct dependencies. An extension receives the activity records the runtime delivers
for this workflow instance. A start record can arrive after the activity body runs.

## Project setup

1. Install the extension package as a direct dependency. For example,
   **M.Super.AppInsights.Activities** brings in **M.Super.Extensions**.
2. Place **Super Initialize** first in each XAML entry point, including test cases.
3. Configure the process environment or supply the optional **Configuration**
   and **Credentials** dictionaries on [Super Initialize](activities/SuperInitialize.md).
   Keep secrets out of the workflow definition.
4. Check the Robot log for `extension inventory`. It lists selected extension types
   and assembly versions. An empty inventory means no extension was selected.
   When `SUPER_DISABLED=true`, Super reports the disable switch and skips attachment.

Only trusted packages should run in the Robot process. **Project Settings → Super
Extensions → Allowed extension types** accepts exact, case-sensitive full type
names. A blank list permits every valid declaration. If an extension enables
argument capture, all applicable extensions can see the filtered values.

The intended hosts are Studio Desktop and Robot. Verification covers UiPath CLI
project checks and in-process CoreWF tests. Live host validation is pending.
