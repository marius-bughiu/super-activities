using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Converts a query match to the type of the activity. It refuses conversions that would change the value,
// also inside arrays, lists and dictionaries.
internal static class JsonConversion
{
    // Create ignores JsonConvert.DefaultSettings of the host. $type, $id and $ref have no meaning here.
    private static JsonSerializer Serializer(params JsonConverter[] converters) => JsonSerializer.Create(new()
    {
        DateParseHandling = DateParseHandling.None,
        MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
        Converters = converters
    });

    internal static T To<T>(JToken token, int position)
    {
        // Return a copy. Changing a result must not change the document of the workflow.
        if (token.DeepClone() is T same) return same;
        if (token.Type == JTokenType.Null) return default(T) is null ? default! : throw Refuse<T>(token, position);
        try { return token.ToObject<T>(Serializer(new Scalars())) ?? throw Refuse<T>(token, position); }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException or
            InvalidCastException or ArgumentException or NotSupportedException)
        {
            // The original message quotes the value.
            throw Refuse<T>(token, position);
        }
    }

    private static InvalidOperationException Refuse<T>(JToken token, int position) => new(
        $"Match {position} is a JSON {token.Type switch
        {
            JTokenType.Object => "object",
            JTokenType.Array => "array",
            JTokenType.Integer or JTokenType.Float => "number",
            JTokenType.Boolean => "Boolean",
            JTokenType.Null => "null",
            _ => "string"
        }} that cannot be converted to {typeof(T)} without a change. Choose another type for the activity.");

    private static readonly Regex Number = new(@"^(-?)(0|[1-9][0-9]*)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\z", RegexOptions.CultureInvariant);

    /// <summary>Whether text is written like a number in JSON.</summary>
    internal static bool IsNumber(string text) => Number.IsMatch(text);

    // Json.NET reads "12,50" as 1250, 12.5 as the Int32 12, 2 as True and "03.04.2026" as March.
    private sealed class Scalars : JsonConverter
    {
        // A fraction beyond seven digits does not fit.
        private static readonly string[] Iso = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

        public override bool CanWrite => false;

        // All primitive types, enumerations, Decimal, DateTime and String have a code from Boolean on.
        public override bool CanConvert(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return Type.GetTypeCode(type) >= TypeCode.Boolean || type == typeof(BigInteger) || type == typeof(DateTimeOffset);
        }

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => throw new NotSupportedException();

        public override object? ReadJson(JsonReader reader, Type type, object? existing, JsonSerializer serializer)
        {
            var token = JToken.ReadFrom(reader);
            if (token.Type == JTokenType.Null)
                return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null ? null : throw new FormatException();
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string)) return token is JValue { Value: string text } ? text : JsonText.FromToken(token);
            if (token is not JValue { Value: { } value }) throw new FormatException();
            if (value.GetType() == type) return value;
            if (type == typeof(DateTime))
                return DateTime.ParseExact(Text(value), Iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (type == typeof(DateTimeOffset))
                return DateTimeOffset.ParseExact(Text(value), Iso, CultureInfo.InvariantCulture, DateTimeStyles.None);
            if (type.IsEnum && value is not string)
                return Enum.ToObject(type, Exact(value, Enum.GetUnderlyingType(type)));
            if (type.IsEnum || type == typeof(bool) || type == typeof(char)) return new JValue(Text(value)).ToObject(type, Serializer());
            return Exact(value, type);
        }

        private static string Text(object value) => value as string ?? throw new FormatException();

        // The result must stand for the same number as the source. A double stands for its shortest text.
        private static object Exact(object value, Type type)
        {
            if (value is bool) throw new FormatException();
            var plain = Plain(value);
            var result = type == typeof(BigInteger) ? BigInteger.Parse(plain, CultureInfo.InvariantCulture)
                : Convert.ChangeType(plain, type, CultureInfo.InvariantCulture);
            return Plain(result) == plain ? result : throw new FormatException();
        }

        // Writes 1.50e3 as 1500, so that equal numbers have equal text. 400 digits cover a double.
        private static string Plain(object value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            var match = text.Length <= 400 ? Number.Match(text) : Match.Empty;
            var exponent = 0;
            if (!match.Success || (match.Groups[4].Success && !int.TryParse(match.Groups[4].Value, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent)) || exponent is < -400 or > 400) throw new FormatException();
            var digits = match.Groups[2].Value + match.Groups[3].Value;
            var point = match.Groups[2].Length + exponent;
            if (point < 0) (digits, point) = (new string('0', -point) + digits, 0);
            digits = digits.PadRight(point, '0');
            var (whole, fraction) = (digits[..point].TrimStart('0'), digits[point..].TrimEnd('0'));
            var plain = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
            return match.Groups[1].Length != 0 && plain != "0" ? "-" + plain : plain;
        }
    }
}
