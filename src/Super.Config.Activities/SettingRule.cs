using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Config.Activities;

internal enum SettingType { String, Integer, Decimal, Boolean, Secret }

internal sealed record SettingRule(SettingType Type = SettingType.String, bool Required = false,
    decimal? Min = null, decimal? Max = null)
{
    private const int MaxBytes = 256 * 1024;
    private static readonly Dictionary<string, SettingType> Types =
        Enum.GetValues<SettingType>().ToDictionary(t => t.ToString(), StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, SettingRule> Parse(string? json,
        IReadOnlyDictionary<string, SettingRule>? loaded = null)
    {
        var result = new Dictionary<string, SettingRule>(StringComparer.Ordinal);
        if (json == null) return result;
        try
        {
            if (json.Length > MaxBytes || Encoding.UTF8.GetByteCount(json) > MaxBytes) throw Invalid();
            if (string.IsNullOrWhiteSpace(json)) return result;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in document.RootElement.EnumerateObject())
            {
                string key = member.Name;
                if (!MachineConfiguration.ValidKey(key) || !keys.Add(key) || keys.Count > 1024) throw Invalid();
                var fields = new HashSet<string>(StringComparer.Ordinal);
                // A presence or range check must retain the type used for the loaded value.
                var rule = new SettingRule(loaded?.GetValueOrDefault(key)?.Type ?? SettingType.String);
                foreach (var field in member.Value.EnumerateObject())
                {
                    if (!fields.Add(field.Name)) throw Invalid();
                    var value = field.Value;
                    rule = field.Name switch
                    {
                        "type" => rule with { Type = ParseType(value.GetString()!) },
                        "required" => rule with { Required = value.GetBoolean() },
                        "min" => rule with { Min = Number(value.GetRawText()) },
                        "max" => rule with { Max = Number(value.GetRawText()) },
                        _ => throw Invalid()
                    };
                }
                rule.CheckRange();
                result.Add(key, rule);
            }
            return result;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // JSON diagnostics can include the original name or value.
            throw Invalid();
        }
    }

    internal static SettingType ParseType(string type) =>
        type != null && Types.TryGetValue(type, out var result) ? result : throw Invalid();

    internal bool SatisfiesRequired(string? value) =>
        value != null && (Type != SettingType.Secret || value.Length != 0);

    private void CheckRange()
    {
        if (Min == null && Max == null) return;
        static bool Integer(decimal? number) => number is not { } n ||
            (n is >= int.MinValue and <= int.MaxValue && decimal.Truncate(n) == n);
        if (Min > Max || Type is not (SettingType.Integer or SettingType.Decimal) ||
            (Type == SettingType.Integer && (!Integer(Min) || !Integer(Max)))) throw Invalid();
    }

    internal object ConvertValue(string value)
    {
        if (value == null || value.Contains('\0')) throw Invalid();
        CheckRange();
        switch (Type)
        {
            case SettingType.String:
                return value;
            case SettingType.Integer:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer) ||
                    integer < Min || integer > Max) throw Invalid();
                return integer;
            case SettingType.Decimal:
                decimal number = Number(value);
                if (number < Min || number > Max) throw Invalid();
                return number;
            case SettingType.Boolean when bool.TryParse(value, out bool flag):
                return flag;
            case SettingType.Secret when value.Length <= 65536:
                // Copy in one pass instead of extending and protecting a buffer per character.
                var secret = new NetworkCredential("", value).SecurePassword;
                secret.MakeReadOnly();
                return secret;
            default:
                throw Invalid();
        }
    }

    private static decimal Number(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw Invalid();
        // Decimal.TryParse can silently round or underflow. Compare significant digits
        // so neither the declared limit nor the value can change during conversion.
        static string Digits(string text) => text.Trim().TrimStart('+', '-').Replace(".", "").Trim('0');
        int exponent = value.AsSpan().IndexOfAny('e', 'E');
        if (Digits(exponent < 0 ? value : value[..exponent]) != Digits(number.ToString(CultureInfo.InvariantCulture)))
            throw Invalid();
        return number;
    }

    private static FormatException Invalid() => new("Invalid configuration declaration or value.");
}
