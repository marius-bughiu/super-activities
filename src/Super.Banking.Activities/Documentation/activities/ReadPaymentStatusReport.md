## Read the answer

Set **File path** to the pain.002 file of the bank. Compare **Original message ID** with the Message ID of your payment file.

**Has rejections** is True if the bank rejected, canceled or blocked the file, a batch or a payment, or accepted only a part. **Statuses** has one row for
each status with its Level (`File`, `Batch` or `Payment`), the IDs of your payment file and the reasons. If the Status of a
payment is empty, the status of its batch or of the file applies.

False does not mean that the payments are executed. A bank can send several reports for one file, and a later one can
reject a payment. An unknown status code is an error. So is a payment without
a status if neither its batch nor the file has one.

## Minimal XAML

```xml
<super:ReadPaymentStatusReport FilePath="status.xml"
    xmlns:super="clr-namespace:Super.Banking.Activities;assembly=Super.Banking.Activities" />
```
