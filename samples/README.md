# Local packages for the Studio samples

Use the XAML and packages from the same checkout. [`M.Super.Activities` 1.0.1 on NuGet](../README.md#nuget-101)
contains only **Write Message**. Other packages such as `M.Super.Calendar.Activities`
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

For **Invoke Workflow File**, the caller needs a compatible `UiPath.System.Activities`.
For a first check without a caller, try the [HTML report](html-report/README.md).
Studio restore and Robot runs remain [unverified](../docs/robot-compatibility.md#live-robot-matrix).
