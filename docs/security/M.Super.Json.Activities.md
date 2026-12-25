# M.Super.Json.Activities

Activities that [query, change, compare and validate JSON](../json-activities.md) inside the job. The package works without any
other Super package.

## Destinations

None. A schema can refer only to itself and to the five standard schemas in the package. The activity never
downloads a schema or opens one from a file.

## Data

The activities read JSON from their inputs and return the result to the workflow. **Validate JSON Schema** names fields, rules and
expected types or limits. It leaves out the values, patterns and lists of allowed values. **Compare JSON** returns the values that
differ. Field names can also be sensitive, so keep both results out of public logs.

If you turn on argument capture in another Super package, the JSON is captured like the inputs of any other
activity. To keep them out, start the display name of the step with `Private:`. See the
[exclusion rules](../telemetry-capture.md#where-filtering-takes-place).

## Local files

**Read JSON Lines** reads the file that the step names, and **Write JSON Lines** writes one. A failed step keeps the previous
content. The file is readable by everyone who can read the folder. See
[output of a workflow](local-artifacts.md#output-of-a-workflow). The other activities use no files.

## Secrets

None.

## Permissions

None beyond those of the job, and access to the file of a JSON Lines step.

## Cryptography

None in Super's code. The [inventory](cryptography.md#outside-the-table) lists what the JSON libraries can use.

## When it fails

It fails closed. Text that is not JSON, or is deeper than 64 levels, counts as a violation. An invalid schema, or a pattern
that takes longer than 250 ms, raises an error. The author chooses whether violations raise a business exception or appear
only in the output.
