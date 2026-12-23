## Result

The start date does not count. The end date counts if it is a business day. From Monday to
Friday of the same week the result is 4. Adding business days and counting them gives the
same number again.

Excel's `NETWORKDAYS` counts both dates. Set **Start date** one day earlier to get that
number.

The result is negative if the end date lies before the start date. The start date does not
count in this direction either.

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
  <calendar:CountBusinessDays Calendar="[officeCalendar]"
      StartDate="2026-12-23" EndDate="2026-12-31" />
</Sequence>
```
