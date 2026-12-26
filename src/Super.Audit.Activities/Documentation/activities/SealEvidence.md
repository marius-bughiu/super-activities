## Placement

Place **Super Initialize** first in each XAML entry point and test case
for **SUPER-001**. Place **Seal Evidence** after the step that decides, such as
the comparison of two totals or an approval.

The record goes only to the signed audit trail, which the operator of the machine
turns on. While it is off, nothing is recorded, **Sealed** is false and the log
has `SUPER-D058`.

## Values

Add the values that the control checked to **Inputs** and its results to
**Outputs**, up to 25 each. A name starts with a letter and has up to 64 letters,
digits, hyphens and underscores.

The record has the names and a keyed hash of each value. It never has a value.
The hash needs the `hmac` mode of the redaction policy and its key. Hash for Join in
M.Super.DataProtection.Activities creates the same hash, so you can compare a
claimed value later. A list, a table or another object has no hash. Convert it to
text first. A value under a sensitive name such as `Password`, a text that contains
a secret of the workflow and a text with more than 1,000,000 characters have none
either.

**Label** and **Control ID** are readable text in the record. Leave out personal
data, because the storage can keep it for years.

## If the evidence is not complete

**Sealed** is false if the trail did not take the record or if a value has no hash.
The job goes on. Turn on **Require record** to fail with
`InvalidOperationException` instead. True means that a queue took the record.
Delivery can still fail.

The [evidence guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md)
has examples for common controls.

## Minimal XAML

```xml
<audit:SealEvidence Label="Invoice total matches the order" ControlId="FIN-012"
    xmlns:audit="clr-namespace:Super.Audit.Activities;assembly=Super.Audit.Activities"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <audit:SealEvidence.Outputs>
    <InArgument x:TypeArguments="x:String" x:Key="Result">match</InArgument>
  </audit:SealEvidence.Outputs>
</audit:SealEvidence>
```
