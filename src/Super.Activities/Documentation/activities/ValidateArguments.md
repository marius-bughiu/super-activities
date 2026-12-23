## Placement

Check values before the first step that changes something, for example after a
transaction has read its data. **Validate Arguments** finds arguments and
variables by name, collects every problem and then raises one exception. No
Super Initialize or project settings are required.

1. Open **Rules** and add a row for each value. Enter the name of the argument
   or variable in the first column and its rules in the second. In an expression
   editor, put the rules in quotation marks.
2. Leave **Throw on invalid** on to raise one business exception that lists the
   problems. Turn it off to continue and check **Is valid** and **Errors**.

You can check every argument and variable of the workflow that an expression in the
same place could read. Assign any other expression to a variable first. That includes
UiPath's [global variables and constants](https://docs.uipath.com/studio/standalone/latest/user-guide/managing-variables),
which belong to the project and not to the workflow. If two names differ only in case,
the exact one wins. A name in **Rules** is text, so change it there as well when you
rename an argument. Studio shows a warning for an unknown name, and the step fails when
it runs.

Use [Validate Data Table](ValidateDataTable.md) for the columns and rows of a
table. For the content of a queue item, add a JSON schema to the queue in
Orchestrator, or use **Validate JSON Schema** from `M.Super.Json.Activities`
before you add the item.

## Rules

Separate rules with semicolons, as in `required; number 0.01..1000`. The names of
the rules can have any case.

| Rule | Accepts |
| --- | --- |
| `required` | Every value except Nothing, an empty cell, text that is empty or has only spaces, and an empty secure string |
| `optional` | Every value. Use it if there is nothing else to check. |
| `text` | Text of any length |
| `integer` or `integer 1..100` | A whole number, or one in this range |
| `number` or `number 0.01..` | A number, or one in this range |
| `date` or `date 2026-01-01..2026-12-31` | A date, or one in this range |
| `boolean` | True or False |
| `length 1..50` | Text with this number of characters |
| `email` | One address such as `name@example.com` |
| `luhn` | A card or reference number with a correct Luhn check digit |
| `iban` | An IBAN with the length of its country and correct check digits |
| `regex [A-Z]{2}-[0-9]+` | Text that matches the whole pattern |

`unique` works only for the columns of a table.

Only `required` rejects a missing value. All other rules skip it. Write a range as
`1..100`, `1..`, `..100` or as one exact value. Both ends belong to it. Ranges
use a decimal point and ISO dates in every culture. A number can have up to 28
decimal places there. A last day without a time includes the whole day.

Write a semicolon inside a pattern as `\;`, for example `regex [A-Z]+\;[0-9]+`.
Every other semicolon ends the pattern, also one in square brackets. In a C#
expression, put `@` before the quotation marks to keep the backslashes.

The rules can also come from an expression, for example from a setting. Take
patterns only from a source you trust.

## How values are read

- Numbers, dates and Booleans keep their type. Text is read in the invariant
  culture unless you set **Culture**, for example to `de-DE`.
- Every culture accepts ISO dates such as `2026-12-31` and `2026-12-31T08:30`.
  Other dates follow the culture. The invariant culture reads `01/02/2026` as
  2 January. Set **Culture** if the text uses the day first. A time after the date
  can use 24 hours, as in `20:30`, or AM and PM as the culture writes them. The
  operating system supplies these two words, so they can differ between Windows and Linux.
- A number in text cannot have thousands separators. Otherwise `1,5` would become
  15 in the invariant culture.
- `integer` and `number` use the first 15 digits of a Double and the first 7 of a Single.
  A calculated 3.3000000000000003 is therefore 3.3 and fits the rule `number ..3.3`.
- The time of a date with an offset is not converted to another time zone.
- `length`, `email`, `luhn`, `iban` and `regex` need text or a number. Decimal and the
  whole-number types are read in full. Double and Single round long numbers. A Double
  can have at most 15 digits before the decimal point and a Single 7. Excel also keeps
  only 15 digits, so store card and account numbers in text cells.

## Formats

- `email` checks the form of the address and not whether the mailbox exists. It
  rejects display names, quoted names, misplaced dots, IP addresses and domains
  without a dot.
- `luhn` ignores spaces and hyphens.
- `iban` ignores spaces and accepts small letters. It knows the 89 countries in
  release 103 of the SWIFT IBAN registry (September 2026). Accounts from other
  countries are rejected, even if their banks issue similar numbers. The structure
  of the national account number is not checked.
- `regex` uses .NET syntax and can take up to one second for each value. A value
  that needs longer is reported. A slow pattern is also stopped after three seconds in
  total, plus one millisecond for each value it has checked. The rest of the column is
  then reported as well.

## Exceptions

The exception is `UiPath.Core.BusinessRuleException` from the
`UiPath.System.Activities` package of your project. The REFramework template handles
it as a business exception. It marks the transaction as failed, uses the message as the
reason and goes on with the next transaction instead of repeating this one.

A project without that package gets `Super.Activities.DataValidationException`. It
has the same message and the list in its `Errors` property. A note at the end says
that REFramework treats it as a system exception and can retry the item. By default,
Retry With Backoff and Poll Until end at once for both types.

**Is valid** and **Errors** are set before the exception is raised, so an enclosing
Try Catch can read them. Each entry has a **Field**, **Rule** and **Message**. The
exception lists the first 50 problems and **Errors** has all of them.

A mistake in **Rules** or **Culture** raises `System.ArgumentException` with every
mistake, before any value is read. It is never a business exception, because the
workflow needs the correction and not the data. Studio already shows the mistakes
in rules that are plain text.

## Sensitive values

Error messages reach the Robot and Orchestrator logs, and REFramework copies them to
the queue item. They name the field and the rule but leave out the value and the
pattern that it failed. **Include rejected values** adds the values. Numbers, dates,
Booleans, enums, GUIDs and text are printed. Text is cut after 200 characters and
stays on one line. Secure strings, credentials, collections and all other types are
named by type only.

## Minimal XAML

Replace the two names with arguments or variables of your workflow.

```xml
<super:ValidateArguments
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities">
  <super:ValidateArguments.Rules>
    <InArgument x:TypeArguments="x:String" x:Key="in_Amount">required; number 0.01..1000</InArgument>
    <InArgument x:TypeArguments="x:String" x:Key="in_Email">required; email</InArgument>
  </super:ValidateArguments.Rules>
</super:ValidateArguments>
```
