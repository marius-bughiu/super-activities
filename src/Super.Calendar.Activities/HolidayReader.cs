using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace Super.Calendar.Activities;

/// <summary>
/// Reads holidays for a <see cref="BusinessCalendar"/>. Unclear input is an error, because a holiday that is
/// silently missing gives a wrong deadline.
/// </summary>
public static class HolidayReader
{
    // Real lists are far smaller. The limits also end the work on a broken or hostile text within seconds.
    private const int MaxLength = 500_000, MaxCsvLines = 10_000;
    private const string DateHelp = "Use a date such as 2026-12-25 without a time of day, or set the date format.";

    // ISO 8601, the formats of Orchestrator's CSV upload and the timestamps of its API.
    private static readonly string[] Formats =
        ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy MM dd", "yyyy-MM-dd'T00:00:00'", "yyyy-MM-dd'T00:00:00Z'"];

    /// <summary>Reads one column of a table. Rows without any value are skipped.</summary>
    /// <param name="table">Table with date values or text dates.</param>
    /// <param name="column">Column name. The default is <c>Date</c> or <c>ExcludedDate</c>, otherwise the first column.</param>
    /// <param name="dateFormat">.NET format of text dates, such as <c>dd.MM.yyyy</c>. The default is ISO 8601.</param>
    public static DateTime[] ReadTable(DataTable table, string? column = null, string? dateFormat = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        return ReadRows("Table", table.Columns.Cast<DataColumn>().Select(item => item.ColumnName).ToArray(),
            table.Rows.Cast<DataRow>().Where(row => row.RowState != DataRowState.Deleted).Select(row => row.ItemArray),
            column, dateFormat);
    }

    /// <summary>Reads a file with the same content as <see cref="ReadText"/>.</summary>
    /// <param name="path">Path of a UTF-8 file.</param>
    /// <param name="column">CSV column name. The default is <c>Date</c> or <c>ExcludedDate</c>, otherwise the first column.</param>
    /// <param name="dateFormat">.NET format of CSV dates, such as <c>dd.MM.yyyy</c>. The default is ISO 8601.</param>
    public static DateTime[] ReadFile(string path, string? column = null, string? dateFormat = null)
    {
        // UTF-8 needs at most three bytes per character. ReadText checks the exact length.
        if (new FileInfo(path).Length > 3L * MaxLength) throw TooLong();
        return ReadText(File.ReadAllText(path), column, dateFormat);
    }

    /// <summary>
    /// Reads iCalendar text, CSV text with column names in the first line, or the JSON of one Orchestrator calendar.
    /// </summary>
    /// <param name="text">Content of the file or response. It must contain at least one date.</param>
    /// <param name="column">CSV column name. The default is <c>Date</c> or <c>ExcludedDate</c>, otherwise the first column.</param>
    /// <param name="dateFormat">.NET format of CSV dates, such as <c>dd.MM.yyyy</c>. The default is ISO 8601.</param>
    public static DateTime[] ReadText(string text, string? column = null, string? dateFormat = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength) throw TooLong();
        text = text.TrimStart('\uFEFF').TrimStart();
        var dates = text.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) ? IcsHolidays.Read(text)
            : text.StartsWith('{') ? ReadOrchestratorCalendar(text)
            : ReadCsv(text, column, dateFormat);
        // A failed export or an empty response must not remove all holidays.
        return dates.Length > 0 ? dates : throw new ArgumentException("The holiday text contains no dates.", nameof(text));
    }

    private static DateTime[] ReadCsv(string text, string? column, string? format)
    {
        // After an unclosed quotation mark the parser copies the text again for every further line.
        int lines = 0;
        foreach (var _ in text.AsSpan().TrimEnd().EnumerateLines()) lines++;
        if (lines > MaxCsvLines) throw new ArgumentException($"The CSV has more than {MaxCsvLines} lines.", nameof(text));

        // Excel separates fields with semicolons in regions that write a decimal comma. The first line decides.
        string first = Regex.Replace(new StringReader(text).ReadLine() ?? "", "\"[^\"]*\"", "");
        using var parser = new TextFieldParser(new StringReader(text)) { TextFieldType = FieldType.Delimited };
        parser.SetDelimiters(first.Contains(';') ? ";" : first.Contains('\t') ? "\t" : ",");
        try
        {
            string[] columns = parser.ReadFields() ?? [];
            if (columns.Any(name => ToDate(name, format) != null))
                throw new ArgumentException("The first CSV line must contain column names, such as Date.", nameof(text));
            var rows = new List<string[]>();
            while (parser.ReadFields() is { } fields) rows.Add(fields);
            return ReadRows("CSV", columns, rows, column, format);
        }
        catch (MalformedLineException error)
        {
            throw new ArgumentException($"CSV line {error.LineNumber} has unbalanced quotation marks.", nameof(text), error);
        }
    }

    // Errors name the place but not the value, because the table can be the wrong one and contain personal data.
    private static DateTime[] ReadRows(string source, string[] columns, IEnumerable<object?[]> rows, string? column, string? format)
    {
        if (!string.IsNullOrWhiteSpace(format) && !IsClear(format))
            throw new ArgumentException("The date format needs a year with four digits, a month and a day, such as dd.MM.yyyy. " +
                "It cannot contain a time zone (K, z or Z).", "dateFormat");
        int index = FindColumn(columns, column);
        return rows.Select((row, number) => (Cell: row.ElementAtOrDefault(index), Row: row, Number: number + 1))
            .Where(item => !item.Row.All(IsEmpty))
            .Select(item => ToDate(item.Cell, format)
                ?? throw new ArgumentException($"{source} data row {item.Number} has no valid date in column {index + 1}. {DateHelp}"))
            .ToArray();
    }

    // The same text must be the same date on every robot. .NET 6 reads the year 30 as 1930 and .NET 8 as 2030.
    // K, z and Z convert the date to the time zone of the machine.
    private static bool IsClear(string format)
    {
        // Quoted text has no fields. A backslash keeps a quotation mark from ending it.
        string fields = Regex.Replace(format, """'(\\.|[^'\\])*'|"(\\.|[^"\\])*"|\\.""", "");
        return fields.Contains("yyyy") && fields.Contains('M') && Regex.IsMatch(fields, "(?<!d)dd?(?!d)")
            && fields.IndexOfAny(['K', 'z', 'Z']) < 0;
    }

    private static int FindColumn(string[] columns, string? name)
    {
        int Find(string value) => Array.FindIndex(columns, item => item.Trim().Equals(value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(name))
            return new[] { "Date", "ExcludedDate" }.Select(Find).FirstOrDefault(found => found >= 0);
        int index = Find(name);
        return index >= 0 ? index : throw new ArgumentException($"The holidays have no column '{name}'.", "column");
    }

    private static bool IsEmpty(object? cell) => cell is null or DBNull || cell is string text && string.IsNullOrWhiteSpace(text);

    private static DateTime? ToDate(object? cell, string? format) => cell switch
    {
        DateTime date when date.TimeOfDay == TimeSpan.Zero => date,
        DateOnly date => date.ToDateTime(TimeOnly.MinValue),
        string text when DateTime.TryParseExact(text.Trim(), string.IsNullOrWhiteSpace(format) ? Formats : [format],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.TimeOfDay == TimeSpan.Zero => date,
        _ => null
    };

    // The answer to /odata/Calendars(id). Its midnight timestamps mean dates, so no time zone applies.
    private static DateTime[] ReadOrchestratorCalendar(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("ExcludedDates", out var dates) || dates.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("The JSON has no ExcludedDates. Request one calendar by its ID, such as " +
                    "/odata/Calendars(1461). The list of calendars leaves the dates out.", nameof(text));
            return dates.EnumerateArray().Select((item, index) =>
                ToDate(item.ValueKind == JsonValueKind.String ? item.GetString() : null, null)
                ?? throw new ArgumentException($"ExcludedDates entry {index + 1} is not a date at midnight.", nameof(text))).ToArray();
        }
        catch (JsonException error)
        {
            throw new ArgumentException("The holiday text starts like JSON but cannot be read.", nameof(text), error);
        }
    }

    private static ArgumentException TooLong() => new($"The holiday text is longer than {MaxLength} characters.");
}
