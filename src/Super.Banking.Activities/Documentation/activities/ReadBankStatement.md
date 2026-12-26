## Read a statement

1. Set **File path**. The content decides the format, so the ending of the name does not matter.
2. Create variables for **Transactions** and, if you need them, **Statements**, **Details** and **Balances**.
3. For MT940 or BAI2 files that are not UTF-8, set **Encoding**, for example to `iso-8859-1`. For BAI2 files without a
   currency, set **Default currency**.

`Amount` is a Decimal and negative for money that leaves the account. Count only rows with the Status `Booked`. The others can
still change. The columns `Statement` and `Transaction` connect the tables.

`CustomerReference` is the end-to-end ID in camt, the reference of field 61 in MT940 and the customer reference in BAI2. If a bank
books several payments as one entry, the entry has no reference of its own and **Details** has one row for each payment.

The file fails as a whole if a total or a balance does not match, or if it has an unknown code.
Of a BAI2 type code, only the range is checked.
A bank can send transactions during the day and again in the final statement. For BAI2, `IsInterim` in **Statements** is True
for data that is not final. For camt, **Format** shows camt.052. Book from one kind of file only.
Keep the account and the statement number of each file, so that you never book a statement twice.

## Minimal XAML

```xml
<super:ReadBankStatement FilePath="statement.xml"
    xmlns:super="clr-namespace:Super.Banking.Activities;assembly=Super.Banking.Activities" />
```
