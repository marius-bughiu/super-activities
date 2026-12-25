# M.Super.Mcp.Activities

## Unreleased

- Add [MCP Client Scope](https://github.com/marius-bughiu/super-activities/blob/main/docs/mcp.md) for Model
  Context Protocol servers over stdio and Streamable HTTP, with the protocol revisions 2026-07-28, 2025-11-25
  and 2025-06-18. It starts a local server with a clean environment and ends it together with the processes that it
  started. A remote server gets a bearer token, an API key or an OAuth client credentials token.
- Add List MCP Tools, Call MCP Tool, List MCP Resources, Read MCP Resource and Get MCP Prompt. Each call writes
  one audit record with a keyed hash of its arguments and passes on the trace of the job.
- Add the project setting **Allowed servers and tools**. A project without it can use no server. The list also names
  the environment variables that a scope may set.
- The operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md#settings-with-their-own-rule) can narrow this list for all robots.
- Stop before a call with `AiBudgetExceededException` when an
  [AI budget](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of M.Super.Governance.Activities is used up.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Mcp.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
