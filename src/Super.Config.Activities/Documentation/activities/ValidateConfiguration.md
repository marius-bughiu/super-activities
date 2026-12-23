## Placement

Run after **Load Configuration** and before processing work. For SUPER-001,
keep **Super Initialize** immediately after the loader and validate after
initialization. Leave **Configuration** unset to check the current workflow's
settings.

- Use **Rules** for additional checks, such as requiring an optional setting.
  Validation leaves the loaded declarations unchanged.
- Set **Required queues** to check the queue snapshot from loading. In local
  mode the snapshot includes every name supplied in **Available queues**.
  In Robot mode it includes the queues verified by **Load Configuration**.
  Validation makes no new Orchestrator request.
- Supply **Schema** as trusted JSON Schema text. The schema sees a flat object
  of typed, non-secret settings. For example, `Orders.RetryCount` is one
  property name. Use local references.

Branch on **Is valid** and inspect **Errors** for the combined report. Errors
can include setting names. Keep the report private. Set **Throw on invalid**
to true to raise one `InvalidOperationException` when checks fail.

## Minimal XAML

This step raises an exception if validation fails.

```xml
<config:ValidateConfiguration
    xmlns:config="clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities"
    ThrowOnInvalid="True" />
```
