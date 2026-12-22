This development build contains no public activities or project settings. The
standalone package works independently of Super Initialize and the telemetry packages.

## Migrating from 1.0.1

The **Write Message** sample was removed. Workflows that still use it cannot load
with this build. While 1.0.1 is installed, check each entry point and invoked
workflow for `WriteMessage`. Move the message expression to UiPath's **Write Line**
for text output or **Log Message** for Robot logs. Review the log level and keep
sensitive data out of messages. Validate and test the workflows before removing
the dependency.
