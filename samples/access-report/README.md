# Report what three processes used

The files are synthetic. [events.jsonl](events.jsonl) holds 119 security events of three processes from January to
March 2026. [grants.json](grants.json) holds the folders, robot accounts and assets of an invented tenant, and
[mapping.json](mapping.json) says which robot account runs under which user name.

After the [Release build](../../CONTRIBUTING.md#build-and-test), run this from the repository root.

```sh
dotnet run --project src/Super.Cli -c Release --no-build -- access usage-report samples/access-report/events.jsonl \
  --grants samples/access-report/grants.json --mapping samples/access-report/mapping.json \
  --as-of 2026-03-31 --output artifacts/access-report
```

The command exits with 1, because it finds access that no event used. The new folder has the same bytes as
[expected](expected):

- `invoice-robot` never worked in `Finance/Archive` or `Orders`, and it never read `OldPortal`.
- `order-robot` can read `OrderDatabase`, but no event shows that it did.
- `legacy-robot` has no event at all. Its processes may not use Super.
- `MonthlyReport` has events on 3 of 90 days. With `--days 30` its other runs would be missing.

[UsageReportTests](../../tests/Super.Cli.Tests/Access/UsageReportTests.cs) runs the command, compares every file and
checks the events, the grants and the inventory against their schemas. See the [guide](../../docs/access-report.md).
