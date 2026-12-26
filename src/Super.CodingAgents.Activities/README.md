![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.CodingAgents.Activities

Give a task to Claude Code or the Codex CLI in Windows and cross-platform projects. **Coding Agent Scope** sets the
agent, the folder, the access and the limits. **Run Coding Agent** sends a prompt and returns the text, a structured
answer, the tokens and the session. You install the agent yourself and need an account with its vendor.

## Ask an agent

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the Studio designer dependency
   and install this package.
2. Install Claude Code or the Codex CLI for the user of the robot.
3. Place **Super Initialize** first if you want an audit record of each run.
4. Add **Coding Agent Scope**. Choose the agent, a folder with only the files that it needs and the API key from a
   Credential asset.
5. Put **Run Coding Agent** into the body and set **Prompt**.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/coding-agents) asks a question about a
folder and gets a JSON answer.

## Know the rules

- An agent can only read files by default. To let it change files, select **Edit files** in the scope and set **Project
  Settings → Coding agents → Most access** to `EditFiles`. There is no option that skips the checks of the agent.
- The agent gets no variables of the robot, apart from those that programs need to start. Its API key is only in its environment.
- A timeout or the end of the job stops the agent together with the programs that it started.
- The agent runs with the rights of the robot account. **Codex can read every file of this account.** Use an account or
  a machine with few rights.
- Text in files and prompts can mislead an agent. Do not trust its answer like your own text.

Read the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/coding-agents.md) for limits, costs and errors.
No run with a real agent, on a licensed Robot or in Studio has been done. These checks are
[still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-coding-agent-activities).

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.CodingAgents.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.CodingAgents.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.CodingAgents.Activities.dll` against the release workflow and commit.
