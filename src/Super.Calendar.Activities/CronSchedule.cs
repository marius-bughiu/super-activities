using System.Text.RegularExpressions;
using Cronos;

namespace Super.Calendar.Activities;

/// <summary>Reads a cron expression and rejects the forms that mean something else in Orchestrator.</summary>
internal static class CronSchedule
{
    // Cronos 0.13 reads a list recursively. A very long one ends the process with a stack overflow.
    private const int MaxLength = 256;

    internal static CronExpression Parse(string text)
    {
        var fields = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0) throw Invalid("Set an expression such as 0 9 * * MON-FRI.");
        if (text!.Length > MaxLength) throw Invalid($"It is longer than {MaxLength} characters.");
        if (fields.Length > 6) throw Invalid("The optional year field of Orchestrator is not supported. Remove it.");
        // Orchestrator always writes the seconds and numbers the days from Sunday = 1. Standard cron has Monday = 1.
        // Only the number in MON#2, the second Monday, means the same in both.
        if (fields.Length == 6 && Regex.IsMatch(fields[5], "(?<!#)[0-9]"))
            throw Invalid("With six fields, name the days of the week, such as MON-FRI. " +
                          "The number 2 is Monday in Orchestrator and Tuesday in standard cron.");
        // Cronos 0.13 loses the Sunday of a range such as 7-3/2. It reads 0-3/2 correctly.
        if (fields.Length == 5)
            text = string.Join(' ', fields[..4].Append(Regex.Replace(fields[4], "(?<=^|,)7(?=-[0-6](?![0-9]))", "0")));
        try
        {
            return CronExpression.Parse(text, fields.Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
        }
        catch (CronFormatException error)
        {
            throw Invalid(error.Message, error);
        }
        catch (MissingSeedException error)
        {
            throw Invalid("The random value H is not supported.", error);
        }
    }

    private static ArgumentException Invalid(string problem, Exception? error = null) =>
        new($"The cron expression is not valid. {problem}", "cronExpression", error);
}
