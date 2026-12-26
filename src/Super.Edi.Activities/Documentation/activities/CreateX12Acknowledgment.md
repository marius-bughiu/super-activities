## Answer a file

Set the received file and **Control number**, which must be new for this partner. **Acknowledgment** is a complete interchange with sender
and receiver exchanged. It answers each group with one 997. Received groups with another sender, receiver or version get their own group in the
answer. The authorization and security values of the received file are not copied.

**Type** `Implementation999` writes a 999 instead. It needs **Version**, the version that your partner expects in the group header.

## What is checked

A transaction is accepted if its trailer is present and its count and control number are correct. A group with a wrong trailer is rejected
as a whole. The package has no dictionary, so it does not check codes or lengths, and it does not list single segments with errors.

To reject transactions after your own checks, set **Rejected references** to their control numbers. The `Reference` column of
**Issues** in Parse X12 has the right form. If a number occurs twice in one group, both transactions are rejected.

**Is accepted** is false if anything was rejected or **Issues** has a row. A wrong ISA segment or interchange trailer appears only in **Issues**,
because a 997 cannot report it. This activity does not write a TA1.

## No answer

A group with acknowledgments gets no answer. If there is nothing else, the text is empty and no file is written. A file that cannot be
divided into segments is an error. Several interchanges in one file get one answer each. **Control number** is the number of the first
group and its interchange, and counts up for every further group.

## Minimal XAML

```xml
<super:CreateX12Acknowledgment FilePath="orders.x12" ControlNumber="101"
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```
