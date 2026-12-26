## Placement

Place **Create JWT** directly before the request that needs the token. The
token expires after 300 seconds by default. The activity can also run
without Super Initialize.

## Example

This sequence signs a token with a private key from a secure variable. Fill the
variable from a credential store first.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="privateKey" />
    <Variable x:TypeArguments="sec:SecureString" Name="token" />
  </Sequence.Variables>
  <http:CreateJwt
    DisplayName="Private: Create token" Algorithm="ES256" Issuer="robot-orders" Audience="https://api.example.com"
    PrivateKey="[privateKey]" Token="[token]" />
</Sequence>
```

Set exactly one key. PS and RS algorithms need an RSA key with at least 2048
bits. ES256, ES384 and ES512 need a key on P-256, P-384 and P-521. HS
algorithms need a shared secret with at least 32, 48 or 64 bytes. The key can
be a PEM text without a password, a PFX file or a certificate in the Windows
store.

**Additional claims** takes one JSON object. The activity sets the issue time,
the expiry time and a random ID. A claim that is set twice is an error. A token
is not encrypted, so leave personal data out of it.

**Token** is a `SecureString`. **Plain text token** stays empty unless **Allow
plain text output** is on.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#create-a-token)
for all options.
