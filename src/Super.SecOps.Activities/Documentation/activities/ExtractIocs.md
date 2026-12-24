## Placement

Read a file, mail or web page as text first and bind it to **Text**. For a PDF use **Read PDF Text**.
The activity finds IPv4 and IPv6 addresses and ranges, domains, URLs, email addresses, MD5, SHA-1 and
SHA-256 hashes, CVE identifiers and MITRE ATT&CK techniques, live or defanged.

## Read the result

**Indicators** is an array for **For Each**. **Table** has the same rows for **Write Range** or
**Filter Data Table**. Both follow the order of the text. A URL counts as one indicator. Its host
and an address inside its path or query are not listed again.

Values that look like a file, a version, code or prose are left out, for example `setup.zip`,
`version 10.0.1.1` and `System.IO`. Set **Include uncertain values** to get them with a reason in
**Hints**. With brackets, as in `setup[.]zip`, they always count.

Some mistakes remain. A version without a word such as `version` in front looks like an address, and
`build.rs` is a valid Serbian domain. Let a person check the list before it blocks anything.

## Limits

A text can have up to 4,000,000 characters, and `[.]` counts as one. A longer one fails before the search.
**Public Suffix List file** replaces the list of domain endings in the package. A missing or incomplete
file is an error.

## Minimal XAML

```xml
<super:ExtractIocs
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Text="Mail from hxxps://login[.]example and 203[.]0[.]113[.]5" />
```
