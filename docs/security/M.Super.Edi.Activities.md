# M.Super.Edi.Activities

Activities that read, write, split and acknowledge [X12 and EDIFACT files](../edi.md). The package works without any
other Super package.

## Destinations

None. The package has no network code. A path to a network share reaches the server of that share through the operating system.

## Data

It reads the files or texts of a step and returns their content to the workflow. Such files can contain personal data, for example in health care.
An error or issue names the segment and the element but never the value. An error about a map or JSON text can contain a name from it. An error about a file can contain its path. The **Issues** table also has control numbers of transactions.
The package writes nothing to the log itself. If you turn on argument capture in another Super package, start the display name
of a step with `Private:` to [keep its values out](../telemetry-capture.md#where-filtering-takes-place).

## Local files

**Build X12**, **Build EDIFACT** and both acknowledgments write the file in **Output path**, if it is set. A hidden temporary file
`.super-edi-<id>.tmp` in the same folder is renamed at the end, so a failed step keeps the previous file. A killed job can leave
the temporary file. **Split EDI Interchange** writes its parts directly to **Output folder** and never replaces a file. It deletes its parts if it fails. A killed job
can leave them. All files are readable by everyone who can read the folder. See [output of a workflow](local-artifacts.md#output-of-a-workflow).

## Secrets

An ISA or UNB segment can contain a password. The parse activities return it like any other element, and the parts of a split keep it. The
acknowledgments never copy it.

## Permissions

Read access to the input files, and write access to the folder of an output file.

## Cryptography

None. The files are neither encrypted nor signed. The package does not check who sent a file.

## When it fails

It fails closed. Damaged input, a value that the format cannot carry or a value above a [limit](../edi.md#limits) raises an error.

- A wrong count or control number raises an error too, unless you turn off **Fail on issues**. The acknowledgments then reject the
  transaction or the group.
- Limits on characters, values, parts and depth protect the job from crafted files.
- A file is accepted if its envelope is right. The package cannot tell whether its codes, lengths or amounts are valid.
