## Placement

Place this activity directly before the step that needs the original value. Bind **Key** to the
credential that [Tokenize Value](TokenizeValue.md) used and enter the same **Context**. The text
between the two dots of a token is the key ID. It tells you which credential to read.

Keep the result in a variable with a small scope.

## Handle errors

- `CryptographicException` means that the key or the context is wrong, or that the token was
  changed. The message does not say which one. Check the key ID in the token, then the context.
  Also check whether the target system changed the case or cut the text.
- `FormatException` means that the text is not a token from Tokenize Value.

A token is accepted only as a whole. Spaces before or after it are also an error.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:data="clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="tokenKey" />
    <Variable x:TypeArguments="x:String" Name="token" />
  </Sequence.Variables>
  <data:DetokenizeValue DisplayName="Private: Restore the address" Token="[token]"
      Key="[tokenKey]" Context="customer.email" />
</Sequence>
```
