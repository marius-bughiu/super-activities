# Check an Okta or Keycloak client registration

[Main.xaml](Main.xaml) is a Visual Basic workflow. It gets an application token
using the client credentials grant with HTTP Basic client authentication.
It leaves the token in a local `SecureString`. It makes no resource request.
Use the [Entra sample](../oauth-entra/README.md) to see the separate opt-in
needed for a consumer that requires a String.

## Run one example

1. Create a test project for Windows or cross-platform. Add
   `M.Super.Http.Activities` and `UiPath.System.Activities`. Use the supplied
   file as **Main.xaml**. Leave **in_Provider** unset to skip both examples.
2. Follow the [provider guide](../../docs/oauth.md#provider-examples) to
   register a confidential client for one example. Confirm the provider
   accepts Basic. Restrict its roles and scopes to a test resource.
   For Okta, clear **Require Demonstrating Proof of Possession (DPoP) header
   in token requests** on the test application. Okta enables it by default
   for service applications. The activity supports bearer tokens only.
3. In the corresponding **Get OAuth Token** activity, replace the example
   URL with the exact HTTPS token endpoint from the provider. Keep the
   endpoint fixed in the reviewed workflow. For Okta, replace `orders.read`
   with the custom API scope. The Keycloak example requests default scopes.
4. Save the client ID and secret as the username and password of the matching
   Orchestrator Credential asset. Grant the Robot read access in this folder.
   Keep the `Private:*` exclusion and leave argument and verbose logging off.
5. Set **in_Provider** to the selected value for one test run.

| Input | Asset | Registration |
| --- | --- | --- |
| `Okta` | `SuperOkta` | Custom authorization server with a client credentials access policy |
| `Keycloak` | `SuperKeycloak` | Realm client with service accounts and client authentication enabled |

Verify that the selected **Get OAuth Token** completed successfully. Any
other input skips both branches. A successful token request establishes
authentication. The target API checks authorization separately. Keep the
secure variable inside the same sequence and out of logs and workflow outputs.
