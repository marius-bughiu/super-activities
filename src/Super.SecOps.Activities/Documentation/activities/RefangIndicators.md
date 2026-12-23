## Placement

Use this activity when another tool needs a text with live values, such as the search field of a
security product. For single values, **Normalized** from [Extract IOCs](ExtractIocs.md) is enough.

The activity knows `hxxp`, `h**p`, `fxp`, `[.]`, `(.)`, `{.}`, `[dot]`, `(dot)`, `[@]`, `[at]`, `[:]` and
`[://]`, also with one space around the brackets. It changes them only inside an indicator. Brackets in
code or prose stay.

The result can contain live links to malware. Do not send it to people and do not open it in a browser.

## Minimal XAML

```xml
<super:RefangIndicators
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Text="hxxps://login[.]example/" />
```
