## Result

**Result** is the time when **Duration** is used up. Only business hours count. With
`Mon-Fri 09:00-17:00`, eight hours from Friday 15:00 end on Monday 15:00.

| Case | Result |
| --- | --- |
| The start lies outside the business hours, or exactly at closing time | The time starts at the next opening. |
| The duration ends exactly at closing time | That closing time, not the next opening |
| The duration is zero | The start, or the next opening if the start lies outside the business hours |
| The duration is negative | An error |

Hours are measured as they pass. A night shift from 22:00 to 06:00 has seven hours when the
clocks go forward and nine when they go back.

Set **Start** to `DateTime.Now` on a Robot in any time zone. A value without a time zone is
read as the time in the calendar's time zone.

**Result** is a `DateTimeOffset`. Use `Result.LocalDateTime` for the clock of the Robot and
`Result.DateTime` for the clock of the business. Pass `Result.UtcDateTime` to other calendar
activities, such as [Add Business Days](AddBusinessDays.md).

The search ends with an error after 100 years, for example if holidays cover every working
day.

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
  <calendar:CalculateSlaDeadline Calendar="[officeCalendar]"
      Start="2026-03-27T15:00:00" Duration="08:00:00" />
</Sequence>
```
