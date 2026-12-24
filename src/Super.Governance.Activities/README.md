![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Governance.Activities

Find credentials and unsafe calls in a UiPath project before you publish it. This package
adds ten rules to Workflow Analyzer in Studio and in the UiPath CLI. It has no activities
and no dependencies, and it changes nothing at run time.

| Rule | Default | What it reports |
| --- | --- | --- |
| SUPER-SEC-001 | Warning | A credential written into a workflow. |
| SUPER-SEC-002 | Warning | A credential written into `project.json` or a configuration file. |
| SUPER-SEC-003 | Warning | An `http://` address, or a certificate check that is turned off. |
| SUPER-SEC-004 | Warning | A SQL query that joins values into its text while **Parameters** is empty. |
| SUPER-SEC-005 | Info | A command, script or program path that is built at run time. |
| SUPER-SEC-006 | Warning | A credential written to a log. |
| SUPER-SEC-007 | Info | A credential activity that is not marked **Private**. |
| SUPER-SEC-008 | Info | A protected credential converted to plain text. |
| SUPER-SUP-001 | Warning | A package feed in `nuget.config` that your policy does not approve. |
| SUPER-SUP-002 | Warning | A prerelease dependency in a project that your policy marks as production. |

## Check a project

1. Install this package in a Windows or cross-platform project.
2. Run **Analyze Project**. A finding names the activity and the property, or the file and the
   key. It never shows the credential.
3. Replace a reported credential at its provider, because older package versions still hold it.
   Read the new one from an Orchestrator asset.
4. Approve an exception with the **Suppressions** parameter of the rule, for example
   `Tests/*` or `Main.xaml|Call test service`.

SUPER-SUP-001 and SUPER-SUP-002 report nothing until you set `ApprovedFeeds` and `ProductionProjects`.

To block publishing, set a rule to **Error** in an Automation Ops policy. The
[policy guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md)
has a sample ruleset and the command for CI.

## Know the limits

A clean result does not prove that a project holds no credentials. The rules read one workflow
at a time, know the English property names and do not read coded workflows. The
[rule guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md)
explains every rule, its parameters, the recognized formats and the results on public UiPath samples.

The rules are not verified in Studio yet. See
[what was checked](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#security-rules-in-studio)
in Studio and with the UiPath CLI.

Studio can report this package as an unused dependency (ST-USG-010). Do not remove it,
because the rules leave with it.
