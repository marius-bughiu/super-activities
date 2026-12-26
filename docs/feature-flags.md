# Feature flags and kill switches

A feature flag turns a part of a process on or off without a new version of the process. Use it to release a change to a few
Robots first, or to switch off a step that fails. `M.Super.Config.Activities` has two activities for this.

- **Get Feature Flag** reads a Boolean value, text, a number or JSON.
- **If Feature Enabled** runs the steps in **Then** or in **Else**, depending on a Boolean flag.

Both work with and without Super Initialize. They decide inside the job. Nothing is sent to a flag service.

## Start with a file

1. Add `flags.json` to the project.

```json
{
  "flags": {
    "new-tax-check": {
      "state": "ENABLED",
      "variants": { "on": true, "off": false },
      "defaultVariant": "off",
      "targeting": {
        "if": [{ "in": [{ "var": "environment" }, ["Dev", "Test"]] }, "on"]
      }
    },
    "batch-size": {
      "state": "ENABLED",
      "variants": { "small": 10, "large": 100 },
      "defaultVariant": "small"
    }
  }
}
```

2. Set **Project Settings > Super Feature Flags > Feature flags** to `flags.json`.
3. Add **If Feature Enabled**, set **Key** to `new-tax-check` and put the new steps into **Then**.
4. Leave **Default value** at false, so that the old steps in **Else** run if the flags cannot be read.

`environment` is the **Environment name** of [Load Configuration](configuration-activities.md). Without that activity it has no value,
and this flag stays off.

## Where the flags come from

The setting `Super.Config.FeatureFlags` holds one of these values.

| Value | Meaning |
| --- | --- |
| Text that starts with `{` | The flag definitions themselves |
| `asset:Name` | An asset with the definitions or with the path of a file |
| Any other text | The path of a JSON file. A relative path starts in the project directory. |

It follows the [same order of sources](configuration.md#choose-a-source) as all other settings of Super. For example, the variable
`SUPER_CONFIG_FEATURE_FLAGS` on a job or Robot replaces the project setting. Web addresses are not supported.

An `asset:Name` reference needs something that can read the asset. Use **Load Configuration** with **Folder ID**, **Robot ID** and
**Scope**, and declare the setting in its [Rules](configuration-activities.md#load-before-work-starts), for example with
`{"Super.Config.FeatureFlags": {"type": "String"}}`. The value `asset:Name` can come from any source, for example from the
project setting. **Load Configuration** fails if the asset is missing. If the job must continue in that case, read the asset with
**Get Asset** in a Try Catch and pass the text to **Flags**.

The input **Flags** of both activities takes the definitions or a path directly and stands above the setting. A blank input uses the
setting.

## Change a flag

A workflow reads its file or setting once, so all steps see the same flags. The next job reads it again. A changed file, asset or
variable therefore needs no new version of the process. A separate workflow, such as an isolated Invoke Workflow File, and a
workflow that was suspended and loaded again read it again too.

Set **Refresh** to read a file again in a running workflow. The later steps then see the new flags too. It does not read an asset
again.

A step can write the path of a file in different ways. `flags.json`, `./flags.json` and the full path share one version, and so does
the same file in the setting. Upper and lower case matter only on Linux. A link to a file counts as another file. A workflow can use
up to 16 different files. One more counts as a broken source.

**Load Configuration** and **Super Initialize** can bring new settings into the workflow. The flags are then read again.

## Stop a running queue job

Check the flag before each transaction. This stops a job after the current item.

1. At the start of each transaction, read a text asset with **Get Asset**, for example into `flagText`.
2. Add **If Feature Enabled** with **Key** `process-invoices` and **Flags** `flagText`.
3. Get the next item in **Then**. In **Else**, end the process.

```json
{
  "flags": {
    "process-invoices": {
      "state": "ENABLED",
      "variants": { "run": true, "stop": false },
      "defaultVariant": "run"
    }
  }
}
```

To stop the jobs, change `defaultVariant` to `stop`. Do not set `state` to `DISABLED` for this. A disabled flag returns the
**Default value** of the activity.

Choose **Default value** with care. With false, a broken asset stops the process. With true, it keeps running.

## Release to a part of the Robots

`fractional` divides a text into shares. This example turns the flag on for a quarter of the Robots.

```json
{
  "flags": {
    "new-parser": {
      "state": "ENABLED",
      "variants": { "on": true, "off": false },
      "defaultVariant": "off",
      "targeting": {
        "fractional": [
          { "cat": [{ "var": "$flagd.flagKey" }, { "var": "robotName" }] },
          ["on", 25],
          ["off", 75]
        ]
      }
    }
  }
}
```

The same Robot always gets the same variant. If you raise the share of `on` later, the Robots that have it keep it. With few Robots
the real share can be far from 25 %. The flag key in `cat` gives each flag its own selection. Without it, the same Robots would
get every new feature first.

`robotName` comes from **Super Initialize**. If it has no value, all Robots count as the same one.

Without the first line of `fractional`, it divides the flag key and the **Targeting key** of the activity. Use this for customers or
items. The default is the ID of the job, so about a quarter of the jobs get the variant.

The shares are whole numbers and do not need a sum of 100. The variants are the same as those of
[flagd](https://flagd.dev/reference/custom-operations/fractional-operation/) 0.18 and later. Earlier versions of flagd divide differently.
flagd up to 0.20 also removes spaces at both ends of the text from `cat` and never writes a number with an exponent, such as `1e-7`.
Such a text can get another variant there.

## Attributes for the rules

| Name | Value | Known |
| --- | --- | --- |
| `processName`, `processVersion`, `jobId`, `projectId` | The job, as the Robot reports it | If the Robot reports it |
| `machineName` | Name of the computer | Always |
| `environment` | **Environment name** of Load Configuration | After Load Configuration |
| `robotName`, `folderName`, `tenantName`, `organizationId` | The labels of Super Initialize, after [redaction](redaction-policy.md) | After Super Initialize |
| `targetingKey` | **Targeting key**, or the ID of the job. Without a job, the ID of the workflow. | Always |
| `$flagd.flagKey` | Key of the flag | Always |

Add more with **Attributes**, for example `{"amount", 1200}`. Text, numbers, Boolean values, GUIDs and enumeration values are allowed. They
replace an attribute with the same name. Super never adds the user name. All attributes stay in the job, and Super does not log them.

## Format of the definitions

The format is the JSON format of [flagd](https://flagd.dev/reference/flag-definitions/), the flag service of the OpenFeature project.

| Part | Supported |
| --- | --- |
| Flag | `state`, `variants`, `defaultVariant`, `targeting` |
| Shared rules | `$evaluators` and `$ref` |
| Logic | `if`, `and`, `or`, `!`, `!!` |
| Comparison | `==`, `===`, `!=`, `!==`, `<`, `<=`, `>`, `>=` |
| Text and lists | `in`, `cat`, `starts_with`, `ends_with` |
| Versions | `sem_ver` with `=`, `!=`, `<`, `<=`, `>`, `>=`, `^` and `~` |
| Rollout | `fractional` |

Calculations, `substr`, the list operators such as `map`, `resolve` and `$flagd.timestamp` are not supported. A flag that uses one of
them is refused as a whole, also if the rule would not reach it. Other parts, such as `metadata`, are ignored.

flagd counts a missing attribute and an empty text as zero. Super does not, so a comparison of their size with a number is always
false. In `cat` a missing attribute is an empty text.

The limits are 256 KiB for the definitions, 1,024 flags, 256 variants per flag and 32 levels. All values of a flag have the same type.
Do not put secrets into the definitions.

## Read the result

A broken source or flag never stops the job. **Reason** and **Source** say where the value came from.

| Reason | Meaning | Value |
| --- | --- | --- |
| `STATIC` | The flag has no rules | `defaultVariant` |
| `TARGETING_MATCH` | A rule chose the variant | The variant |
| `DEFAULT` | No rule matched | `defaultVariant`, or the default value of the activity if the flag has none |
| `DISABLED` | The `state` of the flag is `DISABLED` | Default value of the activity |
| `ERROR` | The source or the flag cannot be used | Default value of the activity |

**Source** is `Input` for the input **Flags**, the [kind of source](configuration-activities.md#identify-the-winning-source) of the
setting, such as `Environment`, or `Default` for the default value of the activity. **Variant** is empty in that last case.

The Robot log gets these records. A workflow writes each different result once and stops after 200 of them.

| Code | Level | Meaning |
| --- | --- | --- |
| `SUPER-D060` | Warning | The source is missing or broken |
| `SUPER-D061` | Warning | One flag is missing or cannot be used |
| `SUPER-D062` | Information | Key, variant, reason and source of a result |

Only a wrong input of the activity itself fails the step. This is a blank **Key** or a **Default value** that does not fit
**Value type**.

`SUPER_DISABLED=true` turns off the setting, so the activities return their default values. The input **Flags** still works.

Super does not capture the inputs of both activities. The steps in **Then** and **Else** follow the
[capture rules](telemetry-capture.md) of the project, as if there were no flag. Start the display name of **If Feature Enabled**
with `Private:` to hide the values and messages of both groups.

## What is not included

- A connection to flagd, LaunchDarkly or another flag service.
- Flag results in traces.
- The OpenFeature .NET SDK. It contains no rules of its own. For the .NET version of UiPath projects it depends on seven
  other libraries, and a Robot can have loaded other versions of them.
