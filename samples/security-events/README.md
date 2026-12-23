# Check the security events of one job

[Main.xaml](Main.xaml) reads a test credential, calls a local web service,
starts a program that exits at once and sends a message to a local mail
server. The **Assign** in between is not a security event. Use the sample to
check the [Security Event Forwarder](../../docs/security-events.md) before you
enable it for real processes.

## What the repository tests

After the [Release build](../../CONTRIBUTING.md#build-and-test), run this from
the repository root.

```sh
dotnet test tests/Super.Siem.Activities.Tests -c Release -f net10.0 --no-build --filter FullyQualifiedName~SampleProcessTests
```

[SampleProcessTests](../../tests/Super.Siem.Activities.Tests/SampleProcessTests.cs)
runs this workflow with stand-ins for the four UiPath activities. They have the
same type names and do nothing. A Robot stand-in supplies the job. The test
expects one record for each of the four steps, checks the job, process and host,
and validates every line against the [schema](../../docs/telemetry/security/1.0.0.schema.json).

A [separate check](../../tools/siem/README.md) finds the type names in the real
packages without running them. This sample has not run on a licensed Robot.

## Run it on a test Robot

1. Create a Windows project in a test folder. Install `M.Super.Siem.Activities`
   and the packages below. Use **Main.xaml** as the entry point.
2. Create a **Credential** asset named `SuperSecurityTest` with a made-up user
   name and password.
3. On the Robot machine, start an HTTP server on port 8080 and an SMTP capture
   server on port 2525. The capture server must not forward mail. For other
   ports, change the two activities.
4. Set `SUPER_SIEM_ENABLED=true` and set `SUPER_SIEM_FILE_DIRECTORY` to an empty
   private folder in the environment of the test Robot. Restart the Robot.
5. Publish the process, run one job and open the newest `super-security-*.jsonl`
   file.

| Activity | Package and version | Expected event |
| --- | --- | --- |
| Get Credential | UiPath.System.Activities 24.10.11 or 26.12.0 | `credential.read` |
| HTTP Request | UiPath.WebAPI.Activities 2.5.3 | `http.request` |
| Start Process | UiPath.UIAutomation.Activities 24.10.20 or 26.10.11 | `process.start` |
| Send SMTP Email | UiPath.Mail.Activities 1.23.11 or 2.13.11 | `mail.send` |

Expect six lines. The first has the event `run.started`, the last has
`run.completed`, and each activity in the table has one line in between. Check these points:

- Every line has the same `job.key`, `service.name`, `service.version` and `host.name`.
  Compare them with the job in Orchestrator.
- There is no line for **Assign** or **Sequence**.
- No line contains the asset name, the user name, the password, the URL, the
  program or the mail text.

Then set `SUPER_SIEM_CAPTURE_INPUTS=true`, restart the Robot and run the job again.
Only the `credential.read` line should gain a field, the asset name.
Record the Robot build, the package versions and the result with the
[live checks](../../docs/robot-compatibility.md#verify-security-events-on-a-licensed-test-robot). Delete the test files afterwards.
