# M.Super.Calendar.Activities

## Initial release

- **Create Business Calendar** combines a time zone, business hours and holidays in one
  variable for all other calendar activities. Business hours can have breaks, differ by day
  and cross midnight.
- Holidays come from iCalendar and CSV files, downloaded text, tables, date lists and
  Orchestrator calendars. Unclear input is an error, so no holiday gets lost silently.
- **Is Business Day**, **Add Business Days**, **Count Business Days** and **Get Next
  Business Day** calculate with dates.
- **Is Within Business Hours** and **Calculate SLA Deadline** calculate with business time
  and handle clock changes.
- **Get Next Cron Occurrence** finds the next match in the calendar's time zone and can skip
  holidays and days off.
- Time zones can be IANA or Windows IDs on Windows and Linux, also with invariant
  globalization.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Calendar.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
