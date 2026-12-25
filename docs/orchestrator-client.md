# ADR · Call Orchestrator directly from the shared .NET client

**Accepted for [PLT-15](https://github.com/marius-bughiu/super-activities/issues/130).** See
[the integration guide](orchestrator.md) for what has been tested and the steps for a live tenant.

## Context

Activities can ask the Robot for credentials. A tool outside the job needs its
own identity. Job listings and asset reads still have the same folder, paging,
network and rate-limit requirements. We also need a client in processes that
never load an activity assembly.

## Decision

Ship `M.Super.Extensions.Core` as a separate .NET 6 library with a single
package dependency on `M.Super.Extensions.Abstractions`. Core contains the HTTP
profile and the Orchestrator client. The contracts package remains suitable
for observers that make no network calls. The Robot adapter stays in
`M.Super.Extensions`, alongside executor feature detection and workflow
configuration. The `super` tool bundles both portable assemblies. A worker
or standalone activity that needs the client can reference Core without
adding UiPath, CoreWF or a designer to its dependency graph.

Use the typed client for requests from a job, for unattended services, and
for `super jobs`. It reuses the [outbound policy](outbound-http.md) for
both API calls and token grants. The Robot supplies its own resource URL and
token. The CLI must take its endpoint from the operator. A workflow under
inspection must never choose where the CLI sends its credentials.

Keep the surface small. Each new read needs an explicit permission check
in the integration plan, a response contract, an endpoint-specific page cap
and tests for refused requests. Returning arbitrary response bodies would
expose fields such as job arguments. Arbitrary destination URLs and OData
continuation links could carry a token outside its deployment.

The client reads text assets and bucket files for the [signed policy](signed-policy.md). For a bucket file it follows
the one address that Orchestrator signs. It requires HTTPS, limits the size and never sends the Orchestrator token to another server.

## When to use UiPath CLI

For an interactive tool or an existing build step with a managed login,
prefer a pinned `uip` command when it already owns the operation, particularly
project restore, analysis and packaging. Parse its JSON in a separate adapter
with a tested schema, exit status, cancellation and output size limit.
Use [the existing project checks](robot-compatibility.md) as the example.
Keep authentication, token refresh and API requests inside that tool when
choosing this path. Never scrape its login cache.

At implementation time, `@uipath/cli` and `@uipath/orchestrator-tool`
1.208.0 both ran under Node.js. We checked `uip login --help`,
`uip or jobs list --help`, `uip or assets get --help` and `uip api --help`
without signing in. The installed login help includes a standalone authority
such as `https://host/identity` in addition to the Cloud, Public Sector and
Suite cases in the [login guide](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-login).
The jobs command exposes folder paths and keys and can emit JSON.
A local mixed installation with 1.208.0 CLI and 1.208.1 Orchestrator tooling
failed during help. Pin and test both tools together before adopting a wrapper.

## Consequences

The release train builds Abstractions, Core and the workflow runtime in
dependency order. Changes in either bundled library also rebuild the tool.
We own the supported endpoint contracts, including changes in UiPath API
versions. Contract replays and local HTTPS tests detect client regressions.
Only a deployment test can establish tenant-specific permissions, Robot
scope availability or the tenant's actual rate-limit bucket.
