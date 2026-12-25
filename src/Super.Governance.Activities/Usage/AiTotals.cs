using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Governance.Activities;

/// <summary>Sums that a budget can limit. The totals of a job and of a process use the same text.</summary>
internal sealed class AiTotals
{
    private const string UnknownCurrency = "XXX"; // ISO 4217 code for no currency.

    internal long Calls { get; private set; }
    internal long Input { get; private set; }
    internal long Output { get; private set; }
    internal SortedDictionary<string, decimal> Units { get; } = new(StringComparer.Ordinal);
    internal SortedDictionary<string, decimal> Cost { get; } = new(StringComparer.Ordinal);

    internal bool IsEmpty => Calls == 0 && Input == 0 && Output == 0 && Units.Count == 0 && Cost.Count == 0;

    internal void Add(long calls, long input = 0, long output = 0, IReadOnlyDictionary<string, decimal>? units = null)
    {
        Calls = Sum(Calls, calls);
        Input = Sum(Input, input);
        Output = Sum(Output, output);
        foreach (var (code, amount) in units ?? AiBudgets.None) Add(Units, code, amount);
    }

    internal void Clear()
    {
        Calls = Input = Output = 0;
        Units.Clear();
        Cost.Clear();
    }

    internal void Spend(decimal amount, string? currency) =>
        Add(Cost, currency?.Trim() is { } code && Regex.IsMatch(code, @"\A[A-Za-z]{3,16}\z") ? code.ToUpperInvariant() : UnknownCurrency, amount);

    internal void Add(AiTotals other)
    {
        Add(other.Calls, other.Input, other.Output, other.Units);
        foreach (var (code, amount) in other.Cost) Add(Cost, code, amount);
    }

    /// <summary>Take each number of the other totals that is higher.</summary>
    internal void Raise(AiTotals other)
    {
        (Calls, Input, Output) = (Math.Max(Calls, other.Calls), Math.Max(Input, other.Input), Math.Max(Output, other.Output));
        Raise(Units, other.Units);
        Raise(Cost, other.Cost);

        static void Raise(SortedDictionary<string, decimal> target, SortedDictionary<string, decimal> other)
        {
            foreach (var (code, amount) in other) target[code] = Math.Max(target.GetValueOrDefault(code), amount);
        }
    }

    // A provider reports these numbers, so they must not overflow.
    private static long Sum(long a, long b) => b <= 0 ? a : a > long.MaxValue - b ? long.MaxValue : a + b;

    private static void Add(SortedDictionary<string, decimal> target, string code, decimal amount)
    {
        const decimal most = 1_000_000_000_000_000;
        if (amount > 0) target[code] = Math.Min(most, target.GetValueOrDefault(code) + Math.Min(most, amount));
    }

    internal decimal Used(string measure) => measure switch
    {
        AiBudgets.Calls => Calls,
        AiBudgets.Tokens => (decimal)Input + Output,
        _ when measure.StartsWith(AiBudgets.Units, StringComparison.Ordinal) => Units.GetValueOrDefault(measure[AiBudgets.Units.Length..]),
        _ => Cost.GetValueOrDefault(measure[AiBudgets.Cost.Length..])
    };

    internal string Write() => JsonSerializer.Serialize(new Saved(Calls, Input, Output, Units, Cost));

    /// <summary>Null if the text is damaged.</summary>
    internal static AiTotals? Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            if (JsonSerializer.Deserialize<Saved>(text) is not { Units: { } units, Cost: { } cost } saved) return null;
            if (saved.Calls < 0 || saved.Input < 0 || saved.Output < 0) return null;
            var result = new AiTotals();
            result.Add(saved.Calls, saved.Input, saved.Output, new Dictionary<string, decimal>(units));
            foreach (var (code, amount) in cost) Add(result.Cost, code, amount);
            return result;
        }
        catch (JsonException) { return null; }
    }

    private sealed record Saved(long Calls, long Input, long Output, SortedDictionary<string, decimal> Units, SortedDictionary<string, decimal> Cost);
}
