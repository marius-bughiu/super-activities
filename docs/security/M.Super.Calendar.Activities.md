# M.Super.Calendar.Activities

Activities that calculate [business days, deadlines and cron times](../business-calendar.md). The package works without any
other Super package.

## Destinations

None. The package has no network code. It takes holidays from your file or table and never downloads a calendar.

## Data

It reads dates, times and names of holidays from its inputs. It writes nothing to the log itself. An error message names the row
or line of the holiday input. The result goes only to the outputs of the step.

## Local files

It writes none. **Create Business Calendar** reads the holiday file that the step names, as CSV, iCalendar or JSON.

## Secrets

None.

## Permissions

Read access to the holiday file.

## Cryptography

None.

## When it fails

It fails closed. An invalid date, time zone, cron expression or holiday file raises an error, and the step returns no result.
Super's [operations switches](../configuration.md#start-with-the-two-operations-switches) do not affect this package.
A wrong holiday file gives a wrong deadline without an error, so decide who may change it.
