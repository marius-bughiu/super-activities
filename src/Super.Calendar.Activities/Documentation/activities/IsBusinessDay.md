## Result

**Result** is true if the calendar has business hours on this weekday and the date is not a
holiday. The time of day does not matter.

Set **Date** to `DateTime.Now` for the current date in the calendar's time zone.
`DateTime.Today` is the date of the Robot, which can differ. Use
[Is Within Business Hours](IsWithinBusinessHours.md) to check the time as well.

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
  <calendar:IsBusinessDay Calendar="[officeCalendar]" Date="2026-12-24" />
</Sequence>
```
