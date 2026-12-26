![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Mcp.Activities

Use tools, resources and prompts of Model Context Protocol (MCP) servers in Windows and cross-platform projects.
**MCP Client Scope** starts a server on the robot or connects to one over HTTPS. **List MCP Tools**, **Call MCP
Tool**, **List MCP Resources**, **Read MCP Resource** and **Get MCP Prompt** work inside it. The robot talks to the server
directly, without Integration Service. The workflow chooses the tool. No model takes part.

## Call a tool

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the Studio designer dependency
   and install this package.
2. Set **Project Settings → MCP → Allowed servers and tools**. A blank list allows nothing:

   ```json
   {"servers":[{"url":"https://mcp.example.com/mcp","tools":["search_orders"]}]}
   ```

3. Place **Super Initialize** first if you want an audit record of each call.
4. Add **MCP Client Scope**. Select **Streamable HTTP** and set **URL**, or keep **Stdio** and set **Command**
   and **Arguments**.
5. Put **Call MCP Tool** into the body and check **Is error** after it.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/mcp-client) starts a public test
server with `npx`.

## Know the rules

- The workflow can use only the servers and tools in the list. It is checked before a program starts or a request
  leaves the robot.
- `npx`, `uvx` and similar programs need a package with an exact version.
- A local server gets only the environment variables that both the scope and the list name, and those that programs
  need to start. It ends with the scope, together with the processes that it started.
- Credentials are `SecureString` inputs. Only sign-in without a user is possible: a bearer token, a header or OAuth
  client credentials.
- Results come from somebody else. Check them before you pass them to a model.
- The package supports the protocol revisions 2026-07-28, 2025-11-25 and 2025-06-18.

Read the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/mcp.md) for sign-in, limits, errors and a comparison with
UiPath's MCP connector. Runs on a licensed Robot and in Studio are
[still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-mcp-activities).

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Mcp.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Mcp.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Mcp.Activities.dll` against the release workflow and commit.
