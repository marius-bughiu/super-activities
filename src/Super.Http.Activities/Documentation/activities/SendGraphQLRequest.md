## Placement

Place **Super Initialize** first in an entry point for **SUPER-001**.
**Send GraphQL Request** can also run independently. For bearer authentication,
bind **Access token** directly to the secure output of **Get OAuth Token**.
A bound token must have a value. For anonymous access leave it unbound.
Keep the request, result and error handling private.

## Example

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="x:String" Name="result" />
  </Sequence.Variables>
  <http:SendGraphQLRequest DisplayName="Private: Find order"
    Endpoint="https://example.invalid/graphql"
    Query="query Find($id: ID!) { order(id: $id) { status } }"
    OperationName="Find" VariablesJson="{}{&quot;id&quot;:42}" DataJson="[result]" />
</Sequence>
```

This example shows the XAML escape for a leading brace. In a workflow, use
**Variables** for a dictionary or **Variables JSON** for one JSON object.
The activity sends one POST and returns the `data` value as JSON.

For a paged read, select `nodes` and `pageInfo { hasNextPage endCursor }`.
Set **Connection path** to dot-separated GraphQL field names or aliases below
`data`, such as `viewer.orders`. Omit spaces and array indexes. Use the string
variable `$after` in the query. **Data JSON** then holds an array. Check
**Truncated** before using it as a complete result. If `hasNextPage` is true,
a repeated cursor fails the activity even at a limit. A cursor is required
only to request another page.

A nonempty `errors` array on HTTP success raises `GraphQLException`.
Its `ErrorsJson` and `PartialDataJson` can contain private values. Keep both out
of logs. HTTP failures raise `HttpRequestException`. See the
[GraphQL guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/graphql.md)
for limits and network settings.
