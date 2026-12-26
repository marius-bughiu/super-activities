## Create a file

1. Build a DataTable with the columns `Name`, `Iban`, `Amount` and `EndToEndId`. Optional columns are `Bic`, `Currency`,
   `Remittance`, `CreditorReference`, `Town` and `Country`. Remove all others. `Amount` must be a Decimal, a whole number or a
   text such as `1234.56`. A Double is refused.
2. Set **File path** to a new name, **Message ID** to your unique ID of this file and the name and IBAN of the account that pays.
3. Set **Execution date**, and **Expected count** and **Expected total** from another source, such as the approval.
4. Choose the **Message version** that your bank accepts.

The activity checks every payment before it writes. If one is wrong, it writes no file and names the rows and columns.
It corrects nothing. IBANs must have no spaces, and texts can only have the letters `a-z` and `A-Z`, digits, spaces and
the characters `/ - ? : ( ) . , ' +`.

An existing file is never replaced. If you create the same file again after an error, keep its Message ID, so that the bank can
find the duplicate. Payments to or from a SEPA country outside the EEA need **Debtor town** and **Debtor country**.

Set **Schema file** to the XSD of your bank to check the message against it. It must be one complete file.

The activity cannot know whether an account belongs to the receiver. Let a person or another system approve the payments.

## Minimal XAML

```xml
<super:CreatePaymentFile FilePath="payments.xml" Payments="[New System.Data.DataTable()]" MessageId="RUN-2026-03-02"
    DebtorName="Example Company" DebtorIban="DE97999999990000012345" ExecutionDate="[DateTime.Today]"
    xmlns:super="clr-namespace:Super.Banking.Activities;assembly=Super.Banking.Activities" />
```
