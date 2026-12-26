Use these activities to read, write, split and acknowledge X12 and EDIFACT files. They find the delimiters, check counts and
control numbers, and return JSON or tables. Your own map gives the values names. The package works offline in Windows and
cross-platform projects without Super Initialize. It contains no dictionaries, code lists or maps of the standards.
Verification on a live Robot and in Studio is pending.

## Choose an activity

- [Parse X12](activities/ParseX12.md) and [Parse EDIFACT](activities/ParseEdifact.md) read interchanges.
- [Build X12](activities/BuildX12.md) and [Build EDIFACT](activities/BuildEdifact.md) write interchanges.
- [Split EDI Interchange](activities/SplitEdiInterchange.md) writes one interchange per transaction, group or interchange.
- [Create X12 Acknowledgment](activities/CreateX12Acknowledgment.md) answers a received file with a 997 or 999.
- [Create CONTRL Acknowledgment](activities/CreateContrlAcknowledgment.md) answers a received EDIFACT file.

## Write a map

A map is a JSON text for one transaction type. It lists the segments and loops in the order of the guide that your partner
gave you. An array of maps reads files with several types.

```json
{
  "transaction": "850",
  "name": "Orders",
  "segments": [
    { "id": "BEG", "required": true, "fields": { "OrderNumber": 3, "OrderDate": 5 } },
    { "loop": "Lines", "segments": [
      { "id": "PO1", "fixed": { "3": "EA" }, "fields": { "Quantity": 2, "Price": 4 } }
    ] }
  ],
  "ignoreUnmapped": true
}
```

| Name | Meaning |
| --- | --- |
| `transaction` | X12 identifier such as `850`, or EDIFACT type such as `ORDERS` or `ORDERS:D:96A:UN` |
| `name` | Name of the first table. Defaults to the transaction |
| `implementation` | Third element of the ST segment in X12, if your partner uses it |
| `ignoreUnmapped` | `true` reads only the named values. By default, a value or segment that the map does not name is an issue |
| `segments` | Segments with `id`, or loops with `loop` and their own `segments` |
| `fields` | Your names with the position: `3`, `3.2` for the second component, `3[2]` for the second repetition |
| `fixed` | Positions with a value that must be equal when reading and is written when building |
| `required` | `true` reports a missing segment or loop, and writes a segment with `fixed` values even if its fields are empty |

The first entry of a loop is the segment that starts each repetition. A segment that repeats is a loop with one entry.

The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/edi.md)
describes the JSON text, the tables, the checks and the limits.
