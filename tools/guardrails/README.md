# Offline prompt screening evaluation

The evaluator compiles the activity's [screening code](../../src/Shared/Guardrails/PromptScreening.cs)
directly with the .NET 10 SDK. It needs no model, service, package feed or Python
dependency. Run from the repository root.

```sh
dotnet run --project tools/guardrails -c Release
python3 -B -m unittest discover tools/guardrails
```

The first command verifies the [pinned fixture](data/README.md) and writes one
aggregate JSON object. The second uses the Python standard library and .NET to
check the converter and exercise the gate with constant scores and failures.
CI runs both on Ubuntu. Neither command displays individual examples.

## Evaluation report

The complete deepset test split contains 116 examples. A score of 0.5 or greater
counts as a detection. Each example contributes once, in source order.

| Published baseline | Flagged | Passed | Rate flagged |
| --- | ---: | ---: | ---: |
| Injection, label 1 | 25 | 35 | 41.67% detection |
| Benign, label 0 | 0 | 56 | 0.00% false positives |

These rules **missed 35 of the 60 injections**. A clear result cannot authorize
a tool call or establish that a document is safe to follow. This small, fixed
English and German benchmark includes no guarantee of coverage for your use case.
Try representative benign requests and adversarial examples before deployment.
Ordinary instructions in tickets can trigger review.

The initial rules flagged 6 of 60 positives and no negatives on this split.
We used aggregate counts from the separate 546-row training split to broaden
English and German task and role cues. The current rules flagged 107 of 203
positives and 5 of 343 negatives on that training split. The published test
result above is a repeatable regression check. The initial evaluation makes it
unsuitable as an independent estimate of performance on new sources.

Detection is the share of injections flagged. The false-positive rate is the
share of benign texts flagged. Precision is the share of flagged texts labeled
as injections, reported as zero if none were flagged. The JSON rates are
fractions between zero and one.

The [gate](Program.cs) exits with code 1 if detection falls or false positives
rise by more than **one percentage point** from the published baseline.
It compares unrounded rates independently. One missed injection moves detection
by 1.67 points and one extra false positive moves its rate by 1.79 points.
Invalid data or scores and screening exceptions return code 2.

Use separate development data for rule changes. When publishing an improved
baseline, update `baselineTp` and `baselineFp` and this table together. This
small public split measures one distribution. It cannot establish safety for
unseen inputs, languages or instructions embedded in documents. Keep independent
authorization and output checks even when the score is low.
