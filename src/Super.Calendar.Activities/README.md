![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Calendar.Activities

Count business days, check opening hours, calculate SLA deadlines and find the next cron
time in UiPath workflows. One calendar holds the time zone, the business hours and the
holidays. All other activities use it. The package makes no network calls and needs no
Super Initialize or project settings.

## Calculate a deadline

1. Install the package in a Windows or cross-platform project and add **Create Business
   Calendar**. Set **Time zone** to `Europe/Berlin` and **Business hours** to
   `Mon-Fri 09:00-17:00`.
2. Set **Holiday file** to the full path of an iCalendar (`.ics`) or CSV file. You can also
   use a table, downloaded text or a list of dates. Holidays from all sources add up.
3. Create a variable for the **Calendar** output, such as `officeCalendar`.
4. Add **Calculate SLA Deadline** with this calendar. Set **Start** to `DateTime.Now` and
   **Duration** to `TimeSpan.FromHours(8)`. Eight business hours from Friday 15:00 end on
   Monday 15:00, also if the clocks change on that weekend.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/sla-deadline)
contains this workflow with both kinds of holiday files.

## Activities

| Activity | Result |
| --- | --- |
| Create Business Calendar | The calendar for the other activities |
| Is Business Day | True on a working day that is not a holiday |
| Add Business Days | A date some business days later or earlier |
| Count Business Days | The business days after one date up to another |
| Get Next Business Day | The next business day, or the date itself if you allow it |
| Is Within Business Hours | True while the business is open |
| Calculate SLA Deadline | The time when an amount of business time is used up |
| Get Next Cron Occurrence | The next match of a cron expression in the calendar's time zone |

Expressions can use the calendar directly. For example, the condition of an If can be
`officeCalendar.IsBusinessDay(DateTime.Now)`.

## Rules worth knowing

- The start date never counts. Adding one business day to a Monday gives Tuesday.
- `DateTime.Now` is converted to the calendar's time zone. A value without a time zone, such
  as an Excel cell, is read as the time in that zone.
- Time zones can be IANA or Windows IDs on Windows and Linux.
- Unclear holidays, such as an unreadable row, are an error. A holiday that is silently
  missing would give a wrong deadline.

The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/business-calendar.md)
explains business hours, holiday sources, clock changes and cron expressions. It also shows
how to use an Orchestrator calendar or calculated public holidays.

The automated tests run in the workflow engine on Windows and Linux. Studio's designer and a
licensed Robot are [not verified yet](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#verify-the-business-calendar-on-a-licensed-test-robot).

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Calendar.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
