# M.Super.Activities

**Retry With Backoff** repeats the steps inside it after an error, and **Poll Until** repeats them until a condition is true.
**Validate Arguments** and **Validate Data Table** check values. **Render Template** and **Render Template File** build text
from a template and data, and **Validate Template** checks a template. The package works without any other Super package.

## Destinations

None. The package has no network code.

## Data

- For each retry **Retry With Backoff** writes a warning to the Robot log with the attempt, the reason, the strategy and the wait.
- It offers the same details to monitoring tools in the job process, through an `ActivitySource` and a `Meter`
  named `Super.Activities`. They leave the process only if such a tool listens and sends them.

Neither contains argument values or exception messages.

The validation activities return the field, the row and the rule of each problem. The rejected value is part of it only if the
author turns that on. The same applies to the last value in the error of **Poll Until**. The Robot logs the message of an
exception that nobody handles.

The template activities read only simple values, lists, dictionaries, JSON objects, data rows and data tables. A template cannot read
other objects or call methods. Values are encoded for HTML unless the author writes a raw tag or turns that off. An error
contains names from the template but no values. Someone who can change a template decides which of the values in **Data** the
result shows.

## Local files

The package writes no file. **Render Template File** and **Validate Template** read UTF-8 files in the project folder. They refuse
a path that leads out of it and any symbolic link or junction below it.

## Secrets

None.

## Permissions

None beyond those of the job.

## Cryptography

None.

## When it fails

When the attempts or the time run out, the workflow gets the last error of the inner steps. With **Continue On Error** the
activity returns this error in **Last Exception** instead, and the workflow must check it.

The template activities raise an error for a mistake in the template, an unknown name, or a template or result above a fixed
limit. They return no partial text.

**Poll Until** and the validation activities raise an error too, or return the result if the author prefers that. Super's
[operations switches](../configuration.md#start-with-the-two-operations-switches) do not affect this package.
