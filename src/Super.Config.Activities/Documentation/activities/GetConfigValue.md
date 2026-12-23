## Placement

Run after **Load Configuration**. For SUPER-001, keep **Super Initialize**
immediately after the loader and read settings after initialization. Leave
**Configuration** unset to use the current workflow's settings.

Set **Key** to the exact name, including any section prefix and capitalization.
Leave **Value type** unset to use the declared type. Bind the matching output
for String, Integer, Decimal, Boolean or Secret. Use **Secret value** only
with a protected `SecureString` variable. A read cannot change a setting's
secret status.

If the key is missing, **Found** is false even when **Default value** supplies
a result. Set **Required** to true to fail on a missing key regardless of the
default. Use invariant text for numeric defaults, such as `1.5` for a decimal.
Secret settings reject literal defaults.

## Minimal XAML

Bind **Integer value** in Studio to use the retry count. This example returns
three when the setting is absent.

```xml
<config:GetConfigValue
    xmlns:config="clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities"
    Key="RetryCount" ValueType="Integer" DefaultValue="3" />
```
