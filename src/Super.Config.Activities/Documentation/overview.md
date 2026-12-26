Use **Load Configuration** once at the start of a Windows or cross-platform
UiPath workflow. For projects enforcing SUPER-001, put **Super Initialize**
immediately after it in the same Sequence. Then use **Validate Configuration**
for additional checks and **Get Config Value** for each typed setting you need.

The activities share settings within the current workflow. The optional
**Configuration** handle identifies that live configuration and contains no
resolved values. It expires on unload. Automatic monitoring rebinds before
bookmark callbacks, so monitored workflows cannot load a replacement snapshot
after a reload. Pass typed non-secret values across the bookmark and use
job variables or a provider for fresh settings. A standalone workflow with
no monitoring binding can run the loader again and use its new handle.
Keep values out of logs. Use **Provenance** to diagnose which source supplied
each setting.

**Get Feature Flag** and **If Feature Enabled** work without a loaded configuration. They read
[feature flags](https://github.com/marius-bughiu/super-activities/blob/main/docs/feature-flags.md) from a file, an asset, a
variable or a project setting.

Check the designer and Robot permissions on the target versions before deployment.
The [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md)
covers source precedence, file limits and migration from REFramework.
