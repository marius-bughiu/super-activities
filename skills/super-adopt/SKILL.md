---
name: super-adopt
description: Adds Super Activities to a UiPath project. Finds entry workflows without Super Initialize, inserts it with the super command, adds the package and checks the result. Use when somebody asks to add Super, Super Initialize, activity tracking or job monitoring to a UiPath process or test project.
---

# Add Super to a UiPath project

`./Orders` stands for the project folder. Replace it, and replace words in `<angle brackets>`.

## Before you start

- You need the `super` command. If it is missing, stop and tell the user. The package `M.Super.Cli` is not on NuGet.org yet.
  A person can [build it from the source](https://github.com/marius-bughiu/super-activities/blob/main/docs/cli.md#try-one-project).
  Do not install another package with a similar name.
- Ask the user which version of the Super packages their feed has. Do not guess it. The newest version on NuGet.org is 1.0.1, which does not match these steps.
  If the project already has 1.0.1, ask the user to update it first.
- Look at `git status`. Ask the user what to do if the project has changes that are not committed.

## Steps

1. Find what is missing. Exit code 1 means that there are findings. Libraries are skipped.

   ```sh
   super verify ./Orders
   ```

   Stop if you see `unsupported-target`. A `targetFramework` of `Legacy` in `project.json` means Windows-Legacy,
   even if Super Initialize is already there. Ask the user to convert the project to Windows in Studio or use a
   cross-platform (`Portable`) project before continuing.

2. Preview the change. The preview can show expressions of the project, so keep it out of shared logs.
   Leave `--version` out here and in step 3 if the project already has `M.Super.Extensions`. The command never changes an existing version
   and stops if you name another one.

   ```sh
   super inject ./Orders --version <version> --dry-run
   ```

3. Show the user which files change. Look at the direct dependencies in `project.json` too, because Super Initialize starts their extensions.
   With `M.Super.AppInsights.Activities`, `M.Super.OpenTelemetry.Activities`, `M.Super.Siem.Activities` or `M.Super.Audit.Activities`,
   telemetry can leave the robot with the first job. A package that is not from Super can have such an extension too.
   Ask the user about the packages that you do not know. The address can already be set in the project settings, on the robot
   or in Orchestrator, where you do not see it. Say so. Continue when they agree.

   ```sh
   super inject ./Orders --version <version>
   ```

   Do the manual steps that it prints, except for the project settings. The user looks at them in Studio. Do not open the folder `.settings`.
   If the command stops, tell the user why. Do not place the activity by hand in another position to get around it.
4. If the project has coded workflows, follow the [guide for them](https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md#add-the-adapter).
   Super Initialize works in XAML only.
5. Check again. `super verify` ends with exit code 0 when all entry workflows are ready. `super diff` ends with 1, because there are changes.

   ```sh
   super verify ./Orders
   super diff HEAD ./Orders
   ```

6. If the UiPath CLI is installed, analyze the project. This restores the packages, so the feed must have them.

   ```sh
   uip rpa analyze ./Orders --stop-on-rule-violation
   ```

   A finding with `SUPER-001` means that Super Initialize is missing or not first.

## Finish

- Give the user the output of `super diff` and the list of open steps. A person reviews and commits the change.
- If the project has a package from step 3, repeat that telemetry can start with the first job. If it has none, say that Super sends no telemetry yet.
  A destination needs its own package and an address. Offer the skill `super-configure-sink`.
- Say that no job has run. The first run in a test environment shows `status=Attached` in the startup line of the Robot log.

After the restore, Studio copies the documentation of the package to `.local/docs/packages/M.Super.Extensions/` in the project folder.
Read `overview.md` there for details of your version.
