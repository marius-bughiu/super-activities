## Placement

Place **Sign AWS Request** directly before the activity that sends the request.
AWS accepts a signature only for a few minutes. Sign again for each attempt.
The activity can also run without Super Initialize.

## Example

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib"
    xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="x:String" Name="accessKeyId" />
    <Variable x:TypeArguments="sec:SecureString" Name="secretAccessKey" />
    <Variable x:TypeArguments="sec:SecureString" Name="sessionToken" />
    <Variable x:TypeArguments="x:String" Name="body" />
    <Variable x:TypeArguments="scg:Dictionary(x:String, x:String)" Name="headers" />
  </Sequence.Variables>
  <http:SignAwsRequest
    DisplayName="Private: Sign request" Url="https://api.example.com/orders" Method="POST"
    Region="eu-central-1" Service="execute-api" AccessKeyId="[accessKeyId]" SecretAccessKey="[secretAccessKey]"
    SessionToken="[sessionToken]" BodyText="[body]" SignedHeaders="[headers]" />
</Sequence>
```

The activity sends nothing. Pass all entries of **Signed headers** to the
request, together with the same URL, method and body. A change to one of them
makes the signature invalid.

Write a space in the address as `%20` and a plus sign as `%2B`. Leave out headers
that the client can change. The activity adds `x-amz-content-sha256` for S3 and
OpenSearch Serverless. For another service you can set it in **Headers**. The result contains the session token, so keep it in
the smallest scope and out of logs.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#sign-an-aws-request)
for the limits.
