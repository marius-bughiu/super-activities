# A signed policy for production robots

[policy.json](policy.json) is a small example for the [policy guide](../../docs/signed-policy.md). It

- lets no job record more than spans, so argument values stay on the Robot,
- keeps exception messages out of Application Insights and OpenTelemetry,
- treats `CustomerNumber` as a sensitive name,
- requires the [Security Event Forwarder](../../docs/security-events.md) and keeps its files for 90 days,
- ends on the last day of 2027.

Before you sign it, change `id`, `version` and `notAfter`. Then see what it does to the settings of one of your projects:

```sh
super policy test policy.json settings.json
```

The forwarder still needs its package in each project and a folder on each Robot. Without them a job reports a
[gap](../../docs/signed-policy.md#gaps).

A project with [broken settings](../../docs/signed-policy.md#a-run-that-cannot-attach) runs without Super and reports only that. To fail
such a job, add `"Super.Extensions.FailJobOnAttachFailure": true`, or use the `Closed` fail mode on the Robots.
