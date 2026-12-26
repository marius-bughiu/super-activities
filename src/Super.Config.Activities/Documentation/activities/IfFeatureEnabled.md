## Placement

Use it at any place in a workflow. It does not need **Super Initialize** or **Load Configuration**. If the workflow has them, put it
after them, because the rules of a flag can use their values.

Set **Key** to the name of a Boolean flag. Put the steps for a flag that is on into **Then** and the other steps into **Else**. Both
can be empty.

**Default value** decides if the flag or its source is missing or broken. It is false if you leave it blank, so **Else** runs. The
activity then logs a warning, and the job continues.

The other inputs and outputs are the same as in **Get Feature Flag**. To stop a running queue job with a flag, see the
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/feature-flags.md#stop-a-running-queue-job).

## Minimal XAML

This step chooses a branch, but both branches are empty. Add the steps in Studio.

```xml
<config:IfFeatureEnabled
    xmlns:config="clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities"
    Key="new-tax-check" />
```
