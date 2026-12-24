## Placement

Use this activity for one value, such as a cell in **For Each Row** or a form field. It reads the whole
text. `see example.com` is therefore unknown. Use [Extract IOCs](ExtractIocs.md) for sentences.

An address or name with a port, such as `203.0.113.5:4444`, is a URL with the hint `AssumedScheme`.

**Is indicator** is False and **Indicator** is Nothing for unknown text. The activity does not fail.

A single value has no sentence around it, so the activity is less strict than Extract IOCs. `setup.zip`
and `server.corp` are domains here. **Hints** says `LikelyFileName` or `UnlistedSuffix`.

## Minimal XAML

```xml
<super:ClassifyIndicator
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Value="CVE-2026-31337" />
```
