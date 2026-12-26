![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Activities

**Retry With Backoff** repeats a safe workflow step with a fixed, doubling or
randomized wait. **Poll Until** checks a file, a remote job or another value until it
reaches the state you need or a time limit ends the wait. **Validate Arguments** and
**Validate Data Table** find every problem in the input before the work starts. All of
them work independently of Super Initialize and the telemetry packages. They are new in
the 2.0 development line.

**Render Template** and **Render Template File** build an email, a ticket or another text from
a template and the data of the workflow. **Validate Template** finds mistakes in a template.

## Retry a file read

1. In a Windows or cross-platform project, add **Retry With Backoff** and place a
   file read in **Body**. Keep the read's own **Continue on error** off.
2. Set **Retry on** to `System.IO.IOException`, **Maximum attempts** to 4
   and **Deadline** to 30 seconds. The default exponential waits are 1, 2 and
   4 seconds. The deadline also counts time spent reading the file.
3. Use **Condition** for an optional Boolean check after the read and **Before
   retry** for cleanup. Catch the final failure with Try Catch. Keep **Last
   exception** private as it can contain file paths and data.

Avoid repeating operations that could duplicate a payment or message. For HTTP calls
use [HTTP Request's retry policy](https://docs.uipath.com/activities/other/latest/developer/http-request).
In the Main of an Orchestration Process, wrap this activity in **No Persist Scope**.
Read the [activity guide](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/RetryWithBackoff.md)
for filters, business exceptions, cooperative cancellation and diagnostics.

## Wait for a value

1. Add **Poll Until** and set its type argument to the type you want to check, such as
   `String` for a status. In **Body**, read the current state into a variable. Give the
   HTTP or file activity its own timeout, because a running check is never stopped.
2. Set **Value** to that variable and **Condition** to a test such as
   `status = "Successful"`. Set **Timeout** to the longest time the workflow may wait.
3. In **Not ready on**, list the errors that mean the next check should still run. Every
   other error ends the scope.
4. Catch `System.TimeoutException`, or turn **Throw on timeout** off and check
   **Timed out**. The error names the attempts and the type of the last value. The value
   itself is in **Result**.

Try the samples that [wait for a file](https://github.com/marius-bughiu/super-activities/tree/main/samples/poll-file)
and [wait for an API job](https://github.com/marius-bughiu/super-activities/tree/main/samples/poll-api-job).
In the Main of an Orchestration Process, wrap this activity in **No Persist Scope** too.
Read the [activity guide](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/PollUntil.md)
for the time limit, sensitive values, cancellation and diagnostics.

## Validate arguments and tables

1. Add **Validate Arguments** before the first step that changes something. In **Rules**,
   enter the name of an argument or variable and its rules, such as `in_Amount` with
   `required; number 0.01..1000` or `in_Iban` with `required; iban`. Other rules check
   whole numbers, dates, Booleans, lengths, email addresses, Luhn check digits and regular
   expressions.
2. For a table from Excel, CSV or a database, add **Validate Data Table** and list the
   expected columns the same way. It also reports missing and extra columns and repeated
   values. **Valid rows** and **Error rows** together contain every row once and in order.
   The error rows name their problems.
3. Catch `UiPath.Core.BusinessRuleException`, which lists the first 50 problems, or turn
   **Throw on invalid** off and check **Is valid**. **Errors** has all problems in both
   cases. REFramework does not repeat a transaction after this exception. A project
   without `UiPath.System.Activities` gets `Super.Activities.DataValidationException`
   instead.

Messages leave out the rejected values, because logs and queue items keep them. Rules use
a decimal point and ISO dates. Set **Culture** if the values themselves follow a local
format. The [REFramework sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/reframework-validation)
shows both activities. Read the guides for [arguments and rules](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/ValidateArguments.md)
and [tables](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/ValidateDataTable.md).

To check the content of a queue item, use a [JSON schema for the queue](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
or **Validate JSON Schema** from `M.Super.Json.Activities`.

## Build text and HTML from a template

1. Add **Render Template** and set **Template** to a text such as
   `Dear {{Customer}}`. A name in double braces is replaced by its value.
2. Set **Data** to a dictionary, a JSON object, a data row or a data table. `{{#each Orders}}`
   repeats a part for each row and `{{#if Late}}` shows a part only sometimes.
   `{{Amount:N2}}` writes a number or date in a .NET format.
3. For a longer template, save a file in the project and use **Render Template File**. It can
   include other files of the project.

Values are encoded for HTML unless you write three braces or turn **Encode HTML** off. A name that is
not in the data raises an error with its line and column. The result does not depend on the
regional settings of the Robot. A template reads only data and never the properties or methods of other objects.
The [HTML report](https://github.com/marius-bughiu/super-activities/tree/main/samples/html-report)
writes a table from a data table. The [activity guide](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/RenderTemplate.md)
lists all tags and limits.

## Migrating from 1.0.1

The **Write Message** sample and its designer moved to the repository's test fixtures.
Workflows that still reference the sample cannot load it from 2.0.0.

1. Keep 1.0.1 installed while you find each **Write Message** in the project, including
   invoked workflows. Search XAML for `WriteMessage` if needed.
2. Move the message expression to UiPath's **Write Line** for text output or
   [Log Message](https://docs.uipath.com/activities/other/latest/workflow/log-message)
   for Robot logs. Review the log level and avoid logging sensitive data.
3. Save, validate and test every entry point. Remove the dependency if the sample was
   your only reason to install this package.

## Package reference

Open `content/docs/overview.md` in the package for its version of the migration
guide and links to the activity reference. Studio versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Activities/overview.md`. See the
[package compatibility checks](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
for the distinction between CLI packaging and live Robot testing.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Activities.dll` against the release workflow and commit.
