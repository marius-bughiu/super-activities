## Placement

Place this activity after [Extract IOCs](ExtractIocs.md). Bind **List** to a block list or allow list. It can
be a list of texts, an array of indicators or a DataTable from **Read CSV**. **Column** selects the column of a
DataTable.

| Entry in the list | Covers |
| --- | --- |
| `203.0.113.0/24` | Every address and smaller range inside, and URLs with such an address |
| `example.com` | This name, and URLs and email addresses with this host |
| `*.example.com` | Every name below `example.com`, but not `example.com` itself |
| `https://example.com/a` | This URL after normalization |
| `example.com:8443` | The URL `http://example.com:8443/` only. Use `example.com` to cover every port. |
| A hash, CVE or technique | The same value in upper or lower case |

The values to look up can have a port, as in `203.0.113.5:4444`. Their host is compared.
Entries can be defanged. With **Include subdomains**, `example.com` also covers the names below it.

**Matches** has the most specific entry for each indicator and its position in the list.
**Unrecognized** has texts from both inputs that are no indicators, such as `203.0.113.0/240`. Check it, because
a typing error in a block list otherwise stays unnoticed.

## Minimal XAML

```xml
<super:MatchIndicators
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Indicators="[New String() {&quot;203.0.113.5&quot;}]" List="[New String() {&quot;203.0.113.0/24&quot;}]" />
```
