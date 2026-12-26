# M.Super.Edi.Activities

## Unreleased

- Add **Parse X12** and **Parse EDIFACT** to [read interchanges as JSON or tables](https://github.com/marius-bughiu/super-activities/blob/main/docs/edi.md).
  They find the delimiters and check counts and control numbers.
- Add **Build X12** and **Build EDIFACT** to write interchanges from the same JSON or tables. A new interchange needs
  only the header segments of your partner and your map.
- Read fields and loops by your own names with [a map in JSON](https://github.com/marius-bughiu/super-activities/blob/main/docs/edi.md#write-a-map).
  The package contains no dictionaries or maps of the standards.
- Add **Split EDI Interchange** to write one file per transaction, group or interchange without loading the input.
- Add **Create X12 Acknowledgment** for 997 and 999 and **Create CONTRL Acknowledgment** for EDIFACT.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Edi.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
