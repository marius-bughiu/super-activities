# Read bank statements and create payment files

`M.Super.Banking.Activities` reads the files that a bank sends and writes files with SEPA credit transfers. It makes no
network calls, needs no Super Initialize and works in Windows and cross-platform projects. Try the
[sample](../samples/bank-statement/README.md) first. Each activity has a
[reference page](../src/Super.Banking.Activities/Documentation/overview.md).

These activities check much, but they are not certified by any bank or standards body. Test with your bank before you use them for
real payments. [Runs on a Robot, in Studio and with real bank files](robot-compatibility.md#check-the-bank-file-activities) are still open.

| You want to | Use |
| --- | --- |
| Compare incoming payments with invoices | **Read Bank Statement** |
| Pay suppliers | **Create Payment File** |
| See what the bank rejected | **Read Payment Status Report** |

## Read a statement

**Read Bank Statement** finds the format from the content of the file.

| Format | Versions |
| --- | --- |
| camt.052, camt.053, camt.054 | camt.05x.001.02 to camt.05x.001.13 |
| MT940 | With the envelope of the SWIFT network or as plain fields |
| BAI2 | Version 2 of the file header |

Every format gives the same tables with the same columns. A value that a format does not have is `DBNull`.

**Statements** has one row for each statement.

| Column | camt | MT940 | BAI2 |
| --- | --- | --- | --- |
| Statement | Number of the row, which the other tables use | The same | The same |
| StatementId | `Id` | Field 20 | |
| SequenceNumber | `ElctrncSeqNb`, or else `LglSeqNb` | Field 28C | File ID |
| Page | `PgNb` | Field 28C | |
| CopyIndicator | `CpyDplctInd`. `DUPL`, `COPY` and `CODU` mark a copy that you may have booked already. | | |
| IsInterim | | | True for the as-of-date modifier 1 or 3, False for 2 or 4. Empty if record 02 has none. |
| Account, Currency | `Acct` | Fields 25 and 60 | Record 03, or 02 for the currency |
| AccountOwner | `Acct/Ownr/Nm` | | |
| Bank | BIC of `Acct/Svcr` | BIC in field 25P | Originator in record 02 |
| FromDate, ToDate | `FrToDt` | ToDate is the date of field 62 | ToDate is the as-of date |
| OpeningBalance | `OPBD`, or else `PRCD` | Field 60F | Type code 010 |
| ClosingBalance | `CLBD` | Field 62F | Type code 015 |
| TransactionCount | All transactions | The same | The same |
| BookedCredits, BookedDebits | Sums of the booked transactions, both positive | The same | The same |
| Information | `AddtlStmtInf` | Field 86 at the end | |

**Transactions** has one row for each entry. `Statement` and `Transaction` identify it.

| Column | camt | MT940 | BAI2 |
| --- | --- | --- | --- |
| Account, Currency | As above | As above | As above |
| BookingDate | `BookgDt` | Entry date of field 61 ¹ | As-of date |
| ValueDate | `ValDt` | Value date of field 61 | Only for the funds type V |
| Amount | Negative for `DBIT` | Negative for D and RC | Negative for a debit type code |
| Status | Booked, Pending, Information or Future | Booked | Booked, or Information for the type code 890 |
| IsReversal | `RvslInd` | True for RC and RD | False |
| EntryReference | `NtryRef` | | |
| IsoTransactionCode | Domain, family and subfamily, such as `PMNT-RCDT-ESCT` | | |
| BankTransactionCode | Proprietary code | Transaction type, such as `NTRF` | Type code |
| Description | `AddtlNtryInf` | Field 86 | Text |
| SupplementaryDetails | | Further lines of field 61 | |
| DetailCount | Number of payments in the entry | 0 | 0 |
| CustomerReference | `EndToEndId` | Reference of field 61 | Customer reference |
| BankReference | `AcctSvcrRef` | The part after `//` | Bank reference |
| BatchReference, InstructionReference, MandateReference | `PmtInfId`, `InstrId`, `MndtId` | | |
| DebtorName, DebtorAccount, DebtorBank | `Dbtr`, `DbtrAcct`, `DbtrAgt` | | |
| CreditorName, CreditorAccount, CreditorBank | `Cdtr`, `CdtrAcct`, `CdtrAgt` | | |
| Remittance, CreditorReference | `Ustrd`, `CdtrRefInf/Ref` | | |
| ReturnReason | `RtrInf` | | |

¹ The entry date has no year. The activity takes the year that brings it closest to the closing balance. Without an entry
date the column is empty.

`NONREF` and `NOTPROVIDED` mean that there is no reference, so the column is empty. Several lines of a text are separated by a
line feed. Banks use field 86 in different ways, so its text is not split any further.

A bank can book many payments as one entry. Then the columns from CustomerReference to ReturnReason of the entry are
empty, except what the entry says itself, and **Details** has one row for each payment. If an entry has exactly one payment,
both tables have its fields. Details also has the amount of each payment if the bank sent it. It is not compared with the
entry, because fees and exchange rates can be between them. Its Description comes from `AddtlTxInf`.

**Balances** has every balance that the bank sent, with the code of the format. Type is Opening, PreviousClosing, Closing, Interim,
OpeningAvailable, ClosingAvailable, InterimAvailable, ForwardAvailable, Expected, TotalCredits, TotalDebits or Other. BAI2
can also have an ItemCount.

### What is checked

A file with a contradiction stops the activity. The error names the format, the line and the field, but never a value.
For camt, the line is the one where the statement or the entry starts.

- **Amounts** are decimals with the decimal places of their currency. An amount with more places, an unknown currency or
  another currency than the account is an error.
- **camt:** the opening balance and the booked entries must give the closing balance, if the file has both. The numbers and sums in
  `TxsSummry` must match, except the net amount. Both checks are left out for a statement with several pages, because the totals can
  belong to all pages. The same statement ID twice in one file is an error.
- **MT940:** the opening balance and the transactions must give the closing balance on every page. A following page in the
  same file must continue the balance of the page before it.
- **BAI2:** the totals and the numbers of records, accounts and groups in the records 49, 98 and 99 must match. The balances are
  not compared with the transactions, because a BAI2 file does not have to list all of them.
- **BAI2 type codes:** only the range is checked. It decides whether a transaction is a credit or a debit. The package has no list
  of all codes, so a code of a summary in record 16 is not noticed.
- Other unknown fields, records, codes and statuses are errors in MT940 and BAI2. A camt message has hundreds of optional
  elements. Those that are not in the tables above are ignored.

A bank can send the same transaction twice, in a report during the day and in the final statement. Both can have the Status
`Booked`. Reports during the day are camt.052, which **Format** shows, and BAI2 accounts with IsInterim True. A camt.054
notification can repeat transactions too. Book from one kind of file only.

Nothing remembers which files you have read. Store the account and the statement number to avoid that you book a statement twice, for
example with [Run Once](run-once.md).

### Settings for some banks

- **Encoding.** MT940 and BAI2 files do not name their encoding. The activity reads UTF-8 and fails at a wrong byte. Set
  **Encoding** to `iso-8859-1` or `windows-1252` if the bank uses it.
- **Default currency.** Many BAI2 files name no currency. Since the currency decides where the decimal point is, the
  activity asks for it. Set `USD` if the bank told you so.

## Create a payment file

**Create Payment File** writes one pain.001 message with one batch of SEPA credit transfers from one account. The table has
one row for each payment and these columns. The names are case-sensitive.

| Column | Content |
| --- | --- |
| Name | Name of the receiver, up to 70 characters |
| Iban | IBAN of a SEPA country in capital letters without spaces |
| Amount | Decimal or whole number, or a text such as `1234.56` |
| EndToEndId | Your unique reference for this payment, up to 35 characters. The receiver sees it. |
| Bic | Optional. BIC of the bank of the receiver. |
| Currency | Optional. Must be `EUR`. |
| Remittance | Optional. Text for the receiver, up to 140 characters. |
| CreditorReference | Optional. An `RF` reference from the invoice, instead of Remittance. |
| Town, Country | Optional. Address of the receiver, always both. |

A wrong payment costs money. The activity checks everything first, corrects nothing and writes no file if it finds a problem. The error lists
the first problems with row and column, but without the values.

- IBAN: country in SEPA, length and check digits. BIC: form only, with the stricter form of pain.001.001.03 for V03. `RF` reference: check digits.
- Text: only the characters that every bank in SEPA must accept, which are `a-z A-Z 0-9 / - ? : ( ) . , ' +` and the space. Replace letters such as `ü`
  yourself, because the right replacement depends on the language.
- Amount: from 0.01 to 999999999.99 with at most two decimal places. A Double is refused, because it cannot hold most amounts exactly.
  Excel columns often contain them. Convert them with `Math.Round(CDec(value), 2)` after you checked the source.
- **EndToEndId** must be unique in the table.
- A column with another name is an error. Otherwise a misspelled column would leave out the reference of every payment.
- **Execution date** must not be before today.
- A payment to or from a SEPA country outside the EEA, such as Switzerland, needs **Debtor town** and **Debtor country**.
- **Expected count** and **Expected total** compare the table with numbers from another source, such as the approval. Set both.

The activity never replaces a file. Give each file a new name and a new **Message ID**. If you create the same file again
after an error, use the same Message ID, so that the bank can find the duplicate.

**Message version** V09 writes pain.001.001.09, which the current SEPA guidelines describe. V03 writes pain.001.001.03 for banks that still ask for it.

Many banks have a schema file with their own rules. Set **Schema file** to that XSD, and the message must match it before the file is
written. The schema must be one complete file, because no other file and no address in it is loaded. The package contains no
schema. You find the ones of ISO 20022 in its [message catalogue](https://www.iso20022.org/iso-20022-message-definitions).

### What you must check yourself

The activity does not know whether an account exists or belongs to the name, whether the day is a bank holiday,
whether BIC and IBAN belong together or whether the same invoice was paid before. Keep the approval of the payments and the release of the file at the bank separate from the robot.

The file has names and account numbers in plain text and no signature. Write it to a folder that only the robot and
the bank software can read, and delete it as your rules require.

## Read the answer of the bank

**Read Payment Status Report** reads pain.002.001.03 to pain.002.001.15. **Statuses** has one row for each status.

| Column | Content |
| --- | --- |
| Level | File, Batch or Payment |
| BatchId, EndToEndId, InstructionId | IDs from your payment file |
| Status | ISO code, such as `ACCP`, `ACSC`, `PDNG` or `RJCT`. Empty if the bank gave only a reason or an ID. The status of the level above applies. |
| ReasonCodes, ReasonText | Codes separated by commas, and the texts of the bank |
| Amount, Currency | Amount of the payment, if the bank repeats it |
| BankReference | Reference of the bank |

**Has rejections** is True if a file, batch or payment has the status `RJCT`, `CANC`, `BLCK` or `PART`. False does not mean that
the payments are executed. A bank can send several reports, and later ones can reject a payment.

An unknown status code is an error. So is a rejected payment in an accepted file or an accepted one in a rejected file.
A payment without a status is an error too if neither its batch nor the file has one.

## Limits for files from others

A file can have up to 128 MiB and 1,000,000 rows in all tables. The schema file has the same limit in bytes. XML files must not have a document type definition, and
elements can be nested 100 times. Nothing in a file can load another file or address. A payment file can have up to 100,000 payments.

## What is not supported

MT942, NACHA files, payments outside SEPA (CBPR+), direct debits, encrypted or compressed files, and connections to a bank such as EBICS.
BAI2 deletions, corrections and test groups, batch details (record 89) and loan transactions (type codes 700 to 799 in
record 16) are errors. [#155](https://github.com/marius-bughiu/super-activities/issues/155) has the open parts.

## Lists that change

[Money.cs](../src/Super.Banking.Activities/Files/Money.cs) has the currencies and their decimal places. Compare it with
[ISO 4217](https://www.six-group.com/en/products-services/financial-information/data-standards.html).
[SepaText.cs](../src/Super.Banking.Activities/Payments/SepaText.cs) has the SEPA countries and the length of their IBANs. Compare it with the
[list of the EPC](https://www.europeanpaymentscouncil.eu/document-library/other/epc-list-sepa-scheme-countries). Do this before each release.

The rules come from the [SEPA credit transfer guidelines](https://www.europeanpaymentscouncil.eu/what-we-do/sepa-credit-transfer),
the [ISO 20022](https://www.iso20022.org/) message definitions, the SWIFT standards for MT940 and the specification of
BAI2 and its successor X9.121. The repository has no copy of them. All examples and test files are invented.
