# Send GraphQL Request

Use **Send GraphQL Request** in `M.Super.Http.Activities` when you have a GraphQL
document and want its result as JSON. It sends a UTF-8 JSON POST to a trusted
HTTPS endpoint. Set **Query** to the document itself. Supply **Operation name**
when the document contains several operations.

## Pass values separately

For a synthetic order lookup, use this document.

```graphql
query Find($text: String, $after: String) {
  viewer {
    orders(filter: $text, first: 25, after: $after) {
      nodes { id }
      pageInfo { hasNextPage endCursor }
    }
  }
}
```

Set **Operation name** to `Find`. Pick one input for the values.

- **Variables** accepts a `Dictionary<string, object>` of JSON-compatible values.
  For example, in C# use `new Dictionary<string, object> { ["text"] = "A \"quote\"\n雪", ["after"] = null }`.
  Use simple data. System.Text.Json can read public properties of objects passed to the serializer.
- **Variables JSON** accepts a JSON object such as `{"text":"A \"quote\"\n雪","after":null}`.
  A duplicate name, a JSON string containing an object or an array is invalid.

Omit the dollar sign in keys. An explicit null stays null. Leave both inputs
empty to omit variables on a single request. With **Connection path** empty,
the activity returns the entire `data` value as **Data JSON**, even when
`hasNextPage` is true. It never rewrites the document.

## Collect nodes from a connection

For the example above, set **Connection path** to `viewer.orders`. Use the
field names or aliases below `data`, separated by dots. Each name must match
`[A-Za-z_][A-Za-z0-9_]*`. Spaces, array indexes and empty segments fail
before the first POST. Leave the path empty for a single request.

The path must lead to an object with a `nodes` array and a `pageInfo` object
with a boolean `hasNextPage`. The activity collects nodes in order, preserving
nulls. It accepts a starting string cursor in `variables.after` and updates a
private copy with `pageInfo.endCursor` for each next request. Use paging only
for reads that accept `$after`. The activity does not parse the document or
prevent repeated mutations.

When `hasNextPage` is true, a cursor that repeats any earlier cursor, including
the starting cursor, fails the step even at a page or item limit. A missing or
empty cursor only fails when another request is needed. When `hasNextPage` is
false, the activity ignores the cursor.

**Maximum pages** defaults to 10 (1–100) and **Maximum items** to 1,000
(1–100,000). The query controls the size of each page. For two pages with
`[{"id":1},{"id":2}]` and `[{"id":3}]`, a one-page cap yields the first array
and **Truncated** is true. A three-item cap with both pages available returns
all three nodes and **Truncated** is false if there are no more pages.
A cap can cut a page short. The result has no resume cursor.

## Credentials and network settings

- Bind **Access token** to the `SecureString` output of [Get OAuth Token](oauth.md).
  The activity adds the bearer prefix. A bound expression that returns null
  or an empty token stops the step before sending. Alternatively, supply an authorization
  header in **Headers**. Header values are plain text. Keep credentials out
  of the address, query, variables, XAML and logs.
- Use a fixed HTTPS endpoint of up to 2,048 characters without user information,
  query string or fragment. Header names must be distinct ignoring case and at
  most 128 characters long. Values can contain up to 16,384 printable ASCII
  characters. The same length limit applies to a bearer token, without spaces.
  The client owns Accept, Accept-Encoding, Host, connection and framing
  headers, and all Content- and Proxy- headers.
- The [outbound HTTP profile](outbound-http.md) supplies proxy, TLS trust,
  connection and request timeouts. The identity client bypasses proxies for
  loopback, presents no collector certificate, stores no cookies and follows
  no redirects. **Timeout in milliseconds** overrides `requestTimeoutMs`
  per page, including the body. The allowed range is 1–600,000 ms.
  Invalid settings and `SUPER_DISABLED=true` prevent the request.
- Each encoded request body is limited to 1 MiB. Responses together may use
  up to 8 MiB per invocation. Exceeding either limit fails the step.

## Handle failures

A non-2xx response raises `HttpRequestException` with the HTTP status.
A timeout raises `TimeoutException`. Workflow cancellation stops the pending
request. The activity makes no application-level retries. The server may
already have processed the operation.

On HTTP success, catch `Super.Http.Activities.GraphQLException` for a nonempty
`errors` array. Read `ErrorsJson` for all messages, paths and extensions and
`PartialDataJson` for the failing page's `data`. An absent field gives a null
reference. An explicit JSON null gives the text `null`. No earlier pages
are returned on failure. Malformed responses fail the step.

Super skips argument capture on this activity. Treat the response and both
exception properties as untrusted, sensitive data. Use a private scope and
keep logging off for activities that handle them.

The [workflow tests](../tests/Super.Http.Activities.Tests/GraphQLWorkflowTests.cs)
use local HTTPS fixtures. Run them with
`dotnet test tests/Super.Http.Activities.Tests -c Release --filter FullyQualifiedName~GraphQL`.
They do not establish behavior in Studio, on a Robot or with any provider.
