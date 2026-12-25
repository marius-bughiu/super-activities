using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Governance.Activities;

/// <summary>Limits by name, such as <c>job.calls</c> or <c>process.units.AIU</c>.</summary>
internal static class AiBudgets
{
    internal const string Job = "job.", Process = "process.";
    internal const string Calls = "calls", Tokens = "tokens", Units = "units.", Cost = "cost.";
    private const string Shape = "Use {\"job\": {\"calls\": 20, \"tokens\": 100000, \"units\": {\"AIU\": 20}, \"cost\": {\"USD\": 5}}}. " +
        "A process entry has the same names and covers one UTC day.";

    internal static readonly IReadOnlyDictionary<string, decimal> None = new Dictionary<string, decimal>();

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
                            Add(name + measure.Name + "." + (AiCatalog.IsCode(code.Name) ? code.Name.ToUpperInvariant() : throw new FormatException()), code.Value);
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
}
