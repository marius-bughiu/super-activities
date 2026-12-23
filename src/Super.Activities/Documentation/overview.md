Use Retry With Backoff to repeat a safe step with a bounded wait between
attempts. Use Poll Until to wait for a file, a remote job or another value to
reach the state you need within a time limit. Use Validate Arguments and Validate
Data Table to find every problem in the input of a workflow and to report them in
one business exception or a list. The package works independently of Super
Initialize and the telemetry packages. It targets Windows and cross-platform
projects. Live Robot and Studio designer verification is pending.

## Migrating from 1.0.1

The **Write Message** sample was removed. Workflows that still use it cannot load
with this build. While 1.0.1 is installed, check each entry point and invoked
workflow for `WriteMessage`. Move the message expression to UiPath's **Write Line**
for text output or **Log Message** for Robot logs. Review the log level and keep
sensitive data out of messages. Validate and test the workflows before removing
the dependency.
