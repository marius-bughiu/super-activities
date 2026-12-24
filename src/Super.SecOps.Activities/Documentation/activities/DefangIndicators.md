## Placement

Place this activity before **Send Mail**, a chat message or a ticket that shows indicators. Bind the whole
message to **Text**.

| Before | After |
| --- | --- |
| `https://login.example.com/a.php` | `hxxps://login[.]example[.]com/a.php` |
| `https://example.com/?u=https://example.net/b.php` | `hxxps://example[.]com/?u=hxxps://example[.]net/b.php` |
| `ftp://example.com/x` | `ftp[:]//example[.]com/x` |
| `203.0.113.5` | `203[.]0[.]113[.]5` |
| `2001:db8::5` | `2001[:]db8[:][:]5` |
| `ops@example.com` | `ops[@]example[.]com` |

Hashes, CVE identifiers, techniques and everything else in the text stay as they are. So do parts that are
already defanged. [Refang Indicators](RefangIndicators.md) restores the text.

An address without a scheme inside the path of a URL stays live, for example `?user=ops@example.com`. So does
a percent-encoded URL such as `https%3A%2F%2Fexample.net`.

A file name such as `setup.zip` stays unchanged inside a sentence, because it is probably no domain.
Some mail programs still turn it into a link. Set **Include uncertain values** to defang it too.

## Minimal XAML

```xml
<super:DefangIndicators
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Text="Block https://login.example.com/ today" />
```
