Use **Load Configuration** once at the start of a Windows or cross-platform
UiPath workflow. For projects enforcing SUPER-001, put **Super Initialize**
immediately after it in the same Sequence. Then use **Validate Configuration**
for additional checks and **Get Config Value** for each typed setting you need.

The activities share settings within the current workflow. The optional
**Configuration** handle identifies that live configuration and contains no
resolved values. Load again after a workflow reload and use the new handle.
Keep values out of logs. Use **Provenance** to diagnose which source supplied
each setting.

Check the designer and Robot permissions on the target versions before deployment.
The [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md)
covers source precedence, file limits and migration from REFramework.
