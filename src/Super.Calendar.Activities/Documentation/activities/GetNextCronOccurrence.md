## Cron expression

Write five fields for minute, hour, day of the month, month and day of the week. A sixth
field at the front holds the seconds. Name the days, such as `MON-FRI`.

| Expression | Meaning |
| --- | --- |
| `0 9 * * MON-FRI` | 09:00 from Monday to Friday |
| `*/15 8-17 * * *` | Every 15 minutes from 08:00 to 17:45 |
| `0 18 L * *` | 18:00 on the last day of the month |
| `0 9 * * MON#1` | 09:00 on the first Monday of the month |
| `0 30 8 ? * MON-FRI` | 08:30:00 with a field for seconds |

If both day fields are set, a day must match both. The random value `H` is not supported.

Expressions from an Orchestrator trigger have six fields and sometimes a year. Remove the
year. Orchestrator numbers the days from Sunday as 1, and standard cron does not. The
activity therefore accepts only day names in a six-field expression.

## Result

**Result** is always later than **After**. Pass `Result.UtcDateTime` to other calendar
activities. To list several times, use it as the next **After**.

**Business days only** skips matches on holidays and days off. It does not move them to
another day. The business hours do not matter.

A time that a clock change skips runs at the end of the gap. A time that occurs twice runs
the first time. An interval such as `*/30` runs both times.

The activity fails if no match exists within 100 years, for example for 30 February.

## Minimal XAML

Use the variable from [Create Business Calendar](CreateBusinessCalendar.md) instead of
declaring a new one.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:calendar="clr-namespace:Super.Calendar.Activities;assembly=Super.Calendar.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="calendar:BusinessCalendar" Name="officeCalendar" />
  </Sequence.Variables>
  <calendar:GetNextCronOccurrence Calendar="[officeCalendar]"
      Expression="0 9 * * MON-FRI" After="2026-12-24T09:00:00" BusinessDaysOnly="True" />
</Sequence>
```
