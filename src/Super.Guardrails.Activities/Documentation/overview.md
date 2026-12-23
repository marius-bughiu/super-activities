Use **Screen Prompt Injection** and **Wrap Untrusted Text** before a model call.
Run **Check Output Policy** on the response and **Sanitize Markup** for previews.
All four activities work locally in Windows and cross-platform workflows.
They require no model or network service by default. Check the designer and
settings on the target Studio and Robot versions before deployment.

With **Super Initialize**, enabled record sinks can receive decisions. Otherwise
a host tracking participant can receive custom workflow records. The package
omits raw text from its records, but hashes and lengths can still identify data.
Keep prompts and replies out of other logs. See the [guardrails guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md)
for how to combine these checks with other controls.
