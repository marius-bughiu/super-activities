using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>
/// Limits by name, such as <c>job.calls</c> or <c>process.units.AIU</c>. The Governance package enforces them. A policy
/// lowers those of the operator with the same reader.
/// </summary>
internal static class AiBudgets
{
    internal const string Job = "job.", Process = "process.";
    internal const string Calls = "calls", Tokens = "tokens", Units = "units.", Cost = "cost.";
    private const string Shape = "Use {\"job\": {\"calls\": 20, \"tokens\": 100000, \"units\": {\"AIU\": 20}, \"cost\": {\"USD\": 5}}}. " +
        "A process entry has the same names and covers one UTC day.";

    internal static readonly IReadOnlyDictionary<string, decimal> None = new Dictionary<string, decimal>();

    /// <summary>A unit code of UiPath or a currency code.</summary>
    internal static bool IsCode(string text) => Regex.IsMatch(text, @"\A[A-Za-z][A-Za-z0-9_]{1,15}\z");

    /// <exception cref="FormatException">The text is not a valid budget.</exception>
    internal static IReadOnlyDictionary<string, decimal> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        var limits = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(text);
            foreach (var scope in document.RootElement.EnumerateObject())
            {
                string name = scope.Name is "job" or "process" ? scope.Name + "." : throw new FormatException();
                foreach (var measure in scope.Value.EnumerateObject())
                {
                    if (measure.Name is Calls or Tokens) Add(name + measure.Name, measure.Value);
                    else if (measure.Name is "units" or "cost")
                        foreach (var code in measure.Value.EnumerateObject())
                            Add(name + measure.Name + "." + (IsCode(code.Name) ? code.Name.ToUpperInvariant() : throw new FormatException()), code.Value);
                    else throw new FormatException();
                }
            }
        }
        // A parser message can repeat the text.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw new FormatException(Shape); }
        return limits;

        void Add(string name, JsonElement value)
        {
            if (!value.TryGetDecimal(out decimal limit) || limit < 0 || !limits.TryAdd(name, limit)) throw new FormatException();
        }
    }

    /// <summary>The lower limit of each budget. Adding a source can therefore never raise or remove one.</summary>
    internal static IReadOnlyDictionary<string, decimal> Strictest(params IReadOnlyDictionary<string, decimal>[] sources)
    {
        var limits = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (name, limit) in sources.SelectMany(static source => source))
            limits[name] = limits.TryGetValue(name, out decimal other) ? Math.Min(other, limit) : limit;
        return limits;
    }

    /// <summary>Whether a policy can contain the value. One without a limit would do nothing.</summary>
    internal static bool IsValid(JsonElement value)
    {
        try { return Parse(value.GetRawText()).Count > 0; }
        catch (FormatException) { return false; }
    }

    /// <summary>The lower limit of the policy and the other source for each budget.</summary>
    internal static PolicyResult Lower(JsonElement rule, string? current)
    {
        if (string.IsNullOrWhiteSpace(current)) return new(rule.GetRawText(), false);
        IReadOnlyDictionary<string, decimal> own;
        // A budget that nobody can read counts as used up. The policy must not repair it with a weaker one.
        try { own = Parse(current); }
        catch (FormatException) { return new(current, false); }
        var limits = Strictest(own, Parse(rule.GetRawText()));
        bool lowered = own.Any(item => limits[item.Key] < item.Value);
        return lowered || limits.Count > own.Count ? new(Write(limits), lowered) : new(current, false);
    }

    private static string Write(IReadOnlyDictionary<string, decimal> limits)
    {
        var scopes = new SortedDictionary<string, SortedDictionary<string, object>>(StringComparer.Ordinal);
        foreach (var (name, limit) in limits)
        {
            var parts = name.Split('.');
            if (!scopes.TryGetValue(parts[0], out var scope)) scopes.Add(parts[0], scope = new(StringComparer.Ordinal));
            if (parts.Length == 2) scope.Add(parts[1], limit);
            else
            {
                if (!scope.TryGetValue(parts[1], out var codes)) scope.Add(parts[1], codes = new SortedDictionary<string, decimal>(StringComparer.Ordinal));
                ((SortedDictionary<string, decimal>)codes).Add(parts[2], limit);
            }
        }
        return JsonSerializer.Serialize(scopes);
    }
}
