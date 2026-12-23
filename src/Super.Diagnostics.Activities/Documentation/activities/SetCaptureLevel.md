## Placement

Start each XAML entry point and test case with **Super Initialize** to satisfy
**SUPER-001**. Put **Set Capture Level** around the steps that need more or less
detail than the rest of the workflow. Use one scope inside each branch of a
Parallel when the branches need different levels.

The scope changes what Super records for its body. The steps run as they
would without it. The robot's own log level and its log entries stay the same.

## Choose a level

- **Inherit** keeps the level around the scope. This is the default.
- **Off** and **Summary** record no individual activities.
- **Errors** records an activity only when it fails.
- **Span** records each activity without argument values.
- **Span+Arguments** also permits filtered argument values. Argument capture
  must be on, and activity rules still decide which arguments are eligible.
  In XAML, write `SpanWithArguments` for this level.

A nested scope replaces the level for its own body. The capture level override
of the process replaces every scope. A limit in the machine configuration caps
the result. The redaction policy always applies.

The level belongs to the activities inside the body. Steps after the scope and
steps in other branches keep their level, also when the body fails or is
canceled and after a suspended workflow resumes.

## What the scope does not cover

Explicit events such as **Track Event** and **Send Security Event** ignore the
level. The volume policy still selects which recorded activities reach a sink.
A separate job, or a workflow file that runs in its own workflow instance,
starts without the scope. Set the override of the process for those cases. Do
not rely on a level to protect sensitive values. Mark the activity as
**Private** or use a redaction policy.

## Minimal XAML

This records the steps in the Sequence only when they fail.

```xml
<diag:SetCaptureLevel Level="Errors"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:diag="clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities">
  <diag:SetCaptureLevel.Body>
    <ActivityAction>
      <Sequence DisplayName="Read all rows" />
    </ActivityAction>
  </diag:SetCaptureLevel.Body>
</diag:SetCaptureLevel>
```
