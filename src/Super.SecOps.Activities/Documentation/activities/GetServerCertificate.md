## Placement

Set **Host** to the name or IP address of a server that starts with TLS on **Port**. Place the activity in a
**Try Catch** when you check a list, so that one server without an answer does not stop the others.

**Host** and **Server name** have no port, so use **Port**. Write an IPv4 address with four decimal numbers and without
leading zeros. The step rejects every other name whose last part is a number, because the system can read such a name as
another address. It would read `192.168.001.010` as `192.168.1.8`.

## Read the result

- **Is valid** is false when **Problems** has any value. An invalid certificate does not fail the step, so check it.
- **Problems** has every problem that was found, such as `Expired, WrongName`. Test one of them with `HasFlag`.
- **Certificate** has the subject, names, issuer, dates in UTC, key, thumbprints, chain, protocol and cipher suite. Collect
  it in a list for [Check Certificate Expiry](CheckCertificateExpiry.md).

The check compares the dates, the name and the chain with the trust store of the robot. It does not check whether
the certificate was revoked.

The step fails with `System.IO.IOException` when the server does not answer or does not complete a TLS handshake. It fails
with `System.TimeoutException` when **Timeout** ends. The time covers the name lookup, the connection and the handshake.

The activity closes the connection after the handshake and sends no data. It uses no proxy, no STARTTLS and no client
certificate. To check one server behind a load balancer, set **Host** to its address and **Server name** to the name.

## Minimal XAML

```xml
<super:GetServerCertificate
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities"
    Host="shop.example" />
```
