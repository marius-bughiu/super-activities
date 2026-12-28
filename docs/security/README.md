# Security review pack

Use these pages to decide whether Super packages may run on your Robots. They answer the usual questions of a
security review: what a package connects to, what it sends, what it stores, which rights it needs and what happens
when it fails.

| | |
| --- | --- |
| **Last review** | 2026-12-24, by reading the source in this repository |
| **Covers** | The next release of each package. For the 1.0.1 packages on NuGet.org, read the [remediation guide](../telemetry-remediation.md). |
| **Not checked yet** | A licensed Robot, Studio and live cloud services. The [open checks](../robot-compatibility.md#verify-the-security-review-pack) list them. |
| **Is not** | A certification, an audit report or legal advice |

If you find a weakness, [report it privately](../../SECURITY.md#report-a-vulnerability-privately).

## Packages

Each page has the same sections, so you can compare packages. "On request" means that a workflow or an operator must
ask for it.

| Package | Connects to | Writes to disk | When it fails |
| --- | --- | --- | --- |
| [M.Super.Activities](M.Super.Activities.md) | Nothing | Nothing | The workflow gets the error |
| [M.Super.Json.Activities](M.Super.Json.Activities.md) | Nothing | The JSON Lines file of a step | The step reports it |
| [M.Super.Extensions.Abstractions](M.Super.Extensions.Abstractions.md) | Nothing | Nothing | Does not apply |
| [M.Super.Extensions.Core](M.Super.Extensions.Core.md) | Orchestrator, on request | Nothing | The caller gets the error |
| [M.Super.Extensions](M.Super.Extensions.md) | Orchestrator or your telemetry destination, on request | A copy of the operator's signed policy, on request | The job continues without extensions |
| [M.Super.AppInsights.Activities](M.Super.AppInsights.Activities.md) | **Application Insights**, its sign-in service, and Microsoft's usage statistics | Unsent events, on request | The job continues |
| [M.Super.Audit.Activities](M.Super.Audit.Activities.md) | Your key service, storage and time-stamping authority, on request | Signed records and copies of attached files, on request | The job continues |
| [M.Super.Banking.Activities](M.Super.Banking.Activities.md) | Nothing | The payment file of a step | The step fails |
| [M.Super.Calendar.Activities](M.Super.Calendar.Activities.md) | Nothing | Nothing | The step fails |
| [M.Super.CodingAgents.Activities](M.Super.CodingAgents.Activities.md) | A coding agent on the same computer, which contacts its vendor | A schema during a run | The step fails |
| [M.Super.Guardrails.Activities](M.Super.Guardrails.Activities.md) | Nothing | Nothing | The text is rejected or flagged |
| [M.Super.Config.Activities](M.Super.Config.Activities.md) | Orchestrator, on request | Nothing | The step fails. A feature flag gives its default value. |
| [M.Super.Coordination.Activities](M.Super.Coordination.Activities.md) | The database, Redis or blob container in the step | Nothing | The step fails |
| [M.Super.Data.Activities](M.Super.Data.Activities.md) | Nothing | The file of a step | The step fails |
| [M.Super.DataProtection.Activities](M.Super.DataProtection.Activities.md) | Nothing | Nothing | The step fails |
| [M.Super.Diagnostics.Activities](M.Super.Diagnostics.Activities.md) | Nothing | Recordings and reports, on request | The job continues |
| [M.Super.Edi.Activities](M.Super.Edi.Activities.md) | Nothing | The files of a step | The step fails |
| [M.Super.Http.Activities](M.Super.Http.Activities.md) | The token server, key set and GraphQL addresses in the workflow | Encrypted tokens, on request | The step fails |
| [M.Super.Mcp.Activities](M.Super.Mcp.Activities.md) | The MCP server in the step, or a local program that it starts | Nothing | The step fails |
| [M.Super.Messaging.Activities](M.Super.Messaging.Activities.md) | Nothing without a broker package | Nothing | The step fails |
| [M.Super.Messaging.Kafka.Activities](M.Super.Messaging.Kafka.Activities.md) | Your Kafka brokers | Nothing | The step fails |
| [M.Super.Messaging.RabbitMQ.Activities](M.Super.Messaging.RabbitMQ.Activities.md) | Your RabbitMQ server | Nothing | The step fails |
| [M.Super.Messaging.ServiceBus.Activities](M.Super.Messaging.ServiceBus.Activities.md) | Your Service Bus namespace | Nothing | The step fails |
| [M.Super.OpenTelemetry.Activities](M.Super.OpenTelemetry.Activities.md) | **Your OpenTelemetry collector or backend** | Small files that name the source of metrics | The job continues |
| [M.Super.SecOps.Activities](M.Super.SecOps.Activities.md) | The server in a certificate check, on request | Nothing | The step fails |
| [M.Super.Siem.Activities](M.Super.Siem.Activities.md) | Splunk, Microsoft Sentinel, syslog and Orchestrator, on request | Security events, on request | The job continues |
| [M.Super.Testing.Activities](M.Super.Testing.Activities.md) | Nothing | Snapshots of tests, on request | The step reports it |
| [M.Super.Governance.Activities](M.Super.Governance.Activities.md) | Nothing | AI usage of a process, on request | AI calls stop at a budget |
| [M.Super.Cli](M.Super.Cli.md) | Orchestrator, package feeds, Git servers, public advisories or a trace store | Reports and edited projects | The command fails |

The same facts from another angle:

- [Local files](local-artifacts.md): every file with its place, lifetime and removal
- [Cryptography](cryptography.md): every algorithm with its key
- [Robot host hardening checklist](host-hardening.md): what to set on the machine
- [Control mapping](control-mapping.md): SOC 2, ISO/IEC 27001, NIST SP 800-53 and PCI DSS
- [Telemetry conventions](../telemetry/1.2.0.md): the name of every telemetry field
- [How to verify a release](../../SECURITY.md#verify-a-release) and why [the DLLs are not signed](../package-signing.md)

## Data flow

Each frame marks a trust boundary. The numbers refer to the table below.

```mermaid
flowchart TB
    subgraph robotMachine["Robot machine"]
        packageFolder["Package folder"]
        operatorSettings["Machine settings and environment"]
        subgraph jobProcess["Job process"]
            workflow["Workflow"]
            superPackages["Super packages"]
            azureSdk["Azure SDK"]
        end
        mcpProgram["Local MCP server"]
        codingAgent["Coding agent"]
        localFiles["Local files"]
    end
    subgraph buildMachine["Build machine"]
        superTool["super command"]
    end
    feeds["Package feeds"]
    orchestrator["Orchestrator"]
    tokenServer["Token, key set or GraphQL server"]
    insights["Your Application Insights resource"]
    signIn["Entra ID or VM metadata"]
    statistics["Microsoft usage statistics"]
    collector["Log collector"]
    telemetry["Your OpenTelemetry collector, Splunk, Microsoft Sentinel or syslog receiver"]
    evidence["Your key service and audit storage"]
    shared["Your message broker, lock server or MCP server"]
    advisories["Public advisories, trace stores and Git servers"]
    checked["Server in a certificate check"]

    feeds -->|"1"| packageFolder
    packageFolder -->|"2"| superPackages
    operatorSettings -->|"3"| superPackages
    workflow -->|"4"| superPackages
    superPackages -->|"5"| azureSdk
    azureSdk -->|"5"| insights
    azureSdk -->|"6"| signIn
    azureSdk -->|"7"| statistics
    superPackages -->|"8"| orchestrator
    superPackages -->|"9"| tokenServer
    superPackages -->|"10"| localFiles
    localFiles -->|"11"| collector
    superTool -->|"12"| feeds
    superTool -->|"12"| orchestrator
    superTool -->|"12"| advisories
    superPackages -->|"13"| telemetry
    superPackages -->|"14"| evidence
    superPackages -->|"15"| shared
    superPackages -->|"15"| mcpProgram
    superPackages -->|"16"| checked
    superPackages -->|"15"| codingAgent
```

| Flow | What moves | Details |
| --- | --- | --- |
| 1, 2 | Packages from a feed to the package folder, and from there into the job | [SUPER-H004 to H009](host-hardening.md#super-h004) |
| 3 | Settings and secrets of the operator | [Order of the sources](../configuration.md#choose-a-source) |
| 4 | Activity names, states and times. Argument values and log messages only if someone turns them on. | [What can leave a workflow](../telemetry-capture.md) |
| 5 | A request for the job, its activities and its faults, over HTTPS | [Data](M.Super.AppInsights.Activities.md#data) |
| 6 | A client ID with a secret or a federated token, or a request to the Azure host, in exchange for a token | [Destinations](M.Super.AppInsights.Activities.md#destinations) |
| 7 | Usage statistics of the SDK. **On by default** until you set two variables. | [How to stop them](M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds) |
| 8 | Read requests for jobs, assets, queues and bucket files of one folder, such as the operator's [signed policy](../signed-policy.md). The forwarder of [Orchestrator events](../orchestrator-events.md) also reads the audit and changes one asset. The Robot also sends its own log there. | [Orchestrator](M.Super.Extensions.Core.md#destinations) |
| 9 | Credentials in exchange for a token, a request for public keys or a GraphQL document with variables and optional credentials | [HTTP requests](M.Super.Http.Activities.md#destinations) |
| 10, 11 | Reports, security events, the audit trail and the files that a step writes | [Local files](local-artifacts.md) |
| 12 | Package names and versions, a read request for jobs, access rights or a trace, or a request of your local `git` for a repository | [The super command](M.Super.Cli.md#destinations) |
| 13 | Spans, metrics, log messages if turned on, or security events | [OpenTelemetry](M.Super.OpenTelemetry.Activities.md#data) and [Splunk, Microsoft Sentinel or syslog](M.Super.Siem.Activities.md#destinations) |
| 14 | A digest to sign, signed records, and the files of **Attach Evidence File** | [Audit trail](M.Super.Audit.Activities.md#destinations). Off by default. |
| 15 | What the workflow sends: messages, hashed names of locks, arguments of tools, and the prompt and the API key for a coding agent. Messages, calls of tools and coding agents also have the trace of the job. | [Messaging](M.Super.Messaging.Activities.md), [Coordination](M.Super.Coordination.Activities.md#destinations), [MCP](M.Super.Mcp.Activities.md#destinations) and [coding agents](M.Super.CodingAgents.Activities.md#destinations) |
| 16 | A TLS handshake with the server name, to a host and port in the workflow. No data follows. | [Certificate checks](M.Super.SecOps.Activities.md#destinations) |

By default the requests in flows 5 to 9 and 12 to 14 go through the [proxy of the machine](M.Super.Extensions.Core.md#proxy). For flow 15 the
page of each package says what applies. Flow 16 and the [syslog receiver](../syslog.md) in flow 13 never use a proxy. The diagram leaves the proxy out. A request to the Azure host for a token never uses a proxy.

Your firewall log can also show requests that belong to no package. Windows and .NET make them to look up host names and to
check the certificate of a server. Windows loads
[lists of trusted certificates](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/configure-trusted-roots-disallowed-certificates)
from `ctldl.windowsupdate.com`. .NET can load a
[missing issuer certificate](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy.disablecertificatedownloads)
from the address that the server's certificate names.

## Threats

This section follows the four steps in
[Microsoft's threat modeling guidance](https://learn.microsoft.com/en-us/azure/security/develop/threat-modeling-tool). The diagram above
is the first step. The table identifies threats, says what Super does about each one, and links the test or tool that
validates it. **Kind** uses the [STRIDE](https://learn.microsoft.com/en-us/azure/security/develop/threat-modeling-tool-threats) categories.

Super trusts three things and cannot protect a job from them:

- **Code in the job.** The workflow and every package in it run in one process with the rights of the Robot account.
- **Administrators of the machine**, and everyone who can set the environment variables of a job.
- **The Robot, .NET and the operating system.**

| ID | Kind | Threat | What Super does | Validated by | What remains |
| --- | --- | --- | --- | --- | --- |
| T1 | Elevation of privilege | A planted DLL loads as an extension | Loads extensions only from direct dependencies that declare one. **Allowed extension types** narrows this further. | [`AnUndeclaredAssemblyInTheApplicationDirectoryIsNeverLoaded`](../../tests/Super.Extensions.Tests/ProjectDiscoveryTests.cs) | An accepted package has all rights of the job. |
| T2 | Tampering | A package is replaced on its way to the Robot | NuGet.org signs each package, and GitHub attests the build. The Robot can [require trusted signers](host-hardening.md#super-h007). | [`test_example_config_needs_every_signer`](../../tools/release-checks/test_security_pack.py) and the [release check](../../tools/release-checks/verify.py) | NuGet does not check a package again after it unpacks it. |
| T3 | Information disclosure | Passwords or personal data get into telemetry | Capture is off by default. Names, types and patterns are filtered before a sink sees a value. | [`CapturedArguments_NeverCarrySecrets_AndUseTheSafeForms`](../../tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs) | The filter can miss data in free text. |
| T4 | Information disclosure | Events reach the wrong server | Checks certificates. Refuses redirects outside Azure. With Entra sign-in, accepts only Azure hosts. | [`ARedirectCannotMoveEventsOutsideAzure`](../../tests/Super.AppInsights.Activities.Tests/AzureMonitorEventSinkTests.cs), [`TrustedAuthorityDoesNotOverrideExpiryOrHostValidation`](../../tests/Super.Extensions.Tests/OutboundTransportTests.cs) | Whoever sets the connection string chooses the server. A collector of your own can use unencrypted `http://`, and a [syslog receiver](M.Super.Siem.Activities.md#destinations) unencrypted `tcp://`. |
| T5 | Information disclosure | The Azure SDK sends the machine name and instrumentation key to Microsoft | Documents [two variables](host-hardening.md#super-h012) that stop it. Live metrics are always off. | Recorded by hand on 2026-12-23. The [check on a Robot](../robot-compatibility.md#verify-the-security-review-pack) is open. | It is on until you set the variables. Your own resource also gets the machine name. |
| T6 | Tampering | A project changes what the operator decided | Takes the off switches, the folders and the switches for snapshots, security events and the audit trail only from the environment and a [protected file](host-hardening.md#super-h010). A recorder that the operator turned on ignores project settings. A [signed policy](../signed-policy.md) wins over projects for every setting in it. | [`AWorkflowCanNeitherAuthorizeOutputNorHideTheOperatorsChoice`](../../tests/Super.Siem.Activities.Tests/SecuritySettingsTests.cs), [`WorkflowInputsCannotTurnOffOrChangeOperatorSettings`](../../tests/Super.Diagnostics.Activities.Tests/FailureLifecycleTests.cs), [`WindowsRequiresAdminOwnershipAndRestrictsParentReplacementAndFileWrites`](../../tests/Super.Extensions.Tests/MachineConfigurationTests.cs) | A project can leave out a package or break its own settings. It can [leave out security events](../security-events.md#keep-a-project-from-removing-events) until the operator sets more variables. For all other settings its inputs win over the file. The right to edit process variables in Orchestrator gives the power of the operator. **On Windows any user can create the folder of the protected file first and so [stop all extensions](host-hardening.md#super-h010).** Create it before. |
| T7 | Repudiation | Security events are missing or changed | Writes events to disk while the job runs, usually within a fraction of a second. Lets the operator override the settings of a project. The [audit trail](../audit-trail.md) signs the records, so a later change shows. | [`OneRunAppendsCompleteLinesToOnePrivateFile`](../../tests/Super.Siem.Activities.Tests/SecurityFileTests.cs) | A project can leave out the package. The Robot account can change the files of the security events. Code in a job can also write false records into the audit trail. |
| T8 | Information disclosure | Another account reads reports on the disk | Writes only to a local folder that the operator chooses, and deletes old files | [`CreatesPrivateDirectoriesAndPublishesOneCompleteLineWithoutABom`](../../tests/Super.Diagnostics.Activities.Tests/FlightFilesTests.cs) | The files are plain text. On Windows they have the [permissions of the folder](host-hardening.md#super-h013). |
| T9 | Information disclosure | A token or client secret is stolen | Rejects secrets in project settings and keeps them out of errors. Encrypts the optional token cache. | [`ServicePrincipalResolvesCredentialOnceAndRejectsPlainStudioSecrets`](../../tests/Super.AppInsights.Activities.Tests/ConfigurationTests.cs), [`PersistsOnePrivateCiphertextAndIsolatesMemoryOnlyRequests`](../../tests/Super.Http.Activities.Tests/OAuthDiskTests.cs) | Other programs under the Robot account can read its memory, environment and cache. |
| T10 | Elevation of privilege | Super reads more from Orchestrator than intended | Only sends read requests for one folder, with the scope that the caller names. Refuses credential assets. | [`RejectsCredentialsAndUnmatchedOrMalformedAssets`](../../tests/Super.Extensions.Core.Tests/OrchestratorContractTests.cs) | The Robot's own role can allow more than Super needs. |
| T11 | Denial of service | Telemetry slows down or stops a job | Limits queues and waiting time, and turns off an extension that keeps failing | [`FailingExtension_DoesNotAbortWorkflow_AndOtherExtensionsGetEveryEvent`](../../tests/Super.Extensions.Tests/FailureIsolationTests.cs) | Events can be lost. The end of a run can wait some seconds for delivery. |
| T12 | Denial of service | A crafted workbook or JSON file exhausts the job | Limits the size and depth of each file, and follows no external link | [`BoundsArchiveExpansionXmlStructureAndSharedStringReuse`](../../tests/Super.Config.Activities.Tests/WorkbookLayerTests.cs) | The schema must come from a source that you trust. |
| T13 | Tampering | Text from outside instructs a language model | Flags known patterns, marks untrusted text, and rejects output if the policy cannot be read | [`WithoutAccessToPolicyTheDecisionFailsClosedAndOtherChecksRemainLocal`](../../tests/Super.Guardrails.Activities.Tests/DisabledPolicyTests.cs) | New wording can pass. Do not give a model rights that it does not need. |
| T14 | Tampering | Somebody changes a release | Protected tags, an approval, fixed action versions, and publishing without a stored key | [check-settings.sh](../../tools/release-checks/check-settings.sh) and the [workflow check](../../.github/workflows/ci.yml) | One maintainer tags and approves releases. |
| T15 | Elevation of privilege | An MCP server or a message from a broker makes the workflow do something else | Calls only the servers and tools on a list and limits sizes and times. Returns the content as data. | [`AServerOutsideOfTheListDoesNotStart`](../../tests/Super.Mcp.Activities.Tests/PolicyTests.cs), [`AMessageAboveTheLimitEndsTheConnection`](../../tests/Super.Mcp.Activities.Tests/ProcessTests.cs) | The author decides what the workflow does with the answer. Treat it as untrusted text. A local server has the rights of the Robot account. |
| T16 | Denial of service | Another job holds a lock or a shared limit | Gives up after a time limit and ends a lock when its holder is gone | [`KilledHolderFreesTheLockWithinTheDocumentedBound`](../../tests/Super.Coordination.Activities.Tests/BackendTests.cs) | Everyone with write access to the store can block or release locks. |
| T17 | Elevation of privilege | Text in a file or a prompt makes a coding agent do something else | Gives it only the variables of the Robot that programs need to start. It can only read, unless the scope and the setting **Most access** permit changes. Stops it after a time limit. | [`MoreAccessThanTheProjectPermitsStartsNothing`](../../tests/Super.CodingAgents.Activities.Tests/SettingTests.cs), [`TheAgentGetsNoVariablesOfTheJob`](../../tests/Super.CodingAgents.Activities.Tests/RunTests.cs) | The agent runs with the rights of the Robot account and enforces the access itself. Codex can read every file of this account. |

## Keep this pack current

Update the page of a package in the same pull request that adds or changes one of these:

- a destination or a field that leaves the machine
- a local file or how long it stays
- a secret, an environment variable or a permission
- an algorithm
- what happens when something fails

```bash
python3 -B tools/release-checks/security_pack.py
```

CI runs [this check](../../tools/release-checks/security_pack.py). It fails if

- a package in [release.json](../../.github/release.json) has no page. It then prints the outline for a new one.
- a page lacks a section or is not in the table above.
- a page leaves out one of these names from the code of the package or from a shared file that it compiles:
  - an environment variable that starts with `APPLICATIONINSIGHTS_`, `AZURE_`, `IDENTITY_`, `MSI_`, `OTEL_` or `SUPER_`
  - a file name that ends with `.bin`, `.cache`, `.csv`, `.db`, `.json`, `.jsonl`, `.log` or `.txt`
  - the beginning of a file name in the form `super-<name>-`
  - the host of an `http://` or `https://` address, unless the address only names a file format
- a page leaves out an algorithm from the [inventory](cryptography.md#inventory).
- a page names a library version that the package no longer uses.
- a link to a test, script or page is broken.

**The check cannot tell whether a page is true.** It does not see other names, a name that the code puts together, or what a
library does on its own. The Azure sign-in hosts come from a library, for example. Read the code, and record the network traffic
after an update of the Azure libraries.

Before each release the maintainer [reviews the pages](../../CLAUDE.md#release-trains) of its packages, sets the date above and
says in the changelog of the package what changed in the pack.

### Facts that expire

| Look again | Fact | Where |
| --- | --- | --- |
| At each release | Support dates of the Robot versions | [SUPER-H001](host-hardening.md#super-h001) |
| At each update of the Azure libraries | Destinations and fields that the libraries add | [App Insights](M.Super.AppInsights.Activities.md) |
| Before May 2027 | Signing certificate of NuGet.org | [SUPER-H007](host-hardening.md#super-h007) and [NuGet.example.config](NuGet.example.config) |
| Before December 2027 | Signing certificate of UiPath | The same |
| When a standard changes, for example SOC 2 in 2027 | Numbers of the controls | [Control mapping](control-mapping.md) |
