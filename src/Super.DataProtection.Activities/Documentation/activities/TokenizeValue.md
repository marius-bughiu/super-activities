## Placement

Place this activity before the step that stores the value, and store **Token** instead. A workflow
with the same key restores it with [Detokenize Value](DetokenizeValue.md). If nobody needs the value
again, use [Hash for Join](HashForJoin.md).

Bind **Key** to the password of a Credential asset. It must be the Base64 text of 32 random bytes.

## Choose the key ID and the context

- **Key ID** is a public name for the key, for example `customers-2026`. Every token contains it, so you
  can still tell which key an old token needs after you create a new one. Without a value it is `k1`.
- **Context** names the place of the value, for example `customer.email`. A token copied to
  another place cannot be restored there. The token does not contain the context, so write it
  down. It is not a second key.

## Know what a token shows

Equal values give equal tokens under the same key, key ID and context. You can therefore join and
search by token. Everyone else who sees the tokens can also count repeated values. The length of a
token shows the length of its value in steps of 16 bytes.

Tokens are case-sensitive. Compare them that way in a database or in Excel. Values that differ only
in case, spaces or accents get different tokens. Bring them into one form first.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:data="clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="tokenKey" />
  </Sequence.Variables>
  <data:TokenizeValue DisplayName="Private: Tokenize the address" Value="ana@example.org"
      Key="[tokenKey]" KeyId="customers-2026" Context="customer.email" />
</Sequence>
```
