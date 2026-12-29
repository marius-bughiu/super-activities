# Wait for a job of another service

[WaitForJob.xaml](WaitForJob.xaml) reads the status of a job from an HTTP API until the
job ends. It combines [Poll Until](../../src/Super.Activities/Documentation/activities/PollUntil.md)
with UiPath's **HTTP Request** and expects a JSON answer such as `{"status":"Running"}`.
The address in the sample is a placeholder that cannot be reached.

1. [Set up the local build](../README.md) of `M.Super.Activities` in a Windows project.
   **HTTP Request** also needs `UiPath.WebAPI.Activities` 2.5.3. Copy `WaitForJob.xaml` into the project.
2. In **Request the job**, replace `https://jobs.example.invalid/v1/jobs/` with the
   address of your service. Keep it fixed in the workflow. The sample escapes the job ID
   before it adds the ID to the address.
3. In the **Condition** of the scope, name every status that ends a job in your service.
   The workflow waits until the timeout if one is missing.
4. Call the workflow with **Invoke Workflow File** and pass the job ID as `in_JobId`.

| Answer | What the workflow does |
| --- | --- |
| `200` with `Running` or another open status | Checks again after 1, 2, 4, 8 and 16 seconds, then every 30 seconds. |
| `200` with `Completed` | Ends the wait and continues. |
| `200` with `Failed` or `Canceled` | Ends the wait and raises an error that names the status. |
| `429`, a `5xx` status or a failed connection | Raises an `HttpRequestException` in the body. **Not ready on** lists it, so the next check follows. HTTP Request reports a failed connection as `503`. |
| No answer within 10 seconds | HTTP Request raises a cancellation error, which would end the wait. The Try Catch around it raises an `HttpRequestException` instead, so the next check follows. |
| Any other status, such as `404` | Ends the wait at once and names the HTTP status. |
| The ten-minute budget runs out and the last check finishes without a final status | Raises `System.TimeoutException` with the number of attempts. |

[HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request)
waits 10 seconds for the response headers by default. Keep that limit, because Poll Until
never stops a check that is already running. The limit does not cover the rest of the
answer. The sample turns off the activity's own retries and does not read a `Retry-After`
header.

For an API with OAuth, add [Get OAuth Token](../../docs/oauth.md) to the body before the
request. It reuses the cached token and requests a new one when the old one is about to
expire. Keep credentials, tokens and response bodies out of logs and error messages.

The automated tests run this workflow with a stand-in for HTTP Request. Before you rely on
it, stop your test service for one check and delay another answer for more than 10 seconds.
Confirm that the wait continues both times.
