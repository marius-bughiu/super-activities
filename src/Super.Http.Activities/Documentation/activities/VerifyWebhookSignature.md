## Placement

Place **Verify Webhook Signature** before any step that reads the body. The
activity can also run without Super Initialize.

## Example

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib"
    xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="scg:Dictionary(x:String, x:String)" Name="headers" />
    <Variable x:TypeArguments="x:String" Name="body" />
    <Variable x:TypeArguments="sec:SecureString" Name="secret" />
  </Sequence.Variables>
  <http:VerifyWebhookSignature
    DisplayName="Private: Check webhook" Preset="GitHub" Headers="[headers]" BodyText="[body]" Secret="[secret]" />
</Sequence>
```

The signature covers the exact bytes of the body. Pass them as **Body bytes**, or
as **Body text** if the text was read as UTF-8 without a change. A body that was
parsed and written again cannot be verified.

**Sender** knows Standard Webhooks, GitHub, Stripe, Slack and Shopify. Choose
`Custom` to describe another sender that uses HMAC. The properties for a custom
format are an error with any other sender.

A signed time must be inside the **Replay window**, which is 300 seconds by
default. GitHub and Shopify sign no time. Use an ID from the body to stop a
repeated request.

An invalid request stops the workflow with an error. Turn off **Throw on invalid**
to branch on **Is valid**. Wrong settings are always an error.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#verify-a-webhook)
for each sender and the custom format.
