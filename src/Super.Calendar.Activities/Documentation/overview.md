Use one business calendar for all date and deadline steps of a workflow. **Create
Business Calendar** combines the time zone, the business hours and the holidays. Keep its
output in a variable of type `Super.Calendar.Activities.BusinessCalendar` and pass it to the
other activities. The calendar never changes after it was created.

The package makes no network calls. It needs no Super Initialize and has no project
settings. It works in Windows and cross-platform projects. Studio's designer and a licensed
Robot are not verified yet.

## Dates and times

`DateTime.Now`, `DateTime.UtcNow` and every other UTC value name a moment. The calendar
converts them to its own time zone. A value without a time zone, such as
`New DateTime(2026, 12, 24, 15, 0, 0)` or an Excel cell, is read as the time on a clock in the
calendar's time zone. For a `DateTimeOffset` variable, pass its `UtcDateTime`.

For the date activities, `DateTime.Today` means the date on the Robot's clock. Use
`DateTime.Now` if the Robot runs in another time zone than the business.

Date results are at midnight and have no time zone. Time results are `DateTimeOffset`
values with the offset of the calendar's time zone. Do not pass their `LocalDateTime` to
another calendar activity. If it is at midnight, it counts as a date like `DateTime.Today`.

## Expressions

The calendar has the same functions as the activities. Use them where an extra step would
only add noise. For example, the condition of an If can be
`officeCalendar.IsBusinessDay(DateTime.Now)`.

The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/business-calendar.md)
explains business hours, holiday sources, clock changes and cron expressions.
