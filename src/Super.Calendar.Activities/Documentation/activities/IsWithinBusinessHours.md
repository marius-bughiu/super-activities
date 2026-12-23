## Result

**Result** is true from the opening time until right before the closing time. It is false on
holidays and days off.

A shift that crosses midnight belongs to the day it starts on. With `Mon-Fri 22:00-06:00`,
Saturday at 02:00 is still open. It is closed if Friday is a holiday, but not if Saturday is
one.

Set **Time** to `DateTime.Now` on a Robot in any time zone. A value without a time zone is
read as the time in the calendar's time zone. A time that a clock change skips means the end
of the gap. A time that occurs twice means the first one.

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
  <calendar:IsWithinBusinessHours Calendar="[officeCalendar]" Time="2026-12-24T09:30:00" />
</Sequence>
```
