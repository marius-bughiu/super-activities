![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Banking.Activities

Read bank statements in camt.052, camt.053, camt.054, MT940 and BAI2 into the same tables. Create SEPA credit transfer
files (pain.001) with checks before writing, and read the answer of the bank (pain.002). The package makes no network calls and works
in Windows and cross-platform projects without Super Initialize.

## Find a payment

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. Add **Read Bank Statement** and set the file from your bank. The activity finds the format itself.
3. Use the **Transactions** table. `Amount` is negative for money that leaves the account, and `CustomerReference` is
   the reference of the payment.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/bank-statement) has this workflow and
the same statement in two formats.

| Activity | Purpose |
| --- | --- |
| Read Bank Statement | Statements, transactions, payments inside a transaction and balances as tables |
| Create Payment File | A pain.001 file with SEPA credit transfers from a DataTable |
| Read Payment Status Report | What the bank accepted and rejected, with the reasons |

## Know the limits

- Contradictions are errors. Totals and balances of a statement must match, and one wrong payment stops the whole
  payment file. The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/bank-files.md) lists each check.
- Errors name the line, the row and the column, but never an account number, a name or an amount.
- The activities are not certified by a bank. Test each file with your bank before you use it for real payments.
- MT942, NACHA, payments outside SEPA and direct debits are not supported.

Runs on a licensed Robot, in Studio and with real bank files are [still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-bank-file-activities).

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Banking.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Banking.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Banking.Activities.dll` against the release workflow and commit.
