## Placement

Use this activity to find the telemetry of a value, or to join two data sets without the value. The
result is `[hmac:...]` with 64 lowercase hexadecimal digits. It is the text that Super's telemetry
contains when the redaction policy has the mode `hmac`.

Bind **Key** to the password of a Credential asset with the Base64 text of 32 random bytes. To join
with telemetry, use the asset of the setting **Redaction credential asset**.

## Get the same result as telemetry

Hash exactly the characters that the detector finds, with the same spaces and the same case. For
example, `4111 1111 1111 1111` and `4111111111111111` give different results. Use the offset and
length from [Redact Text](RedactText.md) to cut the value out of a text. In JSON, telemetry hashes the
value without escapes. Read the JSON first and hash the value of the property.

## Know the limits

The result cannot be turned back. Someone with the key can still try all likely values, such as
every phone number of a city. Protect the key and treat the result as personal data.

An empty value also has a hash. Skip blank values, or they join with each other.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:data="clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="joinKey" />
  </Sequence.Variables>
  <data:HashForJoin DisplayName="Private: Create a join key" Value="ana@example.org" Key="[joinKey]" />
</Sequence>
```
