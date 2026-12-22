![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Activities

This development build contains no activities. The first standalone activity will ship
in 2.0.0. See the [package charter](https://github.com/marius-bughiu/super-activities/blob/main/docs/activities-charter.md)
for the scope of this package.

## Migrating from 1.0.1

The **Write Message** sample and its designer moved to the repository's test fixtures.
Workflows that still reference the sample cannot load it from 2.0.0.

1. Keep 1.0.1 installed while you find each **Write Message** in the project, including
   invoked workflows. Search XAML for `WriteMessage` if needed.
2. Move the message expression to UiPath's **Write Line** for text output or
   [Log Message](https://docs.uipath.com/activities/other/latest/workflow/log-message)
   for Robot logs. Review the log level and avoid logging sensitive data.
3. Save, validate and test every entry point. Remove the dependency if the sample was
   your only reason to install this package.

The test fixtures are for contributors only. This package works independently of
Super Initialize and the telemetry packages.

## Package reference

Open `content/docs/overview.md` in the package for its version of the migration
guide. Studio versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Activities/overview.md`. See the
[package compatibility checks](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
for the distinction between CLI packaging and live Robot testing.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Activities.dll` against the release workflow and commit.
