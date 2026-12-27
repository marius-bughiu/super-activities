# Format Case Reference

Place this activity wherever a case number is available. It needs no initialization,
workflow scope, custom analyzer rule or project settings.

| Argument | Direction | Type | Use |
| --- | --- | --- | --- |
| Number | In | Int32 | Required. Enter a value from 1 through 999999. |
| Reference | Out | String | Bind to a string variable for the formatted result. |

A number outside this range raises `ArgumentOutOfRangeException`.

## Example

The number `42` produces `CASE-000042`.

```xml
<local:FormatCaseReference
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:local="clr-namespace:SampleCompany.Activities;assembly=SampleCompany.Activities"
    Number="42" />
```
