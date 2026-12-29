# Calculate an SLA deadline

[SlaDeadline.xaml](SlaDeadline.xaml) calculates when a request must be answered. The
office in Berlin is open Monday to Friday from 09:00 to 17:00 and answers within eight
business hours. [Create Business Calendar](../../src/Super.Calendar.Activities/Documentation/activities/CreateBusinessCalendar.md)
reads the holidays from a file. The other two steps share its calendar.

1. [Set up the local build](../README.md) of the unreleased `M.Super.Calendar.Activities`. Copy
   `SlaDeadline.xaml` and [holidays.csv](holidays.csv) into the project and call the
   workflow with **Invoke Workflow File**.
2. Import the arguments. Pass the full path of the file as `in_HolidayFile` and the time
   of the request as `in_ReceivedAt`. Bind `out_IsOpen` to a `Boolean` variable and
   `out_Deadline` to a `DateTimeOffset` variable.
3. Try each time below. Then use [holidays.ics](holidays.ics) instead. It contains the
   same holidays, so the results stay the same.

| Received at | Open | Deadline |
| --- | --- | --- |
| `New DateTime(2026, 3, 27, 15, 0, 0)` | Yes | Monday, 30 March, 15:00 `+02:00`. The clock change on the weekend adds nothing. |
| `New DateTime(2026, 12, 23, 18, 30, 0)` | No | Thursday, 24 December, 17:00 `+01:00`. The time starts at the next opening. |
| `New DateTime(2026, 12, 24, 15, 0, 0)` | Yes | Monday, 28 December, 15:00 `+01:00`. Christmas Day and the weekend do not count. |

These times have no time zone, so the calendar reads them as Berlin time. `DateTime.Now`
works on a Robot in any time zone. The files list the nationwide German holidays of 2026 and
2027. Later holidays are missing, so replace the file before 2028.
