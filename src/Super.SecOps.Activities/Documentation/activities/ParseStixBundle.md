## Placement

Read a file with **Read Text File** or a TAXII 2.1 server with **HTTP Request**, and bind the text to **Bundle**.
STIX 1.x uses XML and is not supported.

## Read the result

- **Indicators** has the distinct values for [Match Indicators](MatchIndicators.md). They come from observables,
  from patterns with one comparison, and from vulnerabilities and techniques. Each value has the type that the
  bundle declares. A value is left out when all its indicators in the bundle are revoked or benign.
- When the text has several versions of one object, only the one with the latest `modified` counts for all
  outputs. A TAXII server can return all versions.
- **Patterns** has every indicator object with its pattern, validity, confidence and label. It includes revoked and
  expired ones. Check **ValidUntil** and **IsRevoked** before you use a pattern. Complex patterns are not evaluated.
- **TLP label** is the strictest label in the bundle, including labels for single properties (granular markings).
  Follow it when you share the result. A marking counts as no label when it is not a TLP object of OASIS and the
  bundle does not define it with a TLP 2.0 label. None therefore does not mean that you can publish the content.
- **Skipped IDs** names the objects that no output shows, such as reports and malware.

Text that is no STIX bundle is an error, and so is the error message of a TAXII server. The message does not quote it. The limit is 50,000,000 characters.
The activity opens no link and checks no signature. Read bundles only from sources that you trust.

## Minimal XAML

```xml
<super:ParseStixBundle
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Bundle='{}{"type":"bundle","id":"bundle--5d0b1f0e-3c61-4d0c-8a51-2c8a5a7a9a10"}' />
```
