# M.Super.CodingAgents.Activities

## Unreleased

- Add [Coding Agent Scope and Run Coding Agent](https://github.com/marius-bughiu/super-activities/blob/main/docs/coding-agents.md)
  for Claude Code and the Codex CLI. A step gives a prompt to the agent and returns the text, a structured answer, the
  tokens, the estimated costs, the session and the tools that the agent could not use.
- An agent can only read files unless the scope and the new setting **Most access** of the project or the machine both permit
  changes. It gets only the variables of the robot that programs need to start. A timeout or the end of the job stops it together
  with the programs that it started.
- With Super Initialize, each run writes one audit record and passes the trace of the job on to the agent.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.CodingAgents.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
