## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**.
Then place **Get OAuth Token** immediately before the API call. The activity
can also run independently. Use a fixed, trusted token endpoint. Obtain the
client secret or other grant credentials from a credential store. Never
enter secrets in XAML. Keep the token and its consumers private.

## Client credentials example

This fragment demonstrates the endpoint and public client settings. Bind
**Client secret** to a secure variable before running. The default is Basic
authentication. Select **ClientSecretPost** if the provider requires the
secret in the form body. For **PrivateKeyJwt**, supply an RSA signing
certificate instead.

```xml
<http:GetOAuthToken xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities"
  DisplayName="Private: Request API access" TokenEndpoint="https://example.invalid/oauth/token"
  ClientId="registered-application" Scopes="orders.read" />
```

Use **Access token** where possible. If a consumer needs a String, enable
**Allow plain text output** and bind **Plain text bearer token** only in the
smallest private scope. The token has no `Bearer ` prefix. Check **Expires at**
and **Granted scopes**. For rotating grants, persist **New refresh token**
securely before discarding the old value.

See the [OAuth guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/oauth.md)
for the remaining grants, attended sign-in, caching, storage and error handling.

## Network settings

Token requests use the proxy, trusted certificates and timeouts from the
Super Extensions **Outbound HTTP** setting. See the
[outbound HTTP guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md).
The activity stops if it cannot read that setting, for example because
`SUPER_DISABLED=true` turns off the settings reader.
