![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Edi.Activities

Read, write, split and acknowledge X12 and EDIFACT files in UiPath. The activities find the delimiters, check the
envelopes and return JSON or tables. Your own map gives fields and loops names. The package works offline in Windows and
cross-platform projects without Super Initialize.

## Read an order

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. Write a [map](https://github.com/marius-bughiu/super-activities/blob/main/docs/edi.md#write-a-map) with the segments that
   your partner describes in the guide you have. Read it with **Read Text File**.
3. Add **Parse X12** or **Parse EDIFACT**. Set the file and the map, and bind **Tables**.
4. Loop over the rows of the tables. The names in the map are the names of the tables and columns.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/edi-orders) reads an order, writes an
answer and creates the acknowledgment.

| Activity | Purpose |
| --- | --- |
| Parse X12, Parse EDIFACT | Read interchanges as JSON or tables and check counts and control numbers |
| Build X12, Build EDIFACT | Write interchanges from JSON or tables with correct counts |
| Split EDI Interchange | Writes one interchange per transaction, group or interchange, also for large files |
| Create X12 Acknowledgment | Writes a 997 or 999 for a received file |
| Create CONTRL Acknowledgment | Writes a CONTRL for a received file |

## Know the limits

- The package has no dictionaries, code lists or maps of X12 or EDIFACT, because they are protected. It cannot tell whether
  a code or a length is allowed. Your map only checks which segments and values are present.
- Acknowledgments accept or reject whole transactions. They do not list single segments or elements with errors.
- Binary segments, interactive EDIFACT and the transport over AS2 are not supported.
- **Parse** and **Build** keep up to 67,108,864 characters in memory. Split a larger file first.

Runs on a licensed Robot, in Studio and with EDI software of a partner are [still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-edi-activities).

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Edi.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Edi.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Edi.Activities.dll` against the release workflow and commit.
