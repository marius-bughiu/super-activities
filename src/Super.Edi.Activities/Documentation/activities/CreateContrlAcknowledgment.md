## Answer a file

Set the received file and **Control number**, which must be new for this partner. **Acknowledgment** is a complete interchange with one CONTRL
message. Sender and recipient are exchanged, and the test indicator is kept. A password in the received header is not copied.

**Version** is the version of the message with its release and agency. The default is `D:3:UN`, or `4:1:UN` if the received file uses syntax
version 4. Ask your partner if this is right.

## What is checked

A message is accepted if its trailer is present and its count and control number are correct. A group or an interchange with a wrong trailer
is rejected as a whole. The package has no dictionary, so it does not check codes or lengths, and it does not list single segments with errors.

To reject messages after your own checks, set **Rejected references** to their numbers. The `Reference` column of **Issues** in
Parse EDIFACT has the right form. If a number occurs twice in one group or interchange, both messages are rejected.

## No answer

CONTRL messages get no answer. If there is nothing else, the text is empty and no file is written. A file that cannot be divided into
segments is an error. Several interchanges in one file get one answer each, and then the control number must be a number.

## Minimal XAML

```xml
<super:CreateContrlAcknowledgment FilePath="orders.edi" ControlNumber="101"
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```
