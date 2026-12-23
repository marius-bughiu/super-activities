# Business days, business hours and deadlines

Install **M.Super.Calendar.Activities** in a Windows or cross-platform project.
[Create Business Calendar](../src/Super.Calendar.Activities/Documentation/activities/CreateBusinessCalendar.md)
combines a time zone, business hours and holidays. Keep its output in one variable and pass
it to the other activities. The [sample](../samples/sla-deadline) calculates the deadline of
a request this way.

The activities run offline. They need no Super Initialize and have no project settings.

| Question | Activity |
| --- | --- |
| Should this process run today? | [Is Business Day](../src/Super.Calendar.Activities/Documentation/activities/IsBusinessDay.md) |
| Which date is five business days later? | [Add Business Days](../src/Super.Calendar.Activities/Documentation/activities/AddBusinessDays.md) |
| How many business days lie between two dates? | [Count Business Days](../src/Super.Calendar.Activities/Documentation/activities/CountBusinessDays.md) |
| What is the first business day of a month? | [Get Next Business Day](../src/Super.Calendar.Activities/Documentation/activities/GetNextBusinessDay.md) |
| Is the office open now? | [Is Within Business Hours](../src/Super.Calendar.Activities/Documentation/activities/IsWithinBusinessHours.md) |
| When are eight business hours over? | [Calculate SLA Deadline](../src/Super.Calendar.Activities/Documentation/activities/CalculateSlaDeadline.md) |
| When does this schedule run next? | [Get Next Cron Occurrence](../src/Super.Calendar.Activities/Documentation/activities/GetNextCronOccurrence.md) |

## Business hours

Write them as text, such as `Mon-Thu 08:00-12:00, 13:00-17:00; Fri 08:00-14:00`. Days
without business hours are days off. For a weekend on Friday and Saturday, write
`Sun-Thu 08:00-16:00`.

A shift can cross midnight, such as `Mon-Fri 22:00-06:00`. It belongs to the day it starts
on. If Friday is a holiday, the shift from Friday to Saturday does not take place. A holiday
on Saturday does not shorten it.

## Dates

In these examples, Friday, 25 December 2026 is a holiday and the business is open from
Monday to Friday.

| Step | Result | Rule |
| --- | --- | --- |
| Add 1 to Thursday, 24 December | Monday, 28 December | The start date does not count. |
| Add 1 to Friday, 25 December | Monday, 28 December | The start can be a holiday. |
| Add 0 to Friday, 25 December | Friday, 25 December | Zero changes nothing, even on a holiday. |
| Add -1 to Monday, 28 December | Thursday, 24 December | A negative number moves back. |
| Count from 24 to 28 December | 1 | The end date counts and the start date does not. |
| Next business day after 24 December | Monday, 28 December | The result lies after the date. |
| The same with **Include date** | Thursday, 24 December | A business day stays the same. |

Counting always undoes adding. Excel's `NETWORKDAYS` also counts the start date.

## Time zones

The calendar's time zone decides, never the one of the Robot. Set an IANA ID such as
`Europe/Berlin` or a Windows ID such as `W. Europe Standard Time`. Both work on Windows and
Linux, also with [invariant globalization](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/globalization#invariant-mode).
A minimal Linux image also needs the `tzdata` package. Ubuntu 24.04 moved old names such as
`Asia/Calcutta` to [another package](https://bugs.launchpad.net/ubuntu/+source/tzdata/+bug/2058249),
so use the current name, `Asia/Kolkata`.

| Value | Meaning |
| --- | --- |
| `DateTime.Now`, `DateTime.UtcNow` | This moment, converted to the calendar's time zone |
| `New DateTime(2026, 12, 24, 15, 0, 0)`, an Excel cell or a text without a time zone | 15:00 on a clock in the calendar's time zone |
| `DateTime.Today` | For the date activities, the date on the Robot's clock |
| A UTC value at midnight, such as `DateTime.UtcNow.Date` | 00:00 UTC, which is still the day before in New York |
| A `DateTimeOffset` | Pass its `UtcDateTime`. |

Results of **Calculate SLA Deadline** and **Get Next Cron Occurrence** are `DateTimeOffset`
values. Use `LocalDateTime` for the clock of the Robot and `DateTime` for the clock of the
business. To pass a result to another calendar activity, use `UtcDateTime`. A `LocalDateTime`
at midnight would count as a date, like `DateTime.Today`.

Some services write a plain date as midnight UTC, such as `2026-12-25T00:00:00Z` in JSON. If a
UTC value means a date, pass `DateTime.SpecifyKind(value, DateTimeKind.Unspecified)`. Holidays
need no such step, because a holiday is always a date.

The operating system supplies the rules of each time zone. Keep it up to date. If a country
changes its rules, two Robots with different updates calculate different times. CI expects
the same fixed results on Windows and Linux for Berlin, New York, Kolkata, Lord Howe Island
and UTC in 2026.

## Deadlines and clock changes

Only business hours use up the duration. A start outside of them, or exactly at closing
time, waits for the next opening. A duration that ends exactly at closing time returns that
closing time. A duration of zero returns the start, or the next opening if the business is
closed.

| Clock change | Rule |
| --- | --- |
| A shift crosses the change | Hours count as they pass. A night shift from 22:00 to 06:00 has seven hours in spring and nine in autumn. |
| A time is skipped | It means the end of the gap, such as 03:00 instead of 02:30. |
| A time occurs twice | An opening or a start means the first one. A closing means the second one, so no business time is lost. |
| A cron expression names a skipped time | It runs once at the end of the gap. |
| A cron expression names a time that occurs twice | It runs the first time. An interval such as `*/30` runs both times. |

With `Mon-Fri 09:00-17:00` in Berlin, eight hours from Friday 15:00 end on Monday 15:00. This
is also true if the clocks change on that weekend, because the office is closed then.

## Holidays

All sources of **Create Business Calendar** add up, and each date counts once. The calendar
takes the dates as they are. Some lists contain the day off, such as Monday, 28 December for
a holiday on Saturday. Others contain the actual date. Check which one you need.

Unclear input fails the activity, because a missing holiday gives a wrong deadline. The
error names the row or line, but not the value.

### Files, tables and text

A CSV file or table needs one date per row. The column is **Holiday column**, otherwise
`Date` or `ExcludedDate`, otherwise the first one. The first line of a CSV file contains the
column names. Fields are separated by commas, semicolons or tabs.

Dates look like `2026-12-25` unless you set **Date format**, such as `dd.MM.yyyy`. The format
needs a year with four digits, because [.NET 6 reads `30` as 1930 and .NET 8 as 2030](https://learn.microsoft.com/en-us/dotnet/core/compatibility/globalization/8.0/twodigityearmax-default).
It cannot contain a time zone, because that would move the date on some Robots.

An iCalendar (`.ics`) file can contain whole-day events of one or more days, yearly events
and exceptions to them. Events with a time of day and other repetitions are an error. So are
an event with two start dates, an exception without a `UID` and two exceptions for the same
day of one event. Yearly events without an end repeat until 2100.

A file or text can have up to 500,000 characters, and a CSV up to 10,000 lines.

### A web address

The package does not download anything. Let UiPath's
[HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request) do
it. It handles the proxy, certificates, authentication and retries.

1. Request the address and store the **Response content**, for example as `response`.
2. Continue only if `response.StatusCode` is 200. By default an HTTP error does not fail the
   activity, because **Continue on error** is on.
3. Set **Holiday text** to `response.TextContent`.

Prefer official lists. The package reads the ones for
[England and Wales](https://www.gov.uk/bank-holidays/england-and-wales.ics),
[metropolitan France](https://etalab.github.io/jours-feries-france-data/ics/jours_feries_metropole.ics)
and [US federal offices](https://www.opm.gov/policy-data-oversight/pay-leave/federal-holidays/holidays.ics).
Look into other calendars before you use them. Google's calendar of German holidays, for
example, also contains Valentine's Day, Halloween and holidays of single states. Every date
in the file becomes a holiday.

### An Orchestrator calendar

Reuse the non-working days that already restrict your triggers. Use
[Orchestrator HTTP Request](https://docs.uipath.com/activities/other/latest/workflow/orchestrator-http-request),
which signs in as the Robot.

1. Find the ID of the calendar once. Request `/odata/Calendars` and note the `Id`. This list
   leaves the dates out.
2. In the workflow, request `/odata/Calendars(1461)` with your ID.
3. Set **Holiday text** to **JSON Response**.

Orchestrator writes each date as midnight UTC, such as `2026-12-25T00:00:00Z`. The calendar
reads it as 25 December in every time zone. The CSV file for
[uploading non-working days](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-non-working-days)
to Orchestrator also works as **Holiday file**.

The request and its answer follow the [API documentation](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/calendars-requests).
It names no permission. UiPath's [command-line tool](https://github.com/UiPath-Services/UiPathOrch/blob/master/docs/help/en-US/Get-OrchCalendarDate.md)
lists the scopes `OR.Settings` or `OR.Settings.Read`. Try the request with the account of
your Robot. This is [not verified](robot-compatibility.md#verify-the-business-calendar-on-a-licensed-test-robot) on a live tenant.

### Calculated public holidays

The package does not calculate public holidays. If no official list exists, install the
[PublicHoliday](https://www.nuget.org/packages/PublicHoliday) library in the project and pass
its dates to **Holiday dates**. This expression works with version 4.2.0.

```vb
New PublicHoliday.FrancePublicHoliday().PublicHolidays(2027)
```

Compare its dates with an official source and add every year that you need. A new law
requires a new version of the library. [Known problems](#design-decisions) are the reason why
the package does not include it.

### Keep the list current

The calendar knows only the dates it gets. Every other working day is a business day. This
condition is true if the current year has fewer than nine holidays. From October on, it checks
the next year.

```vb
officeCalendar.Holidays.Where(Function(holiday) holiday.Year = DateTime.Now.AddMonths(3).Year).Count() < 9
```

Replace 9 with the number of holidays that every complete year of your list has at least. Do
not check the last date of the list instead. In an iCalendar file, one yearly event without an
end reaches until 2100, while Easter Monday and other movable holidays can stop years earlier.

## Cron expressions

Standard cron has five fields. Orchestrator triggers have
[six or seven](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/using-cron-expressions)
and count the days of the week differently.

| Orchestrator | Here |
| --- | --- |
| `0 30 8 ? * 2-6` | `0 30 8 ? * MON-FRI`. Orchestrator counts from Sunday as 1 and standard cron from Monday as 1, so numbers are refused in expressions with six fields. |
| `0 0 9 1 * ? 2027` | `0 0 9 1 * ?`. A year is refused. |

**Business days only** skips a match on a holiday. It does not move the match to the next
business day. For the first business day of a month, use **Get Next Business Day** instead.

## Expressions and code

The [calendar object](../src/Super.Calendar.Activities/BusinessCalendar.cs) and the
[holiday reader](../src/Super.Calendar.Activities/HolidayReader.cs) also work without the
activities, for example in a coded workflow or a unit test.

```csharp
using Super.Calendar.Activities;

var holidays = HolidayReader.ReadFile("holidays.csv");
var calendar = new BusinessCalendar("Europe/Berlin", "Mon-Fri 09:00-17:00", holidays);
DateTimeOffset deadline = calendar.CalculateDeadline(DateTime.Now, TimeSpan.FromHours(8));
```

A calendar never changes, so parallel branches can share one. It is saved with the variables
of a persisted workflow. Every search ends after 100 years with an error, for example if
holidays cover each working day.

## Design decisions

**One calendar variable instead of project settings.** Project settings, the shared HTTP
profile and the Robot's Orchestrator token all come from `M.Super.Extensions`. That package
brings two more libraries and the event framework. A package that only calculates should not
need them. A variable also shows which calendar a step uses, and one process can have
several. The price is one more step at the start of a workflow.

**Two small libraries.** Both are under the MIT license and have no dependencies.

- [Cronos 0.13.0](https://www.nuget.org/packages/Cronos/0.13.0) reads cron expressions and
  handles clock changes. The package refuses expressions above 256 characters, because a
  [very long list](https://github.com/HangfireIO/Cronos/issues/99) ends the process.
- [TimeZoneConverter 8.0.1](https://www.nuget.org/packages/TimeZoneConverter/8.0.1)
  translates Windows and IANA IDs. .NET cannot do that with invariant globalization. On a
  system without the old IANA names it also misses IDs such as `India Standard Time`.

**A small iCalendar reader.** Holidays need only whole days and yearly rules. Everything
else is an error with a line number. [Ical.Net 5.2.4](https://www.nuget.org/packages/Ical.Net/5.2.4)
and its dependency NodaTime would add about 760 KB. In a comparison on 23 December 2026, both
gave the same dates for 11 public calendars and for 5,826 of 5,836 random yearly rules. In
the other ten, Ical.Net left out the last dates before `UNTIL`.

**No calculated holidays.** [PublicHoliday 4.2.0](https://www.nuget.org/packages/PublicHoliday/4.2.0)
has a suitable license and is maintained. With invariant globalization it fails for every
country we tried. On .NET 6 it leaves out the Ramadan and Sacrifice feasts in Turkey, but
not on .NET 8. The same workflow could calculate different deadlines on two Robots without
an error. Nager.Date is not an option because its package
[requires a license key](https://github.com/nager/Nager.Date#readme).
