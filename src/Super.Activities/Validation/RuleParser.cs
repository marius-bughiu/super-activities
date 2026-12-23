using System.Text.RegularExpressions;

namespace Super.Activities;

/// <summary>Reads the rules of one row, such as <c>required; number 0..100</c>.</summary>
internal static class RuleParser
{
    internal const int MaxTimeouts = 3;
    internal static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);
    private const string NoSetting = "takes no setting";

    // Each rule with the end of the sentence that explains a wrong setting.
    private static readonly Dictionary<string, string> Rules = new()
    {
        ["required"] = NoSetting,
        ["optional"] = NoSetting,
        ["text"] = NoSetting,
        ["integer"] = "takes a range of whole numbers such as 1..100, 1.. or ..100",
        ["number"] = "takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point",
        ["date"] = "takes a range of ISO dates such as 2026-01-01..2026-12-31, 2026-01-01.. or ..2026-12-31",
        ["boolean"] = NoSetting,
        ["length"] = "needs a number of characters such as 1..50, ..50 or 10",
        ["email"] = NoSetting,
        ["luhn"] = NoSetting,
        ["iban"] = NoSetting,
        ["unique"] = "works only for the columns of a data table",
        ["regex"] = "needs a valid regular expression and must be the last rule"
    };
    private static readonly string[] Types = ["text", "integer", "number", "date", "boolean"];

    // Adds every mistake to the list, so a developer sees all of them before any value is read.
    internal static FieldRules Parse(string field, string? text, bool table, List<string> mistakes)
    {
        var parts = Split(text ?? "").ToArray();
        var used = new HashSet<string>();
        var checks = new List<(string, ValueCheck)>();
        string? key = null;
        void Reject(string mistake) => mistakes.Add($"{ValueText.Describe(field)}: {mistake}.");

        if (string.IsNullOrWhiteSpace(field)) mistakes.Add("Rules has a row without a name.");
        if (parts.Length == 0) Reject("rules are missing. Use optional to accept every value");
        foreach (var (rule, setting) in parts)
        {
            if (!Rules.TryGetValue(rule, out var usage))
                Reject($"{ValueText.Describe(rule)} is not a rule. Separate rules with semicolons and use {string.Join(", ", Rules.Keys)}");
            else if (!used.Add(rule)) Reject($"{rule} is repeated");
            else if (rule == "unique" && table) key = setting;
            else if (Check(rule, setting) is { } check) checks.Add((rule, check));
            else Reject($"{rule} {usage}");
        }
        if (used.Contains("required") && used.Contains("optional")) Reject("required and optional exclude each other");
        if (Types.Where(used.Contains).ToArray() is { Length: > 1 } types) Reject($"{string.Join(" and ", types)} exclude each other");
        return new(field, used.Contains("required"), key, checks);
    }

    private static IEnumerable<(string Rule, string Setting)> Split(string text)
    {
        for (var rest = text.Trim(); rest.Length > 0;)
        {
            var name = rest.IndexOfAny([' ', '\t', '\r', '\n', ';']) is >= 0 and var length ? length : rest.Length;
            var rule = rest[..name].ToLowerInvariant();
            // A pattern can contain semicolons, so it takes the rest of the text.
            var end = rule != "regex" && rest.IndexOf(';', name) is >= 0 and var separator ? separator : rest.Length;
            if (rule.Length > 0) yield return (rule, rest[name..end].Trim());
            rest = end < rest.Length ? rest[(end + 1)..].TrimStart() : "";
        }
    }

    // Null if the setting does not fit the rule.
    private static ValueCheck? Check(string rule, string setting) => (rule, setting) switch
    {
        // Blank values never reach a check.
        ("required" or "optional", "") => (_, _) => null,
        ("text", "") => (value, _) => value is string or char ? null : "The value must be text.",
        ("boolean", "") => (value, reader) => value is bool || value is string text && bool.TryParse(text, out _)
            ? null : "The value must be True or False.",
        ("integer", _) => Range(setting, Whole, Whole, (value, reader) => Whole(reader.Number(value)), "a whole number"),
        ("number", _) => Range(setting, ValueReader.Bound, ValueReader.Bound, (value, reader) => reader.Number(value), "a number"),
        ("date", _) => Range(setting, ValueReader.DateBound, EndOfDate, (value, reader) => reader.Date(value), "a date such as 2026-12-31"),
        ("length", _) when Bounds<decimal>.Parse(setting, Count, Count) is { } range =>
            Text(text => range.Contains(text.Length) ? null : $"The number of characters must be {range.Text}."),
        ("email", "") => Text(TextFormats.Email),
        ("luhn", "") => Text(TextFormats.Luhn),
        ("iban", "") => Text(TextFormats.Iban),
        ("regex", not "") => Pattern(setting),
        _ => null
    };

    private static ValueCheck? Range<T>(string setting, Func<string, T?> low, Func<string, T?> high,
        Func<object, ValueReader, T?> read, string expected) where T : struct, IComparable<T>
    {
        var bounds = Bounds<T>.Parse(setting, low, high);
        if (bounds == null && setting.Length > 0) return null;
        return (value, reader) => read(value, reader) is not { } actual ? $"The value must be {expected}."
            : bounds?.Contains(actual) != false ? null : $"The value must be {bounds.Text}.";
    }

    private static decimal? Whole(string text) => Whole(ValueReader.Bound(text));
    private static decimal? Whole(decimal? number) => number is { } value && decimal.Truncate(value) == value ? value : null;
    private static decimal? Count(string text) => Whole(text) is >= 0 and var count ? count : null;

    // A date without a time includes the whole day.
    private static DateTime? EndOfDate(string text) =>
        ValueReader.DateBound(text) is { } date ? text.Length == 10 ? date.AddTicks(TimeSpan.TicksPerDay - 1) : date : null;

    private static ValueCheck Text(Func<string, string?> check) => (value, _) => ValueReader.Text(value) is { } text
        ? check(text) : "The value must be text or a number with at most 15 digits.";

    private static ValueCheck? Pattern(string pattern)
    {
        // Rules after the pattern would silently become part of it.
        var next = pattern.IndexOf(';') + 1;
        if (next > 0 && Split(pattern[next..]).Any(part => Rules.ContainsKey(part.Rule))) return null;
        Regex regex;
        try
        {
            // Check the pattern alone first. Its own brackets must close before the wrapper is added.
            _ = new Regex(pattern, RegexOptions.CultureInvariant, PatternTimeout);
            regex = new Regex($@"\A(?:{pattern})\z", RegexOptions.CultureInvariant, PatternTimeout);
        }
        // The message of this error repeats the pattern.
        catch (ArgumentException) { return null; }
        var timeouts = 0;
        return Text(text =>
        {
            // A slow pattern on a long table would otherwise block the Robot, which cannot stop a running match.
            if (timeouts == MaxTimeouts) return "The pattern was too slow for earlier values and was not checked again.";
            try { return regex.IsMatch(text) ? null : "The text does not match the required pattern."; }
            catch (RegexMatchTimeoutException)
            {
                timeouts++;
                return "The pattern could not be checked within 1 second.";
            }
        });
    }
}
