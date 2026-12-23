using System.Data;
using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class HolidayReaderTests
{
    private static readonly DateTime[] Christmas = [new(2026, 12, 25), new(2026, 12, 26), new(2027, 1, 1)];

    // Acceptance: every source with the same holidays gives the same calendar.
    [Fact]
    public void TableCsvICalendarAndOrchestratorGiveTheSameHolidays()
    {
        const string Csv = "Date,Name\n2026-12-25,Christmas Day\n2026-12-26,Boxing Day\n2027-01-01,New Year\n";
        const string Ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:christmas
            DTSTART;VALUE=DATE:20261225
            DTEND;VALUE=DATE:20261227
            SUMMARY:Christmas
            END:VEVENT
            BEGIN:VEVENT
            UID:new-year
            DTSTART;VALUE=DATE:20270101
            SUMMARY:New Year
            END:VEVENT
            END:VCALENDAR
            """;
        const string Orchestrator = """
            {"@odata.context":"https://localhost/odata/$metadata#Calendars/$entity","TimeZoneId":"UTC","Name":"Bank holidays","Id":1461,
             "ExcludedDates":["2026-12-25T00:00:00Z","2026-12-26T00:00:00Z","2027-01-01T00:00:00Z"]}
            """;
        Assert.Equal(Christmas, HolidayReader.ReadTable(Table(typeof(DateTime), Christmas.Cast<object>().ToArray())));
        Assert.Equal(Christmas, HolidayReader.ReadText(Csv));
        Assert.Equal(Christmas, HolidayReader.ReadText(Ics));
        Assert.Equal(Christmas, HolidayReader.ReadText(Orchestrator));
    }

    [Theory]
    [InlineData("Date\n2026-12-25")]
    [InlineData("ExcludedDate\r\n2026/12/25\r\n\r\n")] // The formats of Orchestrator's own CSV upload.
    [InlineData("ExcludedDate\n2026 12 25")]
    [InlineData("\uFEFFName;DATE;Note\n\"Christmas; first day\"; 2026-12-25 ;")]
    [InlineData("\"Name, local\";Date\nWeihnachten;2026-12-25")] // The comma belongs to a quoted name.
    [InlineData("Day\tName\n2026-12-25T00:00:00\tChristmas")] // The first column if no name matches.
    [InlineData("Name,Date\nChristmas,2026-12-25\n,\n")] // An empty row.
    public void CsvFindsTheDateColumn(string csv) =>
        Assert.Equal([new(2026, 12, 25)], HolidayReader.ReadText(csv));

    [Fact]
    public void ColumnAndFormatCanBeChosen()
    {
        const string Csv = "Date;Observed\n25.12.2026;28.12.2026";
        Assert.Equal([new(2026, 12, 25)], HolidayReader.ReadText(Csv, dateFormat: "dd.MM.yyyy"));
        Assert.Equal([new(2026, 12, 28)], HolidayReader.ReadText(Csv, " observed ", "d.M.yyyy"));
        Assert.Equal([new(2026, 12, 25)], HolidayReader.ReadTable(Table(typeof(string), "Dec 25, 2026"), dateFormat: "MMM d, yyyy"));
    }

    [Fact]
    public void ATableCanMixDatesAndTextAndSkipsEmptyAndDeletedRows()
    {
        var table = Table(typeof(object), new DateTime(2026, 12, 25), "2026-12-26", new DateOnly(2027, 1, 1), DBNull.Value, "", "2027-04-02");
        table.AcceptChanges();
        table.Rows[5].Delete();
        Assert.Equal(Christmas, HolidayReader.ReadTable(table));
        Assert.Empty(HolidayReader.ReadTable(new DataTable()));
        Assert.Throws<ArgumentNullException>(() => HolidayReader.ReadTable(null!));
    }

    [Fact]
    public void AnUnreadableTableRowNamesItsPlaceButNotItsValue()
    {
        var table = new DataTable { Columns = { { "Name", typeof(string) }, { "Date", typeof(object) } } };
        table.Rows.Add("Christmas", new DateTime(2026, 12, 25));
        foreach (object value in new object[] { "secret", "25.12.2026", new DateTime(2026, 12, 25, 8, 0, 0), DBNull.Value, 46_381 })
        {
            table.Rows.Add("Employee", value);
            var error = Assert.Throws<ArgumentException>(() => HolidayReader.ReadTable(table));
            Assert.StartsWith("Table data row 2 has no valid date in column 2.", error.Message);
            Assert.DoesNotContain("secret", error.Message);
            table.Rows.RemoveAt(1);
        }
    }

    [Theory]
    [InlineData("", "contains no dates")]
    [InlineData("Date\n", "contains no dates")]
    [InlineData("Date\n2026-12-25\nsecret", "CSV data row 2 has no valid date in column 1.")]
    [InlineData("Name,Date\nChristmas", "CSV data row 1 has no valid date in column 2.")]
    [InlineData("Date\n2026-12-25T08:00:00", "without a time of day")]
    [InlineData("Date\n12/25/2026", "or set the date format")] // Could mean two dates elsewhere, so nothing is guessed.
    [InlineData("2026-12-25\n2026-12-26", "The first CSV line must contain column names")]
    [InlineData("Date\n\"2026-12-25", "CSV line 2 has unbalanced quotation marks.")]
    [InlineData("<!DOCTYPE html>\n<title>Sign in</title>", "CSV data row 1")]
    [InlineData("""{"value":[{"Id":1461,"Name":"Bank holidays","ExcludedDates":[]}]}""", "Request one calendar by its ID")]
    [InlineData("""{"ExcludedDates":[]}""", "contains no dates")]
    [InlineData("""{"ExcludedDates":["2026-12-25T00:00:00Z","2026-12-25T23:00:00Z"]}""", "ExcludedDates entry 2 is not a date at midnight.")]
    [InlineData("""{"ExcludedDates":[7]}""", "ExcludedDates entry 1")]
    [InlineData("""{"ExcludedDates":""", "starts like JSON but cannot be read")]
    public void TextWithoutClearHolidaysIsAnError(string text, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => HolidayReader.ReadText(text));
        Assert.Contains(problem, error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Theory]
    [InlineData("Holiday", null, "The holidays have no column 'Holiday'.")]
    [InlineData(null, "dd.MM", "The date format needs a year, a month and a day")]
    [InlineData(null, "D", "The date format needs a year, a month and a day")]
    [InlineData(null, "yyyy-MM-dd", "The first CSV line must contain column names", "2026-12-25")]
    public void AWrongColumnOrFormatIsAnError(string? column, string? format, string problem, string csv = "Date\n2026-12-25") =>
        Assert.StartsWith(problem, Assert.Throws<ArgumentException>(() => HolidayReader.ReadText(csv, column, format)).Message);

    [Fact]
    public void FilesUseTheSameRulesAndASizeLimit()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Datum;Feiertag\n25.12.2026;Weihnachten", System.Text.Encoding.UTF8);
            Assert.Equal([new(2026, 12, 25)], HolidayReader.ReadFile(path, dateFormat: "dd.MM.yyyy"));
            File.WriteAllText(path, "Date\n" + new string('\n', 5_000_000));
            Assert.Contains("longer than 5000000", Assert.Throws<ArgumentException>(() => HolidayReader.ReadFile(path)).Message);
            Assert.Contains("longer than 5000000", Assert.Throws<ArgumentException>(
                () => HolidayReader.ReadText(File.ReadAllText(path))).Message);
        }
        finally { File.Delete(path); }
        Assert.Throws<FileNotFoundException>(() => HolidayReader.ReadFile(path));
        Assert.Throws<ArgumentNullException>(() => HolidayReader.ReadText(null!));
    }

    private static DataTable Table(Type type, params object[] values)
    {
        var table = new DataTable { Columns = { { "Date", type } } };
        foreach (object value in values) table.Rows.Add(value);
        return table;
    }
}
