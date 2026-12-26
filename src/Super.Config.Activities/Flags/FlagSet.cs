using System.Text;
using System.Text.Json;

namespace Super.Config.Activities.Flags;

/// <summary>A flag or its rules cannot be used. The message never repeats a part of the definitions.</summary>
internal sealed class FlagException(string message) : Exception(message);

/// <summary>
/// Flag definitions in the JSON format of flagd. A flag that cannot be used does not affect the others.
/// </summary>
internal sealed class FlagSet
{
    internal const int MaxBytes = 256 * 1024;
    internal const int MaxFlags = 1024;
    internal const int MaxKeyLength = 160;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 32 };
    private readonly Dictionary<string, JsonElement> _flags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _evaluators = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlagDefinition> _checked = new(StringComparer.Ordinal);

    private FlagSet() { }

    internal static FlagSet Read(Stream input)
    {
        using var reader = new BinaryReader(input, Utf8, leaveOpen: true);
        // One extra byte shows that the file is too large.
        byte[] data = reader.ReadBytes(MaxBytes + 1);
        if (data.Length > MaxBytes) throw TooLarge();
        string text;
        try { text = Utf8.GetString(data); }
        catch (DecoderFallbackException) { throw new FlagException("The flag definitions are not UTF-8 text."); }
        return Parse(text.StartsWith('\uFEFF') ? text[1..] : text);
    }

    internal static FlagSet Parse(string text)
    {
        if (text.Length > MaxBytes || Encoding.UTF8.GetByteCount(text) > MaxBytes) throw TooLarge();
        try { return Read(text); }
        // The last two come from half of an emoji, in the text itself or as an escape in a name.
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new FlagException("The flag definitions are not valid JSON.");
        }
    }

    private static FlagSet Read(string text)
    {
        using var document = JsonDocument.Parse(text, Options);
        var root = document.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("flags", out var flags) ||
            flags.ValueKind != JsonValueKind.Object)
            throw new FlagException("The flag definitions need an object with the name flags.");
        var result = new FlagSet();
        Fill(result._flags, flags);
        if (root.TryGetProperty("$evaluators", out var evaluators))
        {
            if (evaluators.ValueKind != JsonValueKind.Object)
                throw new FlagException("$evaluators is not an object.");
            Fill(result._evaluators, evaluators);
        }
        return result;
    }

    private static FlagException TooLarge() => new("The flag definitions are larger than 256 KiB.");

    // JSON leaves open which of two equal names counts, so another reader could take the other one.
    private static void Fill(Dictionary<string, JsonElement> target, JsonElement source)
    {
        foreach (var item in source.EnumerateObject())
        {
            if (target.Count >= MaxFlags) throw new FlagException("There are more than 1,024 flags or evaluators.");
            if (!target.TryAdd(item.Name, item.Value)) throw new FlagException("A flag or an evaluator is defined twice.");
        }
    }

    /// <summary>Null if there is no such flag. Throws if the flag is not valid.</summary>
    internal FlagDefinition? Find(string key)
    {
        if (_checked.TryGetValue(key, out var known)) return known;
        if (!_flags.TryGetValue(key, out var flag)) return null;
        var result = FlagDefinition.Read(flag, _evaluators);
        _checked.Add(key, result);
        return result;
    }

    internal JsonElement Evaluator(string name) => _evaluators[name];
}

/// <summary>A checked flag. Its rules use only operators that <see cref="FlagRules"/> knows.</summary>
internal sealed record FlagDefinition(bool Enabled, IReadOnlyDictionary<string, JsonElement> Variants,
    string? DefaultVariant, JsonElement? Targeting)
{
    private const int MaxVariants = 256;
    private const int MaxVariantLength = 100;

    internal static FlagDefinition Read(JsonElement flag, IReadOnlyDictionary<string, JsonElement> evaluators)
    {
        if (flag.ValueKind != JsonValueKind.Object) throw new FlagException("The flag is not an object.");
        bool enabled = Text(flag, "state") switch
        {
            "ENABLED" => true,
            "DISABLED" => false,
            _ => throw new FlagException("state is not ENABLED or DISABLED.")
        };
        if (!flag.TryGetProperty("variants", out var list) || list.ValueKind != JsonValueKind.Object)
            throw new FlagException("variants is not an object.");
        var variants = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateObject())
        {
            // The log shows this name.
            if (item.Name.Length is 0 or > MaxVariantLength || item.Name.Any(char.IsControl) || variants.Count >= MaxVariants)
                throw new FlagException("A variant has a name that is not allowed, or there are more than 256.");
            if (!variants.TryAdd(item.Name, item.Value)) throw new FlagException("A variant is defined twice.");
        }
        if (variants.Count == 0) throw new FlagException("The flag has no variant.");
        if (variants.Values.Select(Kind).Distinct().Count() > 1)
            throw new FlagException("The values of the variants have different types.");

        string? standard = null;
        if (flag.TryGetProperty("defaultVariant", out var name) && name.ValueKind != JsonValueKind.Null)
        {
            standard = name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            if (standard is null || !variants.ContainsKey(standard)) throw new FlagException("defaultVariant names no variant.");
        }
        JsonElement? targeting = null;
        if (flag.TryGetProperty("targeting", out var rules) && rules.ValueKind != JsonValueKind.Null)
        {
            if (rules.ValueKind != JsonValueKind.Object) throw new FlagException("targeting is not an object.");
            if (rules.EnumerateObject().Any())
            {
                FlagRules.Check(rules, evaluators);
                targeting = rules;
            }
        }
        return new(enabled, variants, standard, targeting);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonValueKind Kind(JsonElement value) =>
        value.ValueKind == JsonValueKind.False ? JsonValueKind.True : value.ValueKind;
}
