## Result

**Result** is the first business day after the date, at midnight. Turn on **Include date**
to keep a date that is a business day already. That moves a due date off a holiday or
weekend and leaves all others alone.

To find the first business day of a month, turn on **Include date** and start from the first
day of the month.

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
  <calendar:GetNextBusinessDay Calendar="[officeCalendar]" Date="2026-12-24" />
</Sequence>
```
