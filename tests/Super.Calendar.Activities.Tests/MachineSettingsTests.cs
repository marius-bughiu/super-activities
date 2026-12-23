using System.Diagnostics;
using System.Globalization;
using Xunit;

namespace Super.Calendar.Activities.Tests;

/// <summary>Checks that results do not depend on the time zone, the culture or the globalization mode of the machine.</summary>
public sealed class MachineSettingsTests
{
    // Each IANA ID and its Windows ID give the same results. CI repeats these tests on Windows and Linux.
    // The columns are the SLA after both Berlin clock changes, a cron time that one of them skips, five business
    // days after 23 December, the way back, and whether 24 December 23:00 UTC falls on a business day.
    private static readonly string[] Expected =
    [
        "Europe/Berlin | 2026-03-30 15:00 +02:00 | 2026-10-26 15:00 +01:00 | 2026-03-29 03:00 +02:00 | 2026-12-31 | 5 | False",
        "W. Europe Standard Time | 2026-03-30 15:00 +02:00 | 2026-10-26 15:00 +01:00 | 2026-03-29 03:00 +02:00 | 2026-12-31 | 5 | False",
        "America/New_York | 2026-03-30 15:00 -04:00 | 2026-10-26 15:00 -04:00 | 2026-03-29 02:30 -04:00 | 2026-12-31 | 5 | True",
        "Eastern Standard Time | 2026-03-30 15:00 -04:00 | 2026-10-26 15:00 -04:00 | 2026-03-29 02:30 -04:00 | 2026-12-31 | 5 | True",
        "Asia/Kolkata | 2026-03-30 15:00 +05:30 | 2026-10-26 15:00 +05:30 | 2026-03-29 02:30 +05:30 | 2026-12-31 | 5 | False",
        "India Standard Time | 2026-03-30 15:00 +05:30 | 2026-10-26 15:00 +05:30 | 2026-03-29 02:30 +05:30 | 2026-12-31 | 5 | False",
        "Australia/Lord_Howe | 2026-03-30 15:00 +11:00 | 2026-10-26 15:00 +11:00 | 2026-03-29 02:30 +11:00 | 2026-12-31 | 5 | False",
        "Lord Howe Standard Time | 2026-03-30 15:00 +11:00 | 2026-10-26 15:00 +11:00 | 2026-03-29 02:30 +11:00 | 2026-12-31 | 5 | False",
        "UTC | 2026-03-30 15:00 +00:00 | 2026-10-26 15:00 +00:00 | 2026-03-29 02:30 +00:00 | 2026-12-31 | 5 | True"
    ];

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")] // Um al-Qura calendar.
    [InlineData("th-TH")] // Buddhist calendar.
    [InlineData("tr-TR")] // The letter i has other casing rules.
    public void ResultsDoNotDependOnTheCulture(string name)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            Assert.Equal(Expected, Results());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui); }
    }

    // .NET reads both settings when a process starts. TZ has no effect on Windows.
    [Theory]
    [InlineData("UTC", false)]
    [InlineData("Asia/Tokyo", false)]
    [InlineData("America/Los_Angeles", true)] // Invariant globalization, the default of some Linux images.
    [InlineData("Pacific/Kiritimati", true)]
    public async Task ResultsDoNotDependOnTheMachineTimeZoneOrGlobalizationMode(string zone, bool invariant)
    {
        var lines = await RunChild(zone, invariant);
        Assert.Equal([$"invariant={invariant}", .. OperatingSystem.IsWindows() ? [] : new[] { $"zone={zone}" }, .. Expected],
            lines.Where(line => !OperatingSystem.IsWindows() || !line.StartsWith("zone=")));
    }

    private static async Task<string[]> RunChild(string zone, bool invariant)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { typeof(MachineSettingsTests).Assembly.Location, "--results" },
            Environment = { ["TZ"] = zone, ["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = invariant ? "1" : "0" },
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        using var process = Process.Start(start)!;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);
            Assert.Equal(0, process.ExitCode);
            return (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    public static int Main(string[] args)
    {
        if (args is not ["--results"]) return 1;
        Console.WriteLine($"invariant={IsInvariant()}");
        Console.WriteLine($"zone={TimeZoneInfo.Local.Id}");
        foreach (string line in Results()) Console.WriteLine(line);
        return 0;

        // The invariant mode refuses every named culture.
        static bool IsInvariant()
        {
            try { return CultureInfo.GetCultureInfo("de-DE").Name.Length == 0; }
            catch (CultureNotFoundException) { return true; }
        }
    }

    private static string[] Results() => Expected.Select(line => line.Split(" | ")[0]).Select(zone =>
    {
        const string Holidays = """
            Date;Name
            25.12.2026;Christmas
            01.01.2027;New Year
            """;
        var calendar = new BusinessCalendar(zone, "Mon-Fri 09:00-17:00", HolidayReader.ReadText(Holidays, dateFormat: "dd.MM.yyyy"));
        var day = new DateTime(2026, 12, 23);
        return string.Create(CultureInfo.InvariantCulture, $"{zone} | {Deadline(3, 27)} | {Deadline(10, 23)} | {Text(calendar.GetNextOccurrence("30 2 * * *", new(2026, 3, 28, 12, 0, 0)))} | {calendar.AddBusinessDays(day, 5):yyyy-MM-dd} | {calendar.CountBusinessDays(day, new(2026, 12, 31))} | {calendar.IsBusinessDay(new(2026, 12, 24, 23, 0, 0, DateTimeKind.Utc))}");

        string Deadline(int month, int friday) => Text(calendar.CalculateDeadline(new(2026, month, friday, 15, 0, 0), TimeSpan.FromHours(8)));
        static string Text(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);
    }).ToArray();
}
