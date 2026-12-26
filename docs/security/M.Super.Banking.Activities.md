# M.Super.Banking.Activities

Activities that read [bank statements](../bank-files.md), write SEPA payment files and read the answers of the bank. The package
works without any other Super package.

## Destinations

None. The package has no network code. A path to a network share reaches the server of that share through the operating system.

## Data

It reads the files that a step names and returns names, account numbers, amounts and payment texts to the workflow as
tables. An error names the format, the line, the field, the row or the column, but never a value of the file or the table.
It writes nothing to the log itself.

**Debtor IBAN** and **Debtor name** of **Create Payment File** are arguments. If you turn on argument capture in another Super package, start the
display name of the step with `Private:` to [keep its values out](../telemetry-capture.md#where-filtering-takes-place). Do the same
for steps that use the tables. A Log Message needs this name also if only [log messages](../logs.md#private-data) are turned on, because they
need no argument capture.

## Local files

**Create Payment File** writes the file that the step names. It has names and account numbers in plain text and is readable by
everyone who can read the folder. An existing file is never replaced. A hidden temporary file `.super-banking-<id>.tmp` in the same folder is
renamed at the end. A killed job can leave the temporary file, which can have the same content. See [output of a workflow](local-artifacts.md#output-of-a-workflow).

## Secrets

None.

## Permissions

Read access to the input files and to the schema file, and write access to the folder of a payment file.

## Cryptography

None. Payment files are neither encrypted nor signed. The check digits of an IBAN find typing errors, not fraud.

## When it fails

It fails closed. A contradiction, a code that it cannot use or a value above a limit raises an error. One wrong payment stops the
whole payment file.

- Limits on size, rows and depth protect the job from [crafted files](../bank-files.md#limits-for-files-from-others).
- XML with a document type definition is rejected, so no file can read another one or call an address. This also applies to the schema file.
- The package cannot know whether an account belongs to the receiver. A person or another system must approve payments.
- Texts of a statement come from strangers. Do not use them as commands, file names or formulas without a check.
