namespace Super.Cli;

/// <summary>Named options, each with one value or as a flag. Nothing here quotes a value in a message.</summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    internal CommandOptions(ReadOnlySpan<string> args, params string[] flags)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i], value = "";
            if (!name.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException();
            if (!flags.Contains(name) && (++i == args.Length || string.IsNullOrWhiteSpace(value = args[i]) ||
                value.StartsWith('-') || value.Any(char.IsControl))) throw new ArgumentException();
            if (!_values.TryAdd(name, value)) throw new ArgumentException();
        }
    }

    internal string? Take(string name) => _values.Remove(name, out string? value) ? value : null;

    internal bool Has(string name) => _values.ContainsKey(name);

    internal int Number(string name, int standard, int least, int most)
    {
        if (Take(name) is not { } text) return standard;
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number) &&
            number >= least && number <= most ? number : throw new InvalidDataException($"Use a number from {least} to {most} for {name}.");
    }

    /// <summary>Every option must have been taken by now.</summary>
    internal void Done()
    {
        if (_values.Count != 0) throw new ArgumentException();
    }
}
