using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using UiPath.Activities.Api.Base;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>
/// Turns argument and property values into strings that are safe to send to telemetry. Argument capture and
/// Track Event share these rules:
/// <list type="bullet">
/// <item>Secrets by type are never written: a <see cref="SecureString"/>, credentials (<see cref="ICredentials"/>,
/// such as <see cref="NetworkCredential"/>), a certificate, a <see cref="Stream"/>, a delegate or a <c>byte[]</c>
/// becomes <c>[redacted:&lt;type&gt;]</c>, also inside other objects.</item>
/// <item>Secrets by name are never written: a name that contains one of <see cref="SensitiveNames"/> (case
/// ignored) is dropped as an argument or property. Inside JSON, JSON text held in a string included, such a
/// name's value becomes <c>[redacted]</c>, and so does the value of a <c>{Key, Value}</c> or
/// <c>{Name, Value}</c> pair whose key is such a name.</item>
/// <item>Records, anonymous types and key/value pairs, whose own string form prints every member, are written
/// as JSON under these rules. A tuple's items have no names at run time, so only their types are written.</item>
/// <item>A <see cref="DataTable"/>, <see cref="DataRow"/> or <see cref="DataSet"/> is reduced to its shape (row
/// count and columns), an exception to its type and message, and dates use ISO 8601.</item>
/// <item>A value that should be JSON but can't be read or written as JSON is never sent unchecked: it becomes
/// <c>[unformattable:&lt;type&gt;]</c>.</item>
/// <item>A value longer than <see cref="MaxLength"/> is cut there and marked <c>...[truncated, N chars]</c>.</item>
/// </list>
/// </summary>
public sealed class ValueRedaction
{
    /// <summary>The default for <see cref="MaxLength"/>.</summary>
    public const int DefaultMaxLength = 1024;

    /// <summary>Written instead of a value whose name marks it as secret, inside JSON.</summary>
    public const string RedactedValue = "[redacted]";

    /// <summary>How deep JSON text held in strings inside JSON is checked; deeper text is withheld.</summary>
    private const int MaxNestedJson = 4;

    /// <summary>
    /// Writes JSON as it reads: telemetry isn't HTML, so non-ASCII text and <c>&amp;&lt;&gt;'+</c> stay as they are
    /// instead of becoming <c>\uXXXX</c> escapes.
    /// </summary>
    private static readonly JsonSerializerOptions TextOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Name fragments that always mark a value as secret.</summary>
    public static IReadOnlyList<string> DefaultSensitiveNames { get; } =
        new[] { "password", "pwd", "secret", "token", "key", "credential", "authorization", "cookie" };

    /// <summary>The default rules, with no names or types added.</summary>
    public static ValueRedaction Default { get; } = new();

    private enum Kind
    {
        Other,
        Sensitive,
        DataTable,
        DataRow,
        DataSet,
        Exception,
        JToken,

        /// <summary>Records, anonymous types and key/value pairs: their own string form prints every member.</summary>
        Members,

        /// <summary>Tuples: their items have no names at run time to check.</summary>
        Tuple,
    }

    private readonly string[] _names;
    private readonly HashSet<string> _typeNames;
    private readonly ConcurrentDictionary<Type, Kind> _kinds = new();
    private readonly JsonSerializerOptions _json;

    /// <param name="sensitiveNames">Name fragments to treat as secret in addition to <see cref="DefaultSensitiveNames"/>.</param>
    /// <param name="sensitiveTypeNames">
    /// Full type names to redact in addition to the built-in ones. A value is redacted when its type, a base type
    /// or an interface it implements has one of these names.
    /// </param>
    /// <param name="maxLength">The longest string written before it is cut; values below 1 mean the default.</param>
    public ValueRedaction(
        IEnumerable<string>? sensitiveNames = null,
        IEnumerable<string>? sensitiveTypeNames = null,
        int maxLength = DefaultMaxLength)
    {
        _names = DefaultSensitiveNames
            .Concat(Clean(sensitiveNames))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _typeNames = new HashSet<string>(Clean(sensitiveTypeNames), StringComparer.Ordinal);
        MaxLength = maxLength > 0 ? maxLength : DefaultMaxLength;
        _json = new JsonSerializerOptions
        {
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            MaxDepth = 32,
            Encoder = TextOptions.Encoder,
            Converters = { new SafeConverterFactory(this) },
        };
    }

    /// <summary>
    /// The rules configured in the Super Extensions project settings (more sensitive names and types, the
    /// longest value), or the defaults when there are none or they can't be read.
    /// </summary>
    public static ValueRedaction FromSettings(IActivitiesSettingsReader? settings) => SuperExtensionsSettings.ReadRedaction(settings);

    /// <summary>Name fragments that mark a value as secret, the defaults first.</summary>
    public IReadOnlyList<string> SensitiveNames => _names;

    /// <summary>The longest string written before it is cut and marked.</summary>
    public int MaxLength { get; }

    /// <summary>Whether a name contains one of <see cref="SensitiveNames"/>, case ignored.</summary>
    public bool IsSensitiveName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var fragment in _names)
        {
            if (name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether values of this type are never written, only marked <c>[redacted:&lt;type&gt;]</c>.</summary>
    public bool IsSensitiveType(Type type) => KindOf(type) == Kind.Sensitive;

    /// <summary>The marker written instead of a value of a sensitive type.</summary>
    public static string Marker(Type type) => $"[redacted:{type.Name}]";

    /// <summary>
    /// A captured argument value as a safe string. Never reads the properties of an object it doesn't know: such
    /// an object is written with its own <see cref="object.ToString"/>, as before. Use <see cref="Serialize"/> for
    /// values a workflow chose to send.
    /// </summary>
    public string Format(object? value) => Write(value, serializeObjects: false);

    /// <summary>
    /// A value a workflow chose to send, such as a Track Event property, as a safe string. Objects it doesn't know
    /// are JSON-serialized, with sensitive types and names redacted at any depth; one that can't be serialized is
    /// written as <c>[unformattable:&lt;type&gt;]</c>.
    /// </summary>
    public string Serialize(object? value) => Write(value, serializeObjects: true);

    private string Write(object? value, bool serializeObjects)
    {
        string text;
        try
        {
            text = Render(value, serializeObjects);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A value's own ToString, or reading a table's shape, can throw. Nothing about the value is written.
            text = value is null ? string.Empty : Unformattable(value.GetType());
        }
        return Limit(text);
    }

    private string Render(object? value, bool serializeObjects)
    {
        if (value is null)
        {
            return string.Empty;
        }
        if (value is string s)
        {
            // JSON text, such as a request body, has its names checked. Other text is sent as it is.
            return LooksLikeJson(s) ? RedactJsonText(s, strictFor: null, nesting: 0) : s;
        }

        var type = value.GetType();
        switch (KindOf(type))
        {
            case Kind.Sensitive:
                return Marker(type);
            case Kind.DataTable:
                var table = (DataTable)value;
                return $"DataTable(rows: {table.Rows.Count}; columns: {Columns(table)})";
            case Kind.DataRow:
                return $"DataRow(columns: {Columns(((DataRow)value).Table)})";
            case Kind.DataSet:
                var set = (DataSet)value;
                return $"DataSet(tables: {string.Join(", ", set.Tables.Cast<DataTable>().Select(t => $"{t.TableName}(rows: {t.Rows.Count})"))})";
            case Kind.Exception:
                return $"{type.FullName}: {((Exception)value).Message}";
            case Kind.JToken:
                return RenderJToken(value, type);
            case Kind.Members:
                return SerializeObject(value, type);
            case Kind.Tuple:
                return $"{GenericName(type)}({string.Join(", ", type.GetGenericArguments().Select(a => a.Name))})";
        }

        switch (value)
        {
            case DateTime dateTime:
                return dateTime.ToString("o", CultureInfo.InvariantCulture);
            case DateTimeOffset dateTimeOffset:
                return dateTimeOffset.ToString("o", CultureInfo.InvariantCulture);
            case JsonElement element:
                return RedactJsonText(element.GetRawText(), strictFor: type, nesting: 0);
            case JsonNode node:
                return RedactJsonText(node.ToJsonString(), strictFor: type, nesting: 0);
        }

        if (type.IsValueType && (type.IsPrimitive || type.IsEnum || value is IFormattable))
        {
            // int, bool, Guid, enum, decimal, TimeSpan, ...: their own string form is the most useful.
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return serializeObjects ? SerializeObject(value, type) : value.ToString() ?? string.Empty;
    }

    /// <summary>
    /// Newtonsoft JSON: an object, array or property is redacted by name, and one that System.Text.Json can't
    /// read (undefined, a constructor, comments) is withheld. A plain value is its text.
    /// </summary>
    private string RenderJToken(object token, Type type)
    {
        string text = token.ToString() ?? string.Empty;
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JProperty"))
        {
            // "name": value isn't JSON on its own.
            return RedactJsonText("{" + text + "}", strictFor: type, nesting: 0);
        }
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JValue") && !DerivesFrom(type, "Newtonsoft.Json.Linq.JRaw"))
        {
            // A plain value's text is the bare value, which isn't JSON, unless it is a string that holds JSON.
            return LooksLikeJson(text) ? RedactJsonText(text, strictFor: null, nesting: 0) : text;
        }
        return RedactJsonText(text, strictFor: type, nesting: 0);
    }

    private string SerializeObject(object value, Type type)
    {
        try
        {
            // The runtime type, so the actual object graph is serialized, not the static `object`.
            return RedactJsonText(JsonSerializer.Serialize(value, type, _json), strictFor: type, nesting: 0);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            SuperRuntime.Log(
                $"could not JSON-serialize a value of type {type.FullName} ({ex.GetType().Name}: {ExceptionGuard.SafeMessage(ex)}), so only its type was sent.",
                TraceEventType.Warning);
            return Unformattable(type);
        }
    }

    private static string Unformattable(Type type) => $"[unformattable:{type.Name}]";

    private static string Columns(DataTable? table)
        => table is null
            ? string.Empty
            : string.Join(", ", table.Columns.Cast<DataColumn>().Select(c => $"{c.ColumnName}:{c.DataType.Name}"));

    private static string GenericName(Type type)
    {
        int tick = type.Name.IndexOf('`');
        return tick > 0 ? type.Name.Substring(0, tick) : type.Name;
    }

    /// <summary>Whether text is shaped like a JSON object or array, so worth reading as JSON.</summary>
    private static bool LooksLikeJson(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        int start = 0;
        int end = text.Length - 1;
        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }
        while (end > start && char.IsWhiteSpace(text[end]))
        {
            end--;
        }
        return start < end
            && ((text[start] == '{' && text[end] == '}') || (text[start] == '[' && text[end] == ']'));
    }

    /// <param name="text">The JSON text.</param>
    /// <param name="strictFor">
    /// The type the text came from when it must be JSON: if it can't be read, a marker is written instead of the
    /// text. Null for text that may or may not be JSON, which is then sent as it is.
    /// </param>
    /// <param name="nesting">How many levels of JSON held in strings this text is inside.</param>
    private string RedactJsonText(string text, Type? strictFor, int nesting)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return strictFor is null ? text : Unformattable(strictFor);
        }

        if (node is null)
        {
            return text; // the JSON literal null
        }

        bool changed = false;
        node = Redact(node, nesting, ref changed)!;

        // Text that may not be JSON stays as it was unless something in it was redacted.
        return strictFor is null && !changed ? text : node.ToJsonString(TextOptions);
    }

    /// <returns>The node to use: the same one, changed in place, or a replacement.</returns>
    private JsonNode? Redact(JsonNode? node, int nesting, ref bool changed)
    {
        switch (node)
        {
            case JsonObject obj:
                if (RedactEntry(obj, nesting, ref changed))
                {
                    return obj;
                }
                foreach (var key in obj.Select(pair => pair.Key).ToList())
                {
                    if (IsSensitiveName(key))
                    {
                        obj[key] = RedactedValue;
                        changed = true;
                    }
                    else
                    {
                        RedactMember(obj, key, nesting, ref changed);
                    }
                }
                return obj;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    var redacted = Redact(item, nesting, ref changed);
                    if (!ReferenceEquals(item, redacted))
                    {
                        array[i] = redacted;
                    }
                }
                return array;
            case JsonValue value when value.TryGetValue(out string? text) && LooksLikeJson(text):
                // JSON text held in a string, such as a request body: its names are checked too.
                if (nesting >= MaxNestedJson)
                {
                    changed = true;
                    return JsonValue.Create(Unformattable(typeof(string)));
                }
                string redactedText = RedactJsonText(text!, strictFor: null, nesting + 1);
                if (ReferenceEquals(redactedText, text))
                {
                    return value;
                }
                changed = true;
                return JsonValue.Create(redactedText);
            default:
                return node;
        }
    }

    private void RedactMember(JsonObject obj, string key, int nesting, ref bool changed)
    {
        var child = obj[key];
        var redacted = Redact(child, nesting, ref changed);
        if (!ReferenceEquals(child, redacted))
        {
            obj[key] = redacted;
        }
    }

    /// <summary>
    /// A <c>{Key, Value}</c> or <c>{Name, Value}</c> pair, the way key/value pairs, HTTP headers and many APIs
    /// write a named value: the key is a label, and the value is redacted when the label is a sensitive name.
    /// </summary>
    /// <returns>Whether the object was such a pair.</returns>
    private bool RedactEntry(JsonObject obj, int nesting, ref bool changed)
    {
        if (obj.Count != 2)
        {
            return false;
        }

        string? labelKey = null;
        string? valueKey = null;
        foreach (var pair in obj)
        {
            if (pair.Key.Equals("Key", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                labelKey = pair.Key;
            }
            else if (pair.Key.Equals("Value", StringComparison.OrdinalIgnoreCase))
            {
                valueKey = pair.Key;
            }
        }

        if (labelKey is null || valueKey is null || obj[labelKey] is not JsonValue label || !label.TryGetValue(out string? name))
        {
            return false;
        }

        if (IsSensitiveName(name))
        {
            obj[valueKey] = RedactedValue;
            changed = true;
        }
        else
        {
            RedactMember(obj, valueKey, nesting, ref changed);
        }
        return true;
    }

    private string Limit(string text)
    {
        if (text.Length <= MaxLength)
        {
            return text;
        }

        int cut = MaxLength;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--; // don't split a surrogate pair
        }
        return text.Substring(0, cut) + $"...[truncated, {text.Length} chars]";
    }

    private Kind KindOf(Type type) => _kinds.GetOrAdd(type, Classify);

    private Kind Classify(Type type)
    {
        if (type == typeof(byte[])
            || typeof(SecureString).IsAssignableFrom(type)
            || typeof(ICredentials).IsAssignableFrom(type)
            || typeof(X509Certificate).IsAssignableFrom(type)
            || typeof(Stream).IsAssignableFrom(type)
            || typeof(Delegate).IsAssignableFrom(type)
            || NamedSensitive(type))
        {
            return Kind.Sensitive;
        }

        if (typeof(DataTable).IsAssignableFrom(type))
        {
            return Kind.DataTable;
        }
        if (typeof(DataRow).IsAssignableFrom(type))
        {
            return Kind.DataRow;
        }
        if (typeof(DataSet).IsAssignableFrom(type))
        {
            return Kind.DataSet;
        }
        if (typeof(Exception).IsAssignableFrom(type))
        {
            return Kind.Exception;
        }
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JToken"))
        {
            return Kind.JToken;
        }
        if (typeof(ITuple).IsAssignableFrom(type))
        {
            return Kind.Tuple;
        }
        if (type == typeof(DictionaryEntry)
            || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            || IsRecord(type)
            || IsAnonymous(type))
        {
            return Kind.Members;
        }
        return Kind.Other;
    }

    private static bool DerivesFrom(Type type, string fullName)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.FullName == fullName)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A record class or struct: the compiler gives it a <c>bool PrintMembers(StringBuilder)</c>.</summary>
    private static bool IsRecord(Type type)
        => type.GetMethod(
                "PrintMembers",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                new[] { typeof(StringBuilder) },
                modifiers: null) is { } method
            && method.ReturnType == typeof(bool);

    /// <summary>A C# (<c>&lt;&gt;f__AnonymousType</c>) or VB (<c>VB$AnonymousType</c>) anonymous type.</summary>
    private static bool IsAnonymous(Type type)
        => type.Name.Contains("AnonymousType", StringComparison.Ordinal)
            && (type.Name.StartsWith("<>", StringComparison.Ordinal) || type.Name.StartsWith("VB$", StringComparison.Ordinal));

    private bool NamedSensitive(Type type)
    {
        if (_typeNames.Count == 0)
        {
            return false;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.FullName is { } name && _typeNames.Contains(name))
            {
                return true;
            }
        }
        return type.GetInterfaces().Any(i => i.FullName is { } name && _typeNames.Contains(name));
    }

    private static IEnumerable<string> Clean(IEnumerable<string>? values)
        => values is null
            ? Enumerable.Empty<string>()
            : values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim());

    /// <summary>
    /// Inside a serialized object graph, writes sensitive types as their marker and the types with a safe form
    /// (tables, exceptions, Newtonsoft JSON, tuples) as that form, so nothing nested escapes the rules. Records,
    /// anonymous types and key/value pairs are serialized as the objects they are.
    /// </summary>
    private sealed class SafeConverterFactory : JsonConverterFactory
    {
        private readonly ValueRedaction _owner;

        public SafeConverterFactory(ValueRedaction owner) => _owner = owner;

        public override bool CanConvert(Type typeToConvert) => _owner.KindOf(typeToConvert) is not (Kind.Other or Kind.Members);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => (JsonConverter)Activator.CreateInstance(typeof(SafeConverter<>).MakeGenericType(typeToConvert), _owner)!;
    }

    private sealed class SafeConverter<T> : JsonConverter<T>
    {
        private readonly ValueRedaction _owner;

        public SafeConverter(ValueRedaction owner) => _owner = owner;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Redacted values are written only.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteStringValue(_owner.Render(value, serializeObjects: false));
    }
}
