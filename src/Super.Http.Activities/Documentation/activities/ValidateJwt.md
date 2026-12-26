## Placement

Place **Validate JWT** before any step that uses the token or its claims. The
activity can also run without Super Initialize.

## Example

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="x:String" Name="token" />
    <Variable x:TypeArguments="x:String" Name="claims" />
  </Sequence.Variables>
  <http:ValidateJwt
    DisplayName="Private: Check token" Token="[token]" AllowedAlgorithms="RS256" Issuer="https://issuer.example.com"
    Audience="orders" JwksUrl="https://issuer.example.com/keys" ClaimsJson="[claims]" />
</Sequence>
```

The algorithm must be in **Allowed algorithms**. The issuer and the audience
must match exactly, and the token must have an expiry time. Set one source of
keys: **Key set URL**, **Public key**, or **Shared secret** for HS algorithms. A
public key that fits none of the allowed algorithms is an error.

An invalid token stops the workflow with an error. Turn off **Throw on invalid**
to branch on **Is valid**. **Failure reason** then says what is wrong. Wrong
settings and a failed download are always an error.

A downloaded key set stays in memory for one hour. An unknown key causes one more
download, at most once a minute. The download uses the
[network settings](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md)
of Super Extensions and fails if `SUPER_DISABLED=true` turns off the settings
reader. The other key sources do not need them.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#validate-a-token)
for the checks and their limits.
