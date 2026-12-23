## Result

**Result** is the date at midnight. Holidays and days off are skipped.

- The start date does not count. Friday plus one business day is Monday. Saturday plus one
  business day is also Monday.
- A negative number moves back.
- Zero returns the start date, even on a holiday. Use
  [Get Next Business Day](GetNextBusinessDay.md) with **Include date** to get a business day.

The search ends with an error after 100 years, for example if holidays cover every working
day. To add hours instead of days, use [Calculate SLA Deadline](CalculateSlaDeadline.md).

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
  <calendar:AddBusinessDays Calendar="[officeCalendar]" Date="2026-12-23" Days="5" />
</Sequence>
```
