# Read the organization ID from Microsoft Graph

[Main.xaml](Main.xaml) is a Visual Basic workflow for the Microsoft public
cloud. It uses [Get OAuth Token](../../docs/oauth.md) with the client
credentials grant, then passes the token to UiPath's **HTTP Request**.
**in_RunExample** defaults to `False`. Leaving it unset skips the credential
lookup, token acquisition and Graph request.

## Set up a test process

1. In a Windows or cross-platform project, install `M.Super.Http.Activities`,
   `UiPath.System.Activities` (24.10.11 or 26.10.2) and
   `UiPath.WebAPI.Activities` 2.5.3. Set the supplied **Main.xaml** as the
   entry point. NuGet restores `M.Super.Extensions` for **Super Initialize**.
2. Register a dedicated single-tenant app in Microsoft Entra ID. Grant only
   the Microsoft Graph **application** permission `Organization.Read.All` and
   obtain administrator consent. This is the least privileged application
   permission for [GET /organization](https://learn.microsoft.com/en-us/graph/api/organization-list?view=graph-rest-1.0).
   The [app-only flow](https://learn.microsoft.com/en-us/graph/auth-v2-service)
   uses `https://graph.microsoft.com/.default`, which requests all Graph
   application permissions already granted to the app.
3. In **Get OAuth Token**, replace the all-zero GUID in **Token endpoint**
   with the directory's tenant ID. Keep the token endpoint, scope and
   Graph URL fixed in the reviewed workflow. Do not accept destinations
   from job arguments or queue items.
4. Create an Orchestrator **Credential** asset named `SuperEntraGraph` in
   the process folder. Set the username to the application (client) ID and
   the password to the client secret **value**. Give the Robot access to
   the asset as described in [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
   The activity supplies the password as a local `SecureString`.

## Review the token handoff

The [HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request)
activity in [WebAPI 2.5.3](https://pkgs.uipath.com/official/flatcontainer/uipath.webapi.activities/2.5.3/uipath.webapi.activities.2.5.3.nupkg)
requires a `String` for its `OAuthToken` input. The sample enables **Allow
plain text output** (`ExposeBearerToken="True"`) on **Get OAuth Token**.
Its **Plain text bearer token** output is readable in memory. The workflow
variable is local to the request Sequence and feeds the **Bearer token**
field directly. HTTP Request adds the `Bearer` prefix.

Leave argument capture and verbose logging off. Keep the `Private:` display
names and the `Private:*` exclusion in `runtimeOptions.excludedLoggedData`.
Keep credentials, tokens and response bodies out of logs, job arguments
and persisted workflow state. If plaintext token handling is prohibited,
leave this example disabled.

## Verify the request

Only after setup and approval, set **in_RunExample** to `True` for a test
job. The workflow sends `GET https://graph.microsoft.com/v1.0/organization?$select=id`
with redirects, cookies and raw request debugging disabled. It checks for
HTTP 200 and leaves the response in a local variable. An unexpected status
raises a fixed error without printing the response. The workflow returns
no token or organization data.
