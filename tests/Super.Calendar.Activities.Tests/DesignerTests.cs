using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Calendar.Activities.ViewModels;
using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class DesignerTests
{
    private static readonly Field Calendar = new("Calendar", "Calendar", Input<BusinessCalendar>("calendar"), Required: true);

    [Fact]
    public Task CreateBindsTheHoursAndEveryHolidaySource() =>
        Verify<CreateBusinessCalendarViewModel>(new CreateBusinessCalendar(), "Create Business Calendar",
            new("TimeZone", "Time zone", Input<string>("zone"), Required: true),
            new("BusinessHours", "Business hours", Input<string>("hours"), Required: true),
            new("HolidayFile", "Holiday file", Input<string>("file")),
            new("HolidayTable", "Holiday table", Input<DataTable>("table")),
            new("HolidayText", "Holiday text", Input<string>("text"), Principal: false),
            new("HolidayDates", "Holiday dates", Input<IEnumerable<DateTime>>("dates"), Principal: false),
            new("HolidayColumn", "Holiday column", Input<string>("column"), Principal: false),
            new("DateFormat", "Date format", Input<string>("format"), Principal: false),
            new("Calendar", "Calendar", Output<BusinessCalendar>("calendar")));

    [Fact]
    public async Task TheDateActivitiesBindTheCalendarDatesAndResult()
    {
        await Verify<IsBusinessDayViewModel>(new IsBusinessDay(), "Is Business Day", Calendar,
            new("Date", "Date", Input<DateTime>("date"), Required: true),
            new("Result", "Result", Output<bool>("result")));
        await Verify<AddBusinessDaysViewModel>(new AddBusinessDays(), "Add Business Days", Calendar,
            new("Date", "Date", Input<DateTime>("date"), Required: true),
            new("Days", "Days", Input<int>("days"), Required: true),
            new("Result", "Result", Output<DateTime>("result")));
        await Verify<CountBusinessDaysViewModel>(new CountBusinessDays(), "Count Business Days", Calendar,
            new("StartDate", "Start date", Input<DateTime>("start"), Required: true),
            new("EndDate", "End date", Input<DateTime>("end"), Required: true),
            new("Result", "Result", Output<int>("result")));
        await Verify<GetNextBusinessDayViewModel>(new GetNextBusinessDay(), "Get Next Business Day", Calendar,
            new("Date", "Date", Input<DateTime>("date"), Required: true),
            new("IncludeDate", "Include date", Input<bool>("include")),
            new("Result", "Result", Output<DateTime>("result")));
    }

    [Fact]
    public async Task TheTimeActivitiesBindTheCalendarTimesAndResult()
    {
        await Verify<IsWithinBusinessHoursViewModel>(new IsWithinBusinessHours(), "Is Within Business Hours", Calendar,
            new("Time", "Time", Input<DateTime>("time"), Required: true),
            new("Result", "Result", Output<bool>("result")));
        await Verify<CalculateSlaDeadlineViewModel>(new CalculateSlaDeadline(), "Calculate SLA Deadline", Calendar,
            new("Start", "Start", Input<DateTime>("start"), Required: true),
            new("Duration", "Duration", Input<TimeSpan>("duration"), Required: true),
            new("Result", "Result", Output<DateTimeOffset>("result")));
        await Verify<GetNextCronOccurrenceViewModel>(new GetNextCronOccurrence(), "Get Next Cron Occurrence", Calendar,
            new("Expression", "Cron expression", Input<string>("cron"), Required: true),
            new("After", "After", Input<DateTime>("after"), Required: true),
            new("BusinessDaysOnly", "Business days only", Input<bool>("only")),
            new("Result", "Result", Output<DateTimeOffset>("result")));
    }

    private sealed record Field(string Name, string Label, Argument Binding, bool Principal = true, bool Required = false);

    private static InArgument<T> Input<T>(string name) => new(new Variable<T>(name));
    private static OutArgument<T> Output<T>(string name) => new(new Variable<T>(name));

    private static async Task Verify<TModel>(Activity activity, string title, params Field[] fields)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Calendar.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            item => item.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("Calendar", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()?.Description, entry.GetProperty("DescriptionKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Assert.Equal(fields.Select(field => field.Name).Order(), properties.Select(property => property.Name).Order());
        foreach (var field in fields)
        {
            var property = type.GetProperty(field.Name)!;
            Assert.Equal(field.Binding.GetType(), property.PropertyType);
            property.SetValue(activity, field.Binding);
        }

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        await model.InitializeAsync([.. properties.Select(property => new DisplayPropertyValue
        {
            Name = property.Name, Value = property.GetValue(activity), IsVisible = true
        })]);
        var controls = await model.GetBrowsablePropertiesAsync();
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var property = type.GetProperty(field.Name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model));
            var control = Assert.Single(controls, item => item.Name == field.Name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Equal(i + 1, design.OrderIndex);
            Assert.Equal(field.Label, control.DisplayName);
            Assert.False(string.IsNullOrWhiteSpace(control.Tooltip));
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(field.Required, property.IsDefined(typeof(RequiredArgumentAttribute)));
            Assert.Equal(field.Required, control.IsRequired);
            Assert.Equal(field.Principal, control.IsPrincipal);
            Assert.True(control.IsVisible);
            Assert.Same(field.Binding, control.Value);
            if (field.Binding is InArgument) Assert.True(control.SupportsExpressions);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
