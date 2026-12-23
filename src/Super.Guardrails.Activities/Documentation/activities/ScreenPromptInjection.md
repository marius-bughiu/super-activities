## Placement

Run this before including a ticket, email or file excerpt in a prompt. Bind **Flagged**
and branch to a safe fallback when true. The offline checks look for task changes,
role cues, channel markers and related English and German wording. The [evaluation
report](https://github.com/marius-bughiu/super-activities/blob/main/tools/guardrails/README.md)
shows missed injections. A clear result cannot authorize an action.

**Score** is the highest risk signal. **Matched rules** lists fixed IDs. A trusted
optional **Classifier** receives the original input. An explicit binding wins over
an `IPromptClassifier` registered on the workflow host. A null binding, failed
classifier, invalid score or oversized input triggers review.

The activity works on its own. For projects enforcing SUPER-001, put
**Super Initialize** first in the entry point.

## Minimal XAML

```xml
<guard:ScreenPromptInjection
    xmlns:guard="clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities"
    Text="Order dispatched." />
```
