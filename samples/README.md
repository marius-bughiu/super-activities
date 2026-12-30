# Local packages for the Studio samples

[Choose an offline sample](#choose-an-offline-sample) to find the package you need.

Use the XAML and packages from the same checkout. [`M.Super.Activities` 1.0.1 on NuGet](../README.md#nuget-101)
contains only **Write Message**. The other Super packages below, including `M.Super.Calendar.Activities`,
are [unreleased](../README.md#packages-built-from-source). Keep local prereleases out of production projects.

1. **Before opening Studio**, use the .NET 10 SDK and PowerShell at the root of a
   trusted clone. Run the [local build](../README.md#building-from-source) with
   `NUGET_PACKAGES` unset.

   ```powershell
   dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
   .\pack.ps1
   ```

2. After both commands succeed, note the `2.0.0-local.<revision>` printed by
   [pack.ps1](../pack.ps1). Look for each sample package in `artifacts`, for example
   `M.Super.Activities.2.0.0-local.<revision>.nupkg`. Keep the packages together.
3. In Studio Desktop, create a disposable local **Windows** process with **Visual Basic**
   expressions, for example [Minimum Robot version 24.10 (.NET 8)](../docs/robot-compatibility.md#choosing-a-project-target).
   Use **Cross-platform** only if all prerequisites support it. Windows-Legacy is unsupported.
4. In **Manage Packages**, add the checkout's `artifacts` folder as a
   [local feed](../docs/package-docs.md#verify-studio-desktop-restore). Keep **Official**
   available for UiPath packages and the `System.Activities.ViewModels` designer dependency,
   plus an approved source for nuget.org dependencies.
5. Select the local feed and **Include Prerelease**. Install the sample's `M.Super.*`
   packages at the exact version from step 2. If it's missing, check the folder and
   filter instead of substituting a public package. Save and check the resolved IDs
   and versions before opening the XAML.

## Choose an offline sample

These workflows use synthetic data and need no service account or **Super Initialize**.
Their Super activities aren't in NuGet 1.0.1. [Set up the local package](#local-packages-for-the-studio-samples)
from the same checkout as the XAML. Package restore may need network access.

### Run without a caller

Use the sample's `Main.xaml` as the entry point and check the **Output** panel.

| Task | Expected output | What you need | Local package |
| --- | --- | --- | --- |
| **[Start with an HTML report](html-report/README.md)** | HTML text with `<h1>Open orders</h1>` and two order rows | The supplied `Templates` folder | `M.Super.Activities` |
| [Validate orders](reframework-validation/README.md) | Three errors for order 1004 and `1003 attempt 2: Successful` after a simulated timeout | `UiPath.System.Activities` for the business exception. All four orders are built in. | `M.Super.Activities` |

### Call from another workflow

Use **Invoke Workflow File** in your own `Main.xaml`. The caller needs a compatible
version of `UiPath.System.Activities`. Pass full paths for files and bind the outputs
to variables as shown in each sample.

| Task | What to check | What to pass | Local package |
| --- | --- | --- | --- |
| [Check an order without a queue](json-dispatcher/README.md) | The valid example prints `Ready to enqueue`. The invalid one returns two errors and prints nothing. | Either `SpecificContent` dictionary in the guide | `M.Super.Json.Activities` |
| [Update a JSON order](json-order/README.md) | In `out_Order`, `/totals/net` is 29.9. `out_LargeLines` contains `PEN`. | The order and changes from the guide as JSON text | `M.Super.Json.Activities` |
| [Filter a JSON Lines export](json-lines/README.md) | Only orders `A17` and `A19` appear in the output file. | A file with the three example lines and a separate output path. The workflow replaces any existing output. | `M.Super.Json.Activities` |
| [Calculate an SLA deadline](sla-deadline/README.md) | `out_Deadline` is 28 Dec 2026 at 15:00 `+01:00`. | `holidays.csv` and 24 Dec 2026 at 15:00 Berlin time | `M.Super.Calendar.Activities` |
| [Find an invoice payment](bank-statement/README.md) | `out_Paid` is 1250.00 and `out_ClosingBalance` is 1884.55. | Either supplied statement and reference `INV-2026-001` | `M.Super.Banking.Activities` |
| [Convert CSV to Parquet](data-files/README.md) | The file has four rows. Open orders total 3250.50. | `orders.csv`, `settings.yaml` and a new path for `orders.parquet` | `M.Super.Data.Activities` |

The expected results come from in-process tests. [Studio Desktop restore](../docs/package-docs.md#verify-studio-desktop-restore)
and [Studio Run, Debug and live Robot execution](../docs/robot-compatibility.md#live-robot-matrix) remain unverified.
