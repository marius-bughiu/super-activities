# M.Super.Governance.Activities

## Unreleased

- Add eight [Workflow Analyzer rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md),
  SUPER-SEC-001 to SUPER-SEC-008, for Visual Basic and C# projects. They report hardcoded credentials in
  workflows and configuration files, insecure transport, SQL and commands built from values, and
  credentials that reach a log or leave their protected type.
- Add SUPER-SUP-001 for package feeds in `nuget.config` that a policy does not approve, and SUPER-SUP-002 for
  prerelease dependencies in production projects.
- Add SUPER-AI-003 to SUPER-AI-007 for [AI steps, coding agents and MCP servers](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md#super-ai-003).
  They report AI output that becomes a command or a query without a check, mail and documents that reach an AI step without a
  guardrail, MCP servers without an exact version or outside your list, coding agents that never ask, and AI steps in a loop without a limit.
- Set severity, credential names, the entropy threshold, approved hosts, approved MCP servers, approved feeds, production projects and suppressions in
  Studio or in an [Automation Ops policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md).
- Count the [AI calls](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of each job with their duration, tokens and estimated UiPath units, and send them to
  Application Insights, OpenTelemetry, the security event files and your own sinks. The numbers are estimates and not billing data. Counting is on by default. The package now depends on
  M.Super.Extensions, which brings the rules SUPER-001 to SUPER-009 along.
- Add budgets for a job and for a process and day. A used up budget is reported once. An operator can set a limit that
  a project cannot raise. A budget counts as used up if Super cannot read it or the total of its process.
  A [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md#settings-with-their-own-rule) can lower it for all robots.
- Add **Get AI Usage Summary** to read the counts, and to stop a workflow before an AI step with
  `AiBudgetExceededException`. The activities of M.Super.Mcp.Activities and **Run Coding Agent** of
  M.Super.CodingAgents.Activities check the budget themselves.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Governance.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
