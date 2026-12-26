# M.Super.Banking.Activities

## Unreleased

- Add **Read Bank Statement** for camt.052, camt.053, camt.054, MT940 and BAI2. Every format gives the
  [same tables](https://github.com/marius-bughiu/super-activities/blob/main/docs/bank-files.md#read-a-statement), and
  balances and totals that do not match are an error.
- Add **Create Payment File** for SEPA credit transfers in pain.001.001.09 and pain.001.001.03. One wrong payment stops
  the whole file, and a file is never replaced.
- Add **Read Payment Status Report** for pain.002.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Banking.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
