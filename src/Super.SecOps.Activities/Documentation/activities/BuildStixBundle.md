## Placement

Place this activity after a person or a rule has confirmed the indicators. Everything in the bundle becomes a
detection pattern. The activity writes text and sends nothing.

For each address, domain, URL, email address and hash the bundle has the observable, an indicator with a
pattern and a relationship between both. A CVE becomes a vulnerability and a technique an attack pattern.
STIX does not allow some real names in an observable, such as `foo_bar.example.com`. They get only the
indicator with its pattern.

## Set the details

- **TLP label** says who may see the bundle. Ask the source of the data if you are not sure.
- **Created by** is the STIX identifier of your organization. Use the same one in every bundle.
- **Valid until** limits the patterns. Addresses change their owner often, so set it for them.

An observable has the same identifier in every bundle and in other tools. The other objects get a new one in
each run, so a platform sees a second bundle as new indicators.

A text that is no indicator is an error, and so is an `Indicator` with an invalid value. The message has its
position and not the text.

## Minimal XAML

```xml
<super:BuildStixBundle
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Indicators="[New String() {&quot;203.0.113.5&quot;}]" Tlp="Amber" />
```
