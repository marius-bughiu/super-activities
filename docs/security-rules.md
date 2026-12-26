# Find credentials and unsafe calls before publishing

**M.Super.Governance.Activities** adds fifteen rules to Workflow Analyzer in Studio and in the
UiPath CLI. They read Visual Basic and C# workflows. The rules change nothing at
run time. The [AI budgets](ai-usage.md) in the same package need Super Initialize. The rules do not. We have [not verified](#limits) the rules in Studio yet.

| Rule | Default | What it reports |
| --- | --- | --- |
| [SUPER-AI-003](#super-ai-003) | Warning | Output of an AI step that becomes a command, a script or a SQL query without a check. |
| [SUPER-AI-004](#super-ai-004) | Warning | Text from a mail, a document or a web page that an AI step receives without a guardrail. |
| [SUPER-AI-005](#super-ai-005) | Warning | An MCP server without an exact version, or one that your policy does not list. |
| [SUPER-AI-006](#super-ai-006) | Warning | A coding agent that starts without its permission checks and without a stated reason. |
| [SUPER-AI-007](#super-ai-007) | Warning | An AI step in a loop that has no limit. |
| [SUPER-SEC-001](#super-sec-001) | Warning | A credential written into a workflow. |
| [SUPER-SEC-002](#super-sec-002) | Warning | A credential written into `project.json` or a configuration file. |
| [SUPER-SEC-003](#super-sec-003) | Warning | An `http://` address, or a certificate check that is turned off. |
| [SUPER-SEC-004](#super-sec-004) | Warning | A SQL query that joins values into its text while **Parameters** is empty. |
| [SUPER-SEC-005](#super-sec-005) | Info | A command, script or program path that is built at run time. |
| [SUPER-SEC-006](#super-sec-006) | Warning | A credential written to a log. |
| [SUPER-SEC-007](#super-sec-007) | Info | A credential activity that is not marked **Private**. |
| [SUPER-SEC-008](#super-sec-008) | Info | A protected credential converted to plain text. |
| [SUPER-SUP-001](#super-sup-001) | Warning | A package feed in `nuget.config` that your policy does not approve. |
| [SUPER-SUP-002](#super-sup-002) | Warning | A prerelease dependency in a project that your policy marks as production. |

## Start with one project

1. Install **M.Super.Governance.Activities** from your NuGet feed in Studio. To cover all projects
   without a dependency in each one, [deploy the package with a policy](governance.md#make-the-rules-available).
2. Run **Analyze Project**. A finding names the activity and the property, or the file and the key.
   It names the kind of credential and never shows the value or its length.
3. Treat a reported credential as exposed. Replace it at its provider first. Then read the new one
   from an Orchestrator asset. Older package versions and the project history still hold the old value.
4. Set the severity you want to enforce in the [policy](governance.md#configure-a-studio-policy-in-automation-ops).
   Publishing stops only on **Error**, and no rule in this package starts at that level.

A clean result does not prove that a project holds no credentials. Read the [limits](#limits)
before you rely on it.

The rules need no activity from this package in a workflow. UiPath's [ST-USG-010](https://docs.uipath.com/studio/standalone/2026.10/user-guide/st-usg-010)
can therefore report the dependency as unused, and [Remove Unused](https://docs.uipath.com/studio/standalone/2026.10/user-guide/managing-dependencies)
can delete it together with the rules. To keep the package in every project, add
`M.Super.Governance.Activities` to the `RequiredPackages` of ST-USG-027 in your policy.

## SUPER-AI-003

The rule follows the output of an AI step through the variables of the workflow. It reports the output when it becomes part of

- **Command text** of Invoke PowerShell,
- **File name** and **Arguments** of Start Process and Open Application,
- **Code** of the Python script activities,
- **SQL query** or **SQL command** of Execute Query and Execute Non Query,
- a value that starts a program in **Invoke Code**, in the places that [SUPER-SEC-005](#super-sec-005) lists.

An AI step is [Run Coding Agent](coding-agents.md), or an activity, a connector or an HTTP request to a host from the
[lists for AI usage](ai-usage.md#what-counts-as-an-ai-call) that calls a model or an agent. Document Understanding does not count here, because
it returns fields. The rule names the variable and the AI step.

The rule is silent if the workflow checks the variable, or a copy of it, in any place. These count as a check:

- a condition, also the one of a loop, or an assignment to a Boolean, unless it only asks whether the text is empty,
- **Check Output Policy**, **Validate JSON Schema**, **Validate Arguments**, **Validate Data Table**, **Is Match** and **Switch**,
- **Invoke Workflow File** and **Invoke Code** that receive the variable, because they can contain a check.

An expression can also check the value that it passes on, as in `If(allowed.Contains(answer), answer, "report")`. This counts for the place that
receives the result. For **Validate Arguments**, the name in **Rules** counts, not the text of the rule.

Code that starts a program itself does not count for other activities. The rule gives no finding for that code if it checks or changes the value,
and it follows the value only [in simple cases](#limits).

The rule does not judge how good a check is. It also stays silent for a length, a number, a comparison, the key of a lookup and text that is
encoded for a URL.

Compare the output with a fixed list, or let the model choose between names that your workflow maps to commands. Pass a value to a query through
**Parameters**. For example, `If(answer = "export", "export.exe", "convert.exe")` gives no finding.

## SUPER-AI-004

A mail or a web page can contain instructions for the model. The rule reports a variable with such text in an input of an AI step when
no **Screen Prompt Injection** or **Wrap Untrusted Text** receives that variable or a copy of it. **Invoke Workflow File** and **Invoke Code** that
receive it also count. See [the guardrails](guardrails.md) and what they can miss. The text comes from

- **mail**: the activities of UiPath's Mail, Microsoft 365 and Google Workspace packages that read messages,
- **a document**: the activities that read the text of a PDF, XPS or Word file or of a Google document,
- **a web page**: the activities that read text or tables of a window, inside **Open Browser**, **Attach Browser** or **Use Application/Browser** with a URL.

The rule gives one finding for each AI step. It does not know messages that a connector of Integration Service reads, queue items, or files
from **Read Text File**. A wrapped text is in the output of **Wrap Untrusted Text**, so send that variable to the AI step.

## SUPER-AI-005

The rule reads each [MCP Client Scope](mcp.md). Without a parameter it reports a server that a package launcher such as `npx`, `uvx` or `docker`
downloads without an exact version. The scope refuses such a server at run time too, unless **Allow unpinned package** is on. If
the command or the arguments are only known at run time, the rule reports the scope only when **Allow unpinned package** is on.

Set `AllowedMcpServers` to also compare each server with your list. It has the
[format of the MCP setting](mcp.md#allow-servers-and-tools), so you can use the same text for both.

```json
{"servers":[{"command":"npx","arguments":["-y","@contoso/orders-server@1.2.3"]},{"url":"https://mcp.contoso.com/mcp"}]}
```

The rule compares commands, arguments and addresses. An argument that is only known at run time counts as equal. The rule does not compare
environment variables or tools. A list that it cannot read gives a finding for each scope. An address in a finding shows the host only.

The parameter does not change what runs. Use the MCP setting or a [signed policy](signed-policy.md) to stop a server on a Robot.

## SUPER-AI-006

The rule reports a coding agent that starts with an option that removes its questions. It reads **Invoke PowerShell**, **Start Process** and
**Open Application**. In **Invoke Code** it reads `Process.Start`, `Shell` and `AddScript` [in simple cases](#limits).

Only a program that starts counts. A text, a comment or an argument that names an agent gives no finding, and neither does a prompt in quotes
that names an option. The rule also reads the command behind `/c` or `/k` of `cmd`, `-Command` or `-c` of PowerShell and `-c` of `bash`, `sh` and
`zsh`, and the package or command that `npx`, `npm exec` or a similar launcher starts. An option of a launcher that the rule does not know ends the
search, because the next word could be its value. The rule does not see an agent that another program such as `Start-Process` starts, or one in
Python code or in a script file.

The program and its arguments can both have several values, for example from two branches of an **If**. Then the rule gives no finding, because it
does not know which of them belong together.

| Agent | Options |
| --- | --- |
| [Claude Code](https://code.claude.com/docs/en/cli-reference) | `--dangerously-skip-permissions`, `--permission-mode bypassPermissions` |
| [Codex](https://developers.openai.com/codex/cli/reference) | `--dangerously-bypass-approvals-and-sandbox`, `--yolo`, `--sandbox danger-full-access` |
| [Gemini CLI](https://geminicli.com/docs/cli/cli-reference/) | `--yolo`, `-y`, `--approval-mode yolo` |
| [GitHub Copilot CLI](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-programmatic-reference) | `--allow-all`, `--allow-all-tools`, `--yolo` |
| [Cursor CLI](https://cursor.com/docs/cli/reference/parameters) | `--force`, `-f`, `--yolo` |

Allow only the tools that the task needs. If the agent must run without questions, for example in a container without a network, add an
**annotation** with the reason to the activity. Any annotation on the activity itself silences the rule. Options that come from
a file or an argument of the workflow are not visible to the rule.

## SUPER-AI-007

The rule reports an AI step inside **While** or **Do While** if nothing in the workflow limits the loop. Here
[Document Understanding](ai-usage.md#what-counts-as-an-ai-call) counts as an AI step too. A loop has a limit if one of these is true:

- **Max iterations** has a value. Blank, 0 and -1 count as no limit.
- A **Timeout Scope** is around the loop.
- **Get AI Usage Summary** is in the loop.
- A condition or a Boolean value in the loop reads a number, a count or a time, such as `attempts < 3` or `Now < deadline`. The condition
  of a loop inside does not count, because it starts again in each round. Activities in **Comment Out** do not count either.

**Run Coding Agent** checks an [AI budget](ai-usage.md#when-a-budget-is-used-up) itself. The rule does not see this budget, so it reports the step too.

If the rule cannot read the condition of the loop, the finding says so. See the [limits](#limits).

The rule does not check whether the limit works. **For Each** ends with its list and gives no finding. The rule does not see a loop
that a flowchart or state machine draws with arrows.

## SUPER-SEC-001

The rule reads literal text in properties, arguments, defaults of variables and arguments, annotations
and the source of **Invoke Code**. It includes disabled activities, because the published package
still contains them. It reports

- text in a [recognized credential format](#recognized-formats), wherever it appears,
- a literal value under a name that ends like a credential, such as `in_DbPassword` or **Client secret**,
- a credential in an `Authorization` header, a form body, or JSON, XML and script text.

In **Assign** and **Multiple Assign** the name is that of the variable, property or key that receives the value. In code it
also covers each result of a condition, such as `ready ? "..." : "..."` and `Read() ?? "..."` in C#.
Any word of four or more characters can be a password or secret. A token or key needs at least 20
characters, letters and digits, and enough [entropy](#parameters). The rule stays quiet for blanks, GUIDs,
placeholders such as `<password>`, `{0}`, `%PASSWORD%` or `changeme`, references such as
`asset:OrderSystem`, and names that describe a credential, such as `OrderSystemPassword`.
ODBC writes a password in braces, as in `Driver=...;Pwd={Tulip;River}`. The rule reads it there, but a single
word without a digit, such as `{login}`, still counts as a placeholder.

Use **Get Credential**, **Get Secret** or another secret store. UiPath's UX-DBP-029 covers a plain-text
password variable in the modern **Type Into**. This rule leaves that case to it.

## SUPER-SEC-002

This rule needs the whole project. It reads `project.json` and files with these extensions:
`.json`, `.config`, `.settings`, `.xml`, `.yaml`, `.yml`, `.ini`, `.env`, `.properties`, `.toml`,
`.pem` and `.key`. It also reads `.xlsx` and `.xlsm` workbooks with `config` or `settings` in their name.
A finding names the key, the cell or the line. The checks are the same as in SUPER-SEC-001. In JSON and XML,
a key called `value` takes the name next to it or the name of its parent, as in `"adminPassword": { "value": "..." }`.
In YAML, a value can also start on the line below a credential name, plain or after `|` or `>`, and `*orders` stands for the
text behind the last `&orders` above it. The rule reads each value in `{ user: orders, password: ... }`, on one line or on
several, and the same in TOML and `.env` files. In a list such as `password: [ ... ]`, each value has the name of the list.

The rule also reads comments, because an old credential in a comment still ships with the package. It finds entries of JSON
and XML that somebody commented out. In a comment of any other file, only a [recognized format](#recognized-formats) gives a finding.

Store the name of an asset in the file, as [Load Configuration](configuration-activities.md) expects.

- The rule skips `.local`, `.git`, `.objects`, `.screenshots`, `.tmh`, `.nuget`, `.vs`, `node_modules`,
  `bin` and `obj`. It does not follow links and never writes.
- It does not read C# files, scripts or other workbooks.
- It reads up to 2 MiB of each text file. It reads damaged JSON or XML line by line.
- Files other than JSON and XML are read line by line. A text that spans lines keeps its name only in YAML, between braces, and
  between `"""` or `'''` in TOML. In other places only a [recognized format](#recognized-formats) gives a finding. The same
  holds for `*orders` in YAML if the text is not on the line of `&orders`.
- A locked file and a workbook that is damaged, incomplete or over 2 MiB give a finding that says "was not checked".
  A file that takes too long gives a similar finding. The rule then goes on with the next file.
- It stops after 500 of these files, 32 MiB, 2,000 folders, or 10,000 files and folders of any kind. It names the place where it
  stopped. Move large input data out of the project if this happens.

## SUPER-SEC-003

The rule reports

- a literal address that starts with `http://` in an activity, a default value or Invoke Code,
- **Enable SSL certificate verification** set to False in the older HTTP Request activity, or
  **Disable SSL verification** set to True in the current one,
- **Accept all certificates** set to True in the FTP session scope,
- `TrustServerCertificate=True` in a connection string,
- an assignment, code or a script that replaces certificate validation, for example `ServerCertificateValidationCallback = ...`
  or a cast to `RemoteCertificateValidationCallback`. Reading the callback is fine, and so is setting it back to `Nothing` or `null`.

The message names the host only, never a user name or password in the address.
The rule ignores local addresses, XML namespaces and documentation hosts such as `example.com`. Add an
approved internal host to [AllowedHosts](#parameters). A missing switch keeps the default of the activity
and gives no finding. Addresses in configuration files are outside of this rule.

If a server uses a private certificate authority, install its root certificate on the Robot
and keep verification on.

## SUPER-SEC-004

The rule checks **Run Query** and **Run Command** from UiPath.Database.Activities. It reports a query
that joins a value into its text with `&`, `+`, `String.Format` or interpolation while **Parameters** is empty.

```text
"SELECT * FROM Orders WHERE Customer = '" & customerName & "'"
```

Write a placeholder in the query and add the value to **Parameters**.

```text
SELECT * FROM Orders WHERE Customer = @customer
```

The rule follows a query variable and copies of it through **Assign**, **Multiple Assign** and default values in the same
workflow. An assignment that changes the query, such as `query.Trim`, ends the search. Two blocks can use one name for
variables of different types. The rule then reads the type around the activity and the values of both.

- Numbers, dates, Booleans and GUIDs cannot change a query and are fine. This includes text that the expression
  converts, as in `Integer.Parse(in_Id)` or `CDate(in_Day).ToString("yyyy-MM-dd")`. A date format from a variable
  can hold any text, so the rule reports that.
- A table name from a String variable that only ever holds constants is fine too.
- Text that only selects one of two constants, as in `If(in_Country = "DE", "OrdersDe", "Orders")`, still
  gives a finding.
- A stored procedure or a query with at least one parameter gives no finding, so review those yourself.

## SUPER-SEC-005

The rule reports a value that is not literal in

- **Command text** of Invoke PowerShell,
- **File name** and **Arguments** of Start Process and Open Application,
- **Code** of the Python script activities.

A call that reads a file, a folder or an environment variable counts as a value, even with a literal argument as in
`File.ReadAllText("command.txt")`. Paths and names from `Environment`, such as `GetFolderPath` or `UserName`, do not.

The code of **Invoke Code** is always literal in a workflow. There the rule reports a value that reaches

- `Process.Start`, `Shell` or PowerShell's `AddScript`,
- **FileName** or **Arguments** of a `ProcessStartInfo`, through its constructor, its initializer or an assignment.

A local variable of the code counts as a value even if it holds a constant. Declare it with `Const` instead.
A number, a date or a Boolean is fine if the code names its type, as in `Dim copies As Integer`.
The rule does not report `ArgumentList`, which passes each value as one argument. It does not know other ways to
start a program, such as `CreateObject("WScript.Shell")`. The arguments of Invoke Code and of a script are the
right place for values and give no finding.

Many processes have a good reason to build a command, so the default is **Info**. Check that no mail, form or
queue item can reach the value. Compare it with a fixed list where you can.

## SUPER-SEC-006

The rule reports **Log Message**, **Add Log Fields** and **Write Line** when they receive

- a String variable or argument with a credential name, or a copy of it made with **Assign** or **Multiple Assign**,
- a String output with a credential name, such as the password from **Request Credential**, whatever variable receives it,
- a SecureString converted to text,
- a lookup by a credential name in a dictionary or a row, such as `Config("ApiToken")`, `Config!ApiToken` or
  `row.Item("Password")`.

A length, a comparison or an empty check reveals no value and gives no finding, also after `ToString` or `Trim`. Comparisons
include functions such as `String.Equals`, `Contains` and `Regex.IsMatch`. Text that masks the credential, as in
`text.Replace(in_Password, "***")`, is fine too.
The message shows the name of the entry. For a name with a digit it shows `Config(...)`, because that text could be
the credential itself.

The rule does not cover a property such as `settings.ApiToken`. **Private** does not hide what these activities log,
so marking them has no effect here.

## SUPER-SEC-007

Verbose logs include the arguments of an activity unless it is [Private](https://docs.uipath.com/studio/standalone/2026.10/user-guide/protecting-sensitive-information).
The rule reports an activity without that mark if it reads, writes or deletes a credential,
or if it receives or returns a plain-text argument with a credential name.

The rule also accepts a display name that matches `excludedLoggedData` in `project.json`, for example the default
`*password*`. UiPath has no Private option for some activities in Windows projects. Give such an activity a matching
name, for example **Read the password of the order system**, or [suppress the finding](#suppress-a-finding).

Cross-platform projects do not have the option at all, so the rule skips them. It also needs a readable `project.json`.

## SUPER-SEC-008

UiPath's [ST-SEC-009](https://docs.uipath.com/studio/standalone/2026.10/user-guide/st-sec-009) reports a SecureString
variable or argument that an activity converts to String. This rule adds the cases next to it:

- a conversion inside **Invoke Code**, such as `Marshal.PtrToStringUni` or `New NetworkCredential("", value).Password`. A pointer
  counts if the same code or an assignment of the workflow got it from a SecureString, such as with `Marshal.SecureStringToBSTR`,
- `.Password` of a `NetworkCredential` variable or of the output of **Get Username/Password**,
- a conversion of a value whose type the workflow does not declare, such as an entry of a dictionary.

A value that the workflow or the code declares as String was never protected, so it gives no finding here.
Some APIs accept only text. Convert the value in the call itself and keep no copy in a variable.

## SUPER-SUP-001

This rule needs the whole project and the parameter `ApprovedFeeds`. It reads `nuget.config` in the project folder and
reports each enabled feed whose address is not in your list. Without a list it reports nothing. A finding shows
the name of the feed and its host, never the full address, because some feeds put an access key into it.
NuGet replaces environment variables in an address, such as `%FEEDS%\team`. The rule does the same with the variables of
the computer that runs the analysis. If several feeds in the file have the same name, it checks the one that NuGet uses.

For a folder, list its full path, such as `C:\Packages\*`. A relative path starts at the project folder, in the file and in
your list. The rule resolves `..` before it compares, so `C:\Packages\..\Other` is not in `C:\Packages`.

The path of a web address is case-sensitive, because `/Team/` and `/team/` can be two feeds. The case of its host and of a
folder does not count. If an entry starts with a wildcard, write the host in lower case, as in `*.example.com/Team/*`.
A slash at the end of a path makes no difference, but one at the end of a query such as `?feed=team/` does.

The rule does not know the feed that a package came from. In `UiPath.Activities.Api` 24.10.1, the interface `IDependency`
gives a rule only the name and the assemblies of a dependency, not its version or feed. The rule also does not see the feeds that a user, a policy or Orchestrator adds to Studio. We found no
documentation that says whether Studio reads a `nuget.config` in the project folder. The UiPath CLI and NuGet use one that a pipeline
passes to them. To check the real feed of every package, use [`super deps audit`](dependency-audit.md#feeds).

## SUPER-SUP-002

This rule needs the whole project and the parameter `ProductionProjects`. It reads the direct dependencies in
`project.json` and reports a version with a prerelease label, such as `[1.2.0-beta.1]` or `1.0.0-*`. Studio does not
record whether a project is for production. List the names of the projects in the parameter, or enter `*` in a
policy that applies only to production teams. Without the parameter it reports nothing.

[`super deps audit`](dependency-audit.md) also covers the dependencies of dependencies.

The IDs from SUPER-SUP-003 to SUPER-SUP-009 belong to [`super deps agent-docs`](agent-docs.md#what-each-finding-means). They are no
Workflow Analyzer rules.

## Parameters

Set these in **Workflow Analyzer Settings** in Studio, in Automation Ops or in
[RuleConfig.json](RuleConfig.json). Enter text without quotes. A blank or invalid value uses the default.
So does a list without a usable name.

| Parameter | Rules (`SUPER-SEC-` unless shown) | Default | Value |
| --- | --- | --- | --- |
| `SensitiveNames` | 001, 002, 006, 007 | `password, passwd, pwd, passphrase, secret, token, apikey, accesskey, accountkey, privatekey, secretkey, subscriptionkey` | Endings of names, separated by commas. Your list replaces the default. Case, spaces and punctuation do not count, so `apikey` also matches **X-Api-Key**. A name needs three characters, or two in a script without capital letters such as Chinese. Shorter names are ignored. |
| `EntropyThreshold` | 001, 002 | `3.5` | Bits per character for a token or key without a known format, above 0 and up to 8. Hexadecimal text uses half a bit less. |
| `AllowedHosts` | 003 | blank | Hosts that may use `http://`, such as `intranet, *.corp.contoso.com`. |
| `ApprovedFeeds` | SUP-001 | blank | Addresses of feeds, such as `https://api.nuget.org/v3/index.json, https://packages.contoso.com/*`. |
| `ProductionProjects` | SUP-002 | blank | Names of projects, such as `Orders, Billing.*`. Use `*` for all. |
| `AllowedMcpServers` | AI-005 | blank | [Servers in JSON](#super-ai-005). An invalid value gives a finding and does not use the default. |
| `Suppressions` | all | blank | See below. |

### Suppress a finding

UiPath has no comment or attribute that silences a rule for one activity. Use **Suppressions** for that. Separate the entries
with commas or semicolons. `*` stands for any text and `?` for one character.

| Entry | Effect |
| --- | --- |
| `Tests/*` | No findings from workflows or files in this folder. |
| `Main.xaml\|Call test service` | No findings from the activities with this display name. |
| `Data/Config.xlsx\|Settings!B7` | No findings from this cell. A key or line works in the same way. |

Paths start at the project folder. If a display name contains a comma or semicolon, put `?` in its place. A variable belongs to the
activity that declares it, and a workflow argument belongs to the root activity. The analyzer does not
count or list what you suppress, so record the reason with the change. To turn a rule off, clear **Is enabled**.

## Limits

- We have [not verified these rules in Studio](robot-compatibility.md#security-rules-in-studio). The linked section
  also has the state of the check with the UiPath CLI.
- The package targets .NET 6. Windows - Legacy projects cannot load the rules.
- The analyzer model names a property by its label in Studio. The rules know the English labels.
  In another language, SUPER-SEC-003, 004, 005 and 007 can miss a finding, and the other rules may not
  follow a value through **Assign**.
- Labels and types were read from the metadata of these packages: WebAPI 1.21.1 to 2.6.0-preview, System 24.10.11 and 26.12.0,
  Database 1.10.2 and 3.1.0, Credentials 2.1.0 and 4.0.0, Python 1.10.0 and 3.1.0, FTP 2.4.0 and 4.1.0,
  UI Automation 24.10.20 and 26.10.11. Other versions can differ.
- The SUPER-AI rules read the lists of the package. They do not know the activities, connectors and hosts that a project adds in its
  [AI usage settings](ai-usage.md), and they do not count **Run Job**, which can start any process.
- SUPER-AI-003 and SUPER-AI-004 follow a value only from an earlier step to a later step of the same sequence, or from an activity to the steps inside it.
  They follow nothing between the steps of a flowchart or a state machine, because the model hides the conditions there. So they miss findings and
  a clean result is no proof.
- SUPER-AI-006 and the address of an AI request use the values that can still be in a variable at that step. A value does not count if a later
  step or another branch of **If**, **Else If** or **Switch** stores it, or if another step or both branches of an **If** always replace it before.
- SUPER-AI-003 and SUPER-AI-006 follow values in **Invoke Code** only in simple cases. They read the call that starts the program. They follow
  a variable only if it gets its value in its declaration and is used once. The program or the arguments of a `ProcessStartInfo` in a variable count
  only if the whole code sets them once and then starts the same variable in the same block, with `Process.Start(info)` or `process.Start()`.
  Before the start, the code must not copy the variable or pass it on. No `Else`, `Case`, `End If` or statement such as `Return` may stand between
  the value and the start, and no `Then` in front of the value on the same line. All other cases give no finding. The rules do not read
  `ArgumentList`, and SUPER-AI-006 does not read named arguments.
- The model does not show the conditions of flow decisions, switches and transitions.
- In our checks with the UiPath CLI the model did not show the condition of a loop, and for a cross-platform project on Linux it had
  no annotations. The rules read both from the saved workflow file, so save the workflow before you analyze it.
- UiPath does not document how the model shows the rows of **Multiple Assign**. The rules read them in our check with
  the UiPath CLI. If another version hides them, the rules treat no variable as constant, and they can miss a
  credential or a query in a row.
- The rules follow values within one workflow. They do not follow them through invoked workflows. Only SUPER-AI-003 follows a
  value into **Invoke Code** through its arguments.
- Coded workflows and coded test cases are not read. [`super scan`](scan.md) looks for secrets in `.cs` files.
- A rule reads the first 250,000 characters of a value. An unexpected error or a timeout becomes a finding
  that says the rule could not finish.
- Studio and the CLI store findings in the project and can add them to the published package. File names, keys
  and display names are part of a finding. The rules hide a name only if it looks like a credential itself.

## Recognized formats

The rules share [one list of formats](../src/Shared/Secrets/SecretFormats.cs) with [telemetry redaction](redaction-policy.md).
The rules also check length and boundaries, because a wrong finding costs time. Redaction matches more loosely, because a missed
value is worse there. "Observed" means that the provider does not publish that detail and that we took it
from real tools. Providers can change any of these.

| Credential | Recognized by | Source |
| --- | --- | --- |
| Anthropic | `sk-ant-` | [Prefix](https://platform.claude.com/docs/en/manage-claude/admin-api) documented for admin keys, observed for other keys |
| AWS access key ID | `AKIA`, `ASIA`, `ABIA` or `ACCA` and 16 characters | [Prefixes](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_identifiers.html) documented, length observed |
| AWS secret access key | `aws_secret_access_key=` and 40 characters | Observed. The key itself has no prefix. |
| Azure access key | `AccountKey=` or `SharedAccessKey=`, or a signature inside a newer key | [Connection string](https://learn.microsoft.com/en-us/azure/storage/common/storage-configure-connection-string) documented, signatures from [Microsoft's scanner](https://github.com/microsoft/security-utilities/blob/0a3df267d62030a6eb89acc913a9a0a4c8b709bc/GeneratedRegexPatterns/HighConfidenceSecurityModels.json) |
| Azure shared access signature | `sig=` in a query | [Documented](https://learn.microsoft.com/en-us/rest/api/storageservices/create-service-sas) |
| Connection string password | `Password=` or `Pwd=` with a server, user or database keyword | Common ADO.NET and ODBC keywords |
| GitHub | `ghp_`, `gho_`, `ghu_`, `ghs_`, `ghr_`, `github_pat_` | [Prefixes](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/about-authentication-to-github) documented, lengths observed |
| GitLab | `glpat-` and 14 other prefixes | [Documented](https://docs.gitlab.com/security/tokens/). A custom prefix is not recognized. |
| Google API key | `AIza` and 35 characters, or `AQ.` | [First form](https://cloud.google.com/docs/authentication/api-keys) documented, `AQ.` observed |
| JSON Web Token | Three Base64url parts, the first two starting with `eyJ` | [RFC 7515](https://www.rfc-editor.org/rfc/rfc7515) |
| Microsoft Entra client secret | `Q~` after four characters | Observed |
| npm | `npm_` and 36 characters | [Prefix](https://github.blog/changelog/2021-09-23-npm-has-a-new-access-token-format/) documented, length observed |
| OpenAI | `sk-proj-`, `sk-svcacct-`, `sk-admin-`, or `T3BlbkFJ` inside the key | Observed |
| Private key | A PEM header that ends in `PRIVATE KEY`, with key data | [RFC 7468](https://www.rfc-editor.org/rfc/rfc7468) and common variants |
| SendGrid | `SG.` and 66 characters | Observed |
| Slack | `xoxb-`, `xoxp-`, `xapp-`, `xwfp-` and similar, or a webhook address | [Tokens](https://docs.slack.dev/authentication/tokens/) and [webhooks](https://docs.slack.dev/messaging/sending-messages-using-incoming-webhooks/) documented |
| Stripe | `sk_` or `rk_` with `live`, `test` or `org` | [Documented](https://docs.stripe.com/keys). Publishable `pk_` keys are not secret. |
| UiPath personal access token | `rt_` and at least 32 hexadecimal characters | Observed in [UiPath's CLI](https://github.com/UiPath/uipathcli/blob/8600b9777ee37c172d3ad902e7cef9c81b4b4dc7/README.md). UiPath documents no format. |
| URL password | `://user:password@` | Common URL syntax |

UiPath documents no format for the secret of an external application. The rules find one by its name only.

## Results on public samples

On 2026-12-24 we ran the rules on ten public UiPath repositories with 120 projects and 781 different workflows.
They gave 265 findings. We reviewed the findings and **judged 8 of them false, or 3.0%**. SUPER-SEC-007 gave 211 of the findings.
Without it the share was 8 of 54, or 14.8%.

A finding counts as false if a reviewer would close it without a change: the value is a placeholder, or the process
makes it itself and nobody else can change it.

| Rule | Findings | Judged false | Reason |
| --- | ---: | ---: | --- |
| 001 | 14 | 2 | A dummy password for a demo site |
| 002 | 0 | 0 | |
| 003 | 9 | 0 | |
| 004 | 7 | 0 | |
| 005 | 20 | 6 | Opens a help page, a mail draft, an output folder or a test log |
| 006 | 4 | 0 | |
| 007 | 211 | 0 | Reviewed by activity type |
| 008 | 0 | 0 | |

| Repository at the tested commit | License | Projects | Workflows | 001 | 002 | 003 | 004 | 005 | 006 | 007 | 008 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [UiPath-Services/Attended_Framework](https://github.com/UiPath-Services/Attended_Framework/tree/80453de0ef09a494a69a9ccca05f5b596b179c27) | None stated | 1 | 14 | 0 | 0 | 0 | 0 | 3 | 0 | 0 | 0 |
| [UiPath-Services/OrchestratorManager](https://github.com/UiPath-Services/OrchestratorManager/tree/873b0ab5eaa031d3b11b7118fb830e8c5853cbc5) | Apache-2.0 | 1 | 222 | 0 | 0 | 2 | 0 | 0 | 0 | 38 | 0 |
| [UiPath-Services/Prebuilts_AddBookmarksToPdf](https://github.com/UiPath-Services/Prebuilts_AddBookmarksToPdf/tree/97bfa143df3468bc0eaca6aa87dc5601dfa328e7) | MIT | 1 | 19 | 0 | 0 | 0 | 0 | 2 | 0 | 5 | 0 |
| [UiPath-Services/ReusableComponents-Samples](https://github.com/UiPath-Services/ReusableComponents-Samples/tree/7463d07c32f53e188778cf8d2827f698b9cb2872) | None stated | 1 | 12 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| [UiPath-Services/StudioTemplates](https://github.com/UiPath-Services/StudioTemplates/tree/1fb525b50478a3bd08f409de3648fdb579249cb5) | Per folder, UiPath agreement | 19 | 281 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| [UiPath/Community.Activities](https://github.com/UiPath/Community.Activities/tree/7f32245800efbae4823c0125ad3133447b430fcc) | Per folder | 11 | 33 | 2 | 0 | 2 | 0 | 1 | 3 | 10 | 0 |
| [UiPath/IT-Automation-Workflow-Solutions](https://github.com/UiPath/IT-Automation-Workflow-Solutions/tree/e4c63081ab60978616e6fd17e3b10aa0bff4a111) | License.pdf | 66 | 114 | 10 | 0 | 5 | 7 | 13 | 1 | 149 | 0 |
| [UiPath/ReFrameWork](https://github.com/UiPath/ReFrameWork/tree/9778e76f06899eb9b5def1570fadd0fe6b8bddf2) | MIT | 1 | 13 | 0 | 0 | 0 | 0 | 1 | 0 | 4 | 0 |
| [UiPath/Workflow-Inspector](https://github.com/UiPath/Workflow-Inspector/tree/e73a500fd7696e0af60aff94a73af984a24c149e) | LICENSE.pdf | 1 | 51 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| [UiPath/codedautomations-samples](https://github.com/UiPath/codedautomations-samples/tree/de22fc4ecad1e3cd545237087dbebf76075b0252) | MIT | 18 | 22 | 0 | 0 | 0 | 0 | 0 | 0 | 5 | 0 |

[UiPath/skills](https://github.com/UiPath/skills/tree/8118575f3fa99c9c3a8159635244305733ad28c5) (Apache-2.0) is not in the totals, because its
workflows are test data with deliberate mistakes. It has 276 projects and 321 workflows. The rules gave 15 findings there: 3 for
001, 3 for 004, 2 for 006 and 7 for 007. We judged all of them correct.

An earlier version of the rules gave two more findings for SUPER-SEC-007. Both were false, because the workflow passes
`String.Empty` as the password. Our review by activity type had missed that, so it can have missed other cases.

Read these numbers with care.

- The run used a test model that reads XAML, not Studio or the CLI. Studio can show a property in another way.
- Most samples are Visual Basic and Windows - Legacy projects. Few use C#. Samples can be cleaner or worse than your processes.
- The findings were judged once, without a second review.
- The numbers say little about missed credentials. SUPER-SEC-002 and 008 had nothing to report, so only our own tests show that they work.

The SUPER-AI rules are newer than this run. Their share of false findings is not measured yet.

Repeat the measurement after you change a rule. The [script](../tools/rule-samples/measure.sh) downloads the listed commits as data and
runs nothing from them.

```bash
bash tools/rule-samples/measure.sh /tmp/rule-samples
```
