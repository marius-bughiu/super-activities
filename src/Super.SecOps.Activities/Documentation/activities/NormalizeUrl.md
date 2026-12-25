## Placement

Use this activity before you compare, count or look up URLs. It never opens the URL and follows no redirect.

The scheme and host become lower case. Names with other letters become Punycode, so a look-alike such as
a Cyrillic `а` is visible as `xn--`. Numbers such as `0xCB007105` become `203.0.113.5`. Default ports,
`.` and `..` disappear. The query keeps its order. Other letters in the path and query are percent-encoded.

Without a scheme, `http` is assumed. `example.com`, `example.com/`, `example.com:8080` and `203.0.113.5:4444` are
valid. A single word needs a scheme, except for `localhost`.

**Is valid** is False for text that is no URL, and the other outputs are then empty. The activity does not
fail in this case.

**Registrable domain** is `example.co.uk` for `shop.example.co.uk`. For `shop.github.io` it is the full name,
because the Public Suffix List treats every customer of such a provider as a separate owner. It is empty for
IP addresses and local names.

## Minimal XAML

```xml
<super:NormalizeUrl
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Url="hxxps://WWW[.]Example[.]com:443/a/../b" />
```
