# M.Super.Governance.Activities

## Unreleased

- Add eight [Workflow Analyzer rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md),
  SUPER-SEC-001 to SUPER-SEC-008, for Visual Basic and C# projects. They report hardcoded credentials in
  workflows and configuration files, insecure transport, SQL and commands built from values, and
  credentials that reach a log or leave their protected type.
- Add SUPER-SUP-001 for package feeds in `nuget.config` that a policy does not approve, and SUPER-SUP-002 for
  prerelease dependencies in production projects.
- Set severity, credential names, the entropy threshold, approved hosts, approved feeds, production projects and suppressions in
  Studio or in an [Automation Ops policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md).
