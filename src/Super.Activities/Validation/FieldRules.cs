namespace Super.Activities;

/// <summary>Returns what is wrong with a value that is not blank, or null.</summary>
internal delegate string? ValueCheck(object value, ValueReader reader);

/// <summary>
/// The rules of one argument or column during one run. The key is null if values can repeat. Otherwise it is
/// the name shared by all columns of the key, or empty for this column alone.
/// </summary>
internal sealed record FieldRules(string Field, bool Required, string? Key, IReadOnlyList<(string Rule, ValueCheck Check)> Checks)
{
    internal IEnumerable<(string Rule, string Message)> Check(object? value, ValueReader reader)
    {
        if (ValueReader.IsBlank(value))
        {
            if (Required) yield return ("required", "The value is missing.");
            yield break;
        }
        foreach (var (rule, check) in Checks)
        {
            if (check(value!, reader) is { } message) yield return (rule, message);
        }
    }
}
