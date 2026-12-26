## Placement

Bind **Certificates** to the result of [Get Certificates From Store](GetCertificatesFromStore.md), to one result of
[Get Server Certificate](GetServerCertificate.md) or to a list of them. The activity makes no connection.

## Read the result

- **Expiring** has the certificates that have ended or end within **Warning days**. The earliest is first.
- **Table** has all certificates, also with the earliest first. `DaysLeft` counts full days. It is 0 on the last day and
  negative after the end. `IsExpiring` is true for the certificates in **Expiring**. Dates are in UTC.

Other columns are `Source`, `Subject`, `Names`, `Issuer`, `NotBefore`, `NotAfter`, `IsValid`, `Problems`, `ChainStatus`,
`KeyAlgorithm`, `KeySize`, `SignatureAlgorithm`, `SerialNumber`, `Sha1Thumbprint` and `Sha256Thumbprint`.

A certificate can have many days left and still be invalid. Look at `Problems` too.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Sequence.Variables>
    <Variable x:TypeArguments="x:Object" Name="certificates" />
  </Sequence.Variables>
  <super:CheckCertificateExpiry Certificates="[certificates]" />
</Sequence>
```
