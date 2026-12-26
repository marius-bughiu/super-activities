## Placement

Use it at any place in a workflow. It does not need **Super Initialize** or **Load Configuration**. If the workflow has them, put it
after them, because the rules of a flag can use their values.

Set **Key** to the name of the flag and **Value type** to the type of its value. Bind the output for this type. Set **Default value**
as text, for example `true` or `1.5`. Only a Boolean flag can leave it blank, which means false.

**Flags** takes JSON text or the path of a JSON file. If it is blank, the setting **Project Settings > Super Feature Flags > Feature
flags** counts. The variable `SUPER_CONFIG_FEATURE_FLAGS` replaces that setting.

A workflow keeps the flags of its first read. Set **Refresh** to read a file again.

**Targeting key** is the text that a rollout divides, for example a customer number. **Attributes** adds values for the rules.

If the flag or its source is missing or broken, the activity returns **Default value** and logs a warning. **Reason** is then
`ERROR` and **Source** is `Default`. A blank **Key** and a default value of the wrong type fail the activity.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/feature-flags.md) for the format of the flags.

## Minimal XAML

This step returns 10 if the flag cannot be read. Bind **Number value** in Studio to use the result.

```xml
<config:GetFeatureFlag
    xmlns:config="clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities"
    Key="batch-size" ValueType="Number" DefaultValue="10" />
```
