# X12 and EDIFACT files

Install **M.Super.Edi.Activities** in a Windows or cross-platform project. It reads, writes, splits and acknowledges EDI
files without a network and without Super Initialize. The [reference page](../src/Super.Edi.Activities/Documentation/overview.md)
lists the seven activities, and the [sample](../samples/edi-orders/README.md) answers an order.

## No dictionaries

The [policy of X12](https://x12.org/products/ip-use) protects its implementation guides, tables and schemas. The package therefore
contains no dictionary, no code list, no map and no example of X12 or EDIFACT. You describe your messages yourself in a map, from the
guide that your partner gave you.

The code knows only what an envelope and an acknowledgment need:

- the names of the envelope segments, the positions of their counts and control numbers, and the fixed lengths in the ISA segment
- the segments and the few codes in a 997, 999 or CONTRL for the problems that these activities find

The owner of this repository must have this second list reviewed before the first release.

## Read a file

**Parse X12** and **Parse EDIFACT** take the delimiters from the ISA or UNA segment, for each interchange again. EDIFACT without a UNA uses the
standard delimiters. The JSON text follows the envelopes:

```json
{
  "format": "X12",
  "interchanges": [
    {
      "delimiters": { "element": "*", "component": ":", "segment": "~", "repetition": "^", "lineBreak": "\n", "endsWithLineBreak": true },
      "header": ["ISA", "00", "..."],
      "groups": [
        {
          "header": ["GS", "PO", "..."],
          "transactions": [
            {
              "header": ["ST", "850", "0001"],
              "segments": [["PO1", "1", "5", ["a", "b"], { "repeats": ["c", "d"] }]],
              "trailer": ["SE", "3", "0001"]
            }
          ],
          "trailer": ["GE", "1", "42"]
        }
      ],
      "trailer": ["IEA", "1", "000000042"]
    }
  ]
}
```

An element is a text, an array with its components, or an object with its repetitions. Values are not changed, so numbers and dates stay text.
Release characters of EDIFACT are removed. EDIFACT messages are called transactions here too, and messages without a group are in one group without
`header`. X12 segments between the ISA and the first group are in `segments` of the interchange.

If you write this text yourself, you can leave out `delimiters` and the names in it. Build then uses the standard delimiters, and the repetition
separator that the header says: ISA11 in X12, or `*` in EDIFACT with syntax version 4. EDIFACT with other delimiters needs `"una": true`.

**Build X12** and **Build EDIFACT** turn this text, or the tables, into the same file again, byte for byte. The
[tests](../tests/Super.Edi.Activities.Tests/RoundTripTests.cs) check this with random interchanges. These details are not kept:

- blanks, a byte order mark or an end-of-file character before or after an interchange
- line breaks between segments, if they are not all the same
- a release character before a character that does not need it
- the reserved character of a UNA before syntax version 4, which becomes a space
- counts, control numbers in trailers and ISA lengths, if they are wrong

## Write a map

The [reference page](../src/Super.Edi.Activities/Documentation/overview.md#write-a-map) explains each name. A map gives you:

- names instead of positions in the JSON text, and one table for the transaction and each loop
- issues for missing required segments and for everything that the map does not name
- new files from data with the same names

The segments are assigned from the inner loop outwards and in the order of the map. If this finds no place, any earlier free place in
the map is used, because partners do not always keep the order. When you build a file, it has the order of the map. If the same
segment can belong to two places, use `fixed` with its qualifier in both.

If the first segment of an open loop occurs with a qualifier that the map does not have, that loop ends. An N3 after an unknown N1 is therefore not
the address of the N1 before it. The segments that follow are only assigned to places outside of the ended loop, until a mapped loop
with the same identifier starts.

A map works in both directions only if it names every value. `ignoreUnmapped` is for reading. It drops the other values without an issue.
Build writes a segment if one of its fields has a value. A segment with `fixed` values that starts a loop or is `required` is always written. Use `required` for
a segment that always occurs and has only `fixed` values. Any other segment without a value in its fields is an issue when you read a file, because the
data would not show that it was there.

## Check a file

A problem that still allows reading is an issue: a missing trailer, a wrong count, two different control numbers, a control number that
occurs twice, a wrong length in the ISA segment, or a difference from your map. **Fail on issues** is on by default and stops at the
first one. Turn it off to get a table with the number and name of the segment, the element, the reference of the transaction and a message. A problem of a whole group or interchange has no reference.

The table has up to 1,000 rows, and one more for each further transaction with a problem, so no transaction is missing.

The input is refused if a segment is not complete, has no valid identifier or is outside of its envelope. Interactive EDIFACT and segments
with binary data are refused too, because their content can look like delimiters.

Errors and issues name positions and never values. An error about a map or JSON text can contain a name that you or the author
of the JSON text chose.

## Acknowledge a file

**Create X12 Acknowledgment** and **Create CONTRL Acknowledgment** check the envelopes and accept or reject groups and transactions. Combine them with your
map like this:

1. Read the file with your map and **Fail on issues** off.
2. Collect the different values of the `Reference` column in **Issues** that are not empty. In X12 they have the form `group/transaction`.
   Problems of a whole group or interchange have no reference. The acknowledgment finds them itself.
3. Pass them as **Rejected references**.

If a number occurs twice in one group, its reference rejects both transactions. If the same reference occurs in several interchanges of one file, the
activity stops with an error. Then use **Split EDI Interchange** with `Interchange` first.

An acknowledgment has one interchange for each received one. A 997 or 999 has one group for each combination of sender, receiver and version of the received
groups. The first interchange and its first group have your **Control number**. Every further group counts up, and an interchange has the number of its first
group. CONTRL counts up once for each interchange. Reserve enough numbers if your files have several senders or interchanges.

An acknowledgment with a rejection says that the transaction has an error, and not where. Your partner needs the issues from you to correct it.

Control numbers are yours. Take each one from a place that gives every number only once, also with several robots. The activities store nothing.

## Limits

| What | Limit |
| --- | --- |
| Input of Parse, output of Build and of Split without a folder | 67,108,864 characters |
| Values in one parsed file | 10,000,000 |
| Rows of all tables of a map, or of the table `Elements` | 5,000,000 |
| One segment | 1,048,576 characters |
| Parts of one split | 100,000 |
| Header of an interchange or group in a split | 4,096 characters |
| Rows in **Issues** | 1,000, and one for each further transaction with a problem |
| Segments and loops in one map | 5,000, with 16 loops inside each other |

**Split EDI Interchange** and the acknowledgments read the input as a stream. They keep the control
numbers of an interchange in memory, and an acknowledgment also keeps the header of each transaction.

## Files from others

The content of a value is text from your partner. Do not put it into a formula, a query or a prompt without a check. The activities do not verify
who sent a file. Check signatures and the transport before you use them.

## Not included

AS2, SFTP and mailboxes, TA1, checks against a guide such as those of HIPAA, AK3, AK4, IK3, IK4, UCS and UCD with single errors, and
interactive EDIFACT.
