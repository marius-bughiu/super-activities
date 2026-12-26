Use these activities to read bank statements, create files with SEPA credit transfers and read the answers of the bank.
Statements in camt.052, camt.053, camt.054, MT940 and BAI2 give the same tables. The package makes no network
calls and works in Windows and cross-platform projects without Super Initialize. Verification on a live
Robot, in Studio and with real bank files is pending.

## Choose an activity

- [Read Bank Statement](activities/ReadBankStatement.md) returns statements, transactions, payments and balances as tables.
- [Create Payment File](activities/CreatePaymentFile.md) checks a table of payments and writes a pain.001 file.
- [Read Payment Status Report](activities/ReadPaymentStatusReport.md) lists what the bank accepted and rejected in a pain.002 file.

## Errors

A contradiction in a file is an `InvalidDataException`. Its message names the format, the line and the field, or the row and
the column, but never an account number, a name or an amount. A retry does not help. Correct the data or ask the bank.

The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/bank-files.md)
has the meaning of each column for each format, all checks and the limits.
