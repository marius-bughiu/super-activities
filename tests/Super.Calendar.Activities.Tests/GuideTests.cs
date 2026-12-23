using System.Activities;
using System.Security;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Super.Activities.Tests;
using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class GuideTests
{
    // The condition that the guide recommends for noticing an outdated list.
    private static readonly Lazy<Activity> Outdated = new(() =>
    {
        string condition = Regex.Match(WorkflowFile.Read("Guide/business-calendar.md"),
            "### Keep the list current.*?```vb\\s+(.*?)\\s+```", RegexOptions.Singleline).Groups[1].Value;
        return WorkflowFile.Compile(XDocument.Parse($"""
            <Activity x:Class="Outdated"
                xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib"
                xmlns:calendar="clr-namespace:Super.Calendar.Activities;assembly=Super.Calendar.Activities">
              <x:Members>
                <x:Property Name="officeCalendar" Type="InArgument(calendar:BusinessCalendar)" />
                <x:Property Name="result" Type="OutArgument(x:Boolean)" />
              </x:Members>
              <TextExpression.NamespacesForImplementation>
                <sco:Collection x:TypeArguments="x:String">
                  <x:String>System</x:String>
                  <x:String>System.Linq</x:String>
                </sco:Collection>
              </TextExpression.NamespacesForImplementation>
              <TextExpression.ReferencesForImplementation>
                <sco:Collection x:TypeArguments="AssemblyReference">
                  <AssemblyReference>System.Private.CoreLib</AssemblyReference>
                  <AssemblyReference>System.Runtime</AssemblyReference>
                  <AssemblyReference>System.Linq</AssemblyReference>
                  <AssemblyReference>System.Activities</AssemblyReference>
                  <AssemblyReference>Super.Calendar.Activities</AssemblyReference>
                </sco:Collection>
              </TextExpression.ReferencesForImplementation>
              <Assign x:TypeArguments="x:Boolean" To="[result]" Value="[{SecurityElement.Escape(condition)}]" />
            </Activity>
            """));
    });

    // Yearly events without an end reach until 2100. They must not hide that the movable holidays are missing.
    [Fact]
    public void TheRecommendedCheckNoticesMissingHolidays()
    {
        int year = DateTime.Now.AddMonths(3).Year;
        string yearly = string.Concat(Enumerable.Range(1, 8).Select(day =>
            $"BEGIN:VEVENT\nDTSTART:{year - 1}010{day}\nRRULE:FREQ=YEARLY\nEND:VEVENT\n"));
        Assert.False(IsOutdated(ReadIcs($"{yearly}BEGIN:VEVENT\nDTSTART:{year}0401\nEND:VEVENT\n")));
        Assert.True(IsOutdated(ReadIcs($"{yearly}BEGIN:VEVENT\nDTSTART:{year - 1}0401\nEND:VEVENT\n")));
        Assert.True(IsOutdated([])); // A list without any holiday.
    }

    private static DateTime[] ReadIcs(string events) => HolidayReader.ReadText($"BEGIN:VCALENDAR\n{events}END:VCALENDAR\n");

    private static bool IsOutdated(DateTime[] holidays) => (bool)WorkflowInvoker.Invoke(Outdated.Value, new Dictionary<string, object>
    {
        ["officeCalendar"] = new BusinessCalendar("Europe/Berlin", "Mon-Fri 09:00-17:00", holidays)
    }, TimeSpan.FromSeconds(30))["result"];
}
