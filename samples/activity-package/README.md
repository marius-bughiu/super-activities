# Build your first UiPath activity package

Generate a C# library and a test project from this checkout. Enter `42` and the sample
**Format Case Reference** activity returns `CASE-000042`. The tests run the workflow,
load the designer from the embedded registration and bind both arguments in process.

## Try it

Use the .NET 10 SDK. Install the .NET 8 runtime as well to test both runtimes. Restore
uses the same [UiPath Official and NuGet.org mappings](template/nuget.config) as this
repository. Review the [template](template) before installing it. A template can supply
build tasks and executable code. Install only from sources you trust.

From the root of a **trusted clone**, install the folder. The CLI keeps a reference to
this folder. This preview needs no published Super package or Studio session.

```sh
dotnet new install ./samples/activity-package/template
```

From an empty directory **outside the clone**, choose a dotted C# name with ordinary
letters and digits, such as `Acme.Activities`. Use a name you control.

```sh
dotnet new super-activity-package -n Acme.Activities
cd Acme.Activities
dotnet restore --locked-mode --configfile nuget.config
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
dotnet pack src -c Release --no-build -o artifacts
```

Expect six passing tests per runtime and `artifacts/Acme.Activities.0.1.0-local.nupkg`
in a new directory without Git. With only the .NET 10 runtime, substitute
`dotnet test tests -f net10.0 -c Release --no-build` for the test command.
To uninstall, return to the original clone and run
`dotnet new uninstall ./samples/activity-package/template`. The new project is independent.

## Make it yours

Change [FormatCaseReference](template/src/FormatCaseReference.cs) and its
[tests](template/tests/FormatCaseReferenceTests.cs) together. The
[designer](template/src/ViewModels/FormatCaseReferenceViewModel.cs) exposes both
arguments. Its registration and icon live under [Resources](template/src/Resources).
Update the [activity reference and XAML example](template/src/Documentation/activities/FormatCaseReference.md)
when the arguments change.
The generated README explains how to check your package in Studio using a local feed.
The in-process tests leave that manual check to you.

The activity targets `net6.0` for [host compatibility](../../docs/target-frameworks.md).
Review your ID, category, version, license and package contents before distribution.
[Issue #10](https://github.com/marius-bughiu/super-activities/issues/10) tracks the
template pack, analyzer and extension work. The sample does not register an extension.
