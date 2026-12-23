## Placement

Run this activity once, before the other calendar activities. Bind **Calendar** to a
variable that they can all read. To share a calendar between workflows, return it from an
invoked workflow as an argument of type `Super.Calendar.Activities.BusinessCalendar`.

## Business hours

Write the days first and the hours after them. Separate rules with a semicolon and
intervals with a comma. A day without a rule is a day off.

| Business hours | Meaning |
| --- | --- |
| `Mon-Fri 09:00-17:00` | Monday to Friday |
| `Mon-Thu 08:00-12:00, 13:00-17:00; Fri 08:00-14:00` | A lunch break and a short Friday |
| `Sun-Thu 08:00-16:00` | The weekend is Friday and Saturday |
| `Mon-Fri 22:00-06:00` | Night shifts that end on the next day |
| `Mon-Fri` | Working days that count around the clock |

Day names are English and need at least two letters. Times use 24 hours. `24:00` can close
a day. Intervals must not overlap. A shift that crosses midnight belongs to the day it
starts on. A holiday on that day removes the whole shift.

## Holidays

All holiday inputs are optional and add up. A date in several of them counts once.

- **Holiday file** and **Holiday text** accept iCalendar text, CSV text with column names in
  the first line and the JSON of one Orchestrator calendar.
- **Holiday table** takes one date from each row. Empty rows are skipped.
- **Holiday dates** takes a collection such as `{New DateTime(2026, 12, 24)}`.

The date column is **Holiday column**, otherwise `Date` or `ExcludedDate`, otherwise the
first one. Text dates look like `2026-12-25`. Set **Date format** for others, such as
`dd.MM.yyyy`. The format needs a year with four digits and no time zone. A holiday is a date
without a time of day.

The activity fails if a source is set but empty, if a file or text contains no dates, or
if a date or iCalendar rule cannot be read. The message names the row or line and leaves
out the value. An empty table or date list is allowed. A file or text can have up to 500,000
characters, and a CSV up to 10,000 lines.

The calendar knows only the listed holidays, so [keep the list current](https://github.com/marius-bughiu/super-activities/blob/main/docs/business-calendar.md#keep-the-list-current).

## Time zone

Use an IANA ID such as `Europe/Berlin` or a Windows ID such as `W. Europe Standard Time`.
Both work on Windows and Linux. A minimal Linux image also needs the `tzdata` package.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:calendar="clr-namespace:Super.Calendar.Activities;assembly=Super.Calendar.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="calendar:BusinessCalendar" Name="officeCalendar" />
  </Sequence.Variables>
  <calendar:CreateBusinessCalendar
      TimeZone="Europe/Berlin" BusinessHours="Mon-Fri 09:00-17:00"
      HolidayFile="C:\Shared\holidays.ics" Calendar="[officeCalendar]" />
</Sequence>
```
