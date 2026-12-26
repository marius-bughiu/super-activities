## Placement

Run the activity on a Windows Robot. **Location** is the store of the machine or of the user who runs the job. **Store**
is its short name. Web servers usually use `My` and `WebHosting` of the machine.

## Read the result

**Certificates** has every certificate in the store with its dates and problems. Give it to
[Check Certificate Expiry](CheckCertificateExpiry.md) to find those that end soon.

`HasPrivateKey` tells whether the store has a private key for the certificate. The activity does not read the key and changes
nothing in the store.

`IsValid` compares the dates and the chain with the trust store of the machine. It does not check whether a certificate was
revoked, and it cannot check a server name.

The step fails when the store does not exist, and on every system other than Windows. The name of another computer, as in
`\\server\My`, is not accepted.

## Minimal XAML

```xml
<super:GetCertificatesFromStore
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities" />
```
